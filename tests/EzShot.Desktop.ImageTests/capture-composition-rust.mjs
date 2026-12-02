import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { copyFile, mkdir, mkdtemp, readdir, writeFile } from "node:fs/promises";
import { join, resolve } from "node:path";
import { picture } from "./image-test-host.mjs";

const portable = resolve(process.argv[2] ?? "artifacts/dev/EzShot-tauri-rust-composition");
const evidence = resolve("artifacts/validation/capture-composition-rust");
await mkdir(evidence, { recursive: true });
const root = await mkdtemp(join(evidence, "isolated-"));
for (const name of ["libSkiaSharp.dll", "libHarfBuzzSharp.dll"]) await copyFile(join(portable, name), join(root, name));
const base = join(root, "base.png"), photo = join(root, "photo.png");
await writeFile(base, picture(100, 80, [240, 20, 10, 255]));
await writeFile(photo, picture(40, 20, [10, 20, 240, 255]));
const child = spawn(join(portable, "host/EzShot.DesktopHost.exe"), ["--app-dir", root], { windowsHide: true, stdio: ["pipe", "pipe", "pipe"] });
let buffer = Buffer.alloc(0), serial = 0, current = null, header = null, stderr = "";
const exited = new Promise(resolve => child.once("exit", resolve));
child.stderr.setEncoding("utf8").on("data", text => stderr += text);
child.on("error", error => current?.reject(error));
child.on("exit", code => { if (current) current.reject(new Error(`호스트 종료 ${code}: ${stderr}`)); });
child.stdout.on("data", chunk => {
  buffer = Buffer.concat([buffer, chunk]);
  while (buffer.length) {
    if (!header) {
      if (buffer.length < 4) return;
      const length = buffer.readUInt32LE();
      if (buffer.length < length + 4) return;
      header = JSON.parse(buffer.subarray(4, length + 4)); buffer = buffer.subarray(length + 4);
    }
    if (buffer.length < header.binaryLength) return;
    const payload = header.binaryLength ? buffer.subarray(0, header.binaryLength) : header.data;
    buffer = buffer.subarray(header.binaryLength);
    const waiter = current; current = null;
    clearTimeout(waiter.timer);
    if (header.error) waiter.reject(new Error(header.error)); else waiter.resolve(payload);
    header = null;
  }
});

// 화면·클립보드를 사용하지 않고 격리 호스트에 순차 편집 명령만 보냅니다.
function call(method, args = {}) {
  assert.equal(current, null);
  const body = Buffer.from(JSON.stringify({ id: ++serial, method, args })), length = Buffer.alloc(4);
  length.writeUInt32LE(body.length);
  return new Promise((resolve, reject) => {
    const timer = setTimeout(() => { child.kill(); reject(new Error("명령 시간 초과: " + method)); }, 20000);
    current = { resolve, reject, timer }; child.stdin.write(Buffer.concat([length, body]));
  });
}

// 표시 배율에 의존하지 않는 원본 픽셀 입력을 만듭니다.
function point(kind, x, y) { return { kind, x, y, shift: false, alt: false }; }
const results = [];
try {
  const source = await call("image.open", { path: photo });
  let state = await call("image.open", { path: base });
  const items = await call("image.history.prepareDrop", { generation: state.generation, ids: [source.id] });
  assert.deepEqual(items, [{ id: source.id, width: 40, height: 20 }]);
  const dirs = await readdir(root, { recursive: true });
  assert.ok(!dirs.some(path => path.split(/[\\/]/).includes("Transfer")), "내부 합성 준비가 전송 파일을 만들면 안 됩니다.");
  results.push("내부 준비는 파일 전송 없이 원본 치수만 반환");
  for (const [x, y, width, height] of [[-30, 30, 130, 80], [90, 30, 130, 80], [30, -30, 100, 110], [30, 70, 100, 90]]) {
    const generation = state.generation;
    const preview = await call("image.drop.preview", { generation, x, y, items });
    assert.equal(preview.canvas.width, width); assert.equal(preview.canvas.height, height);
    state = await call("image.insert", { generation, ids: [source.id], x, y });
    assert.equal(state.width, width); assert.equal(state.height, height);
    const left = -Math.min(x, 0), top = -Math.min(y, 0);
    assert.equal(await call("image.sample", { generation, x: left + 2, y: top + 2 }), "#FFF0140A");
    assert.equal(await call("image.sample", { generation, x: x + left + 20, y: y + top + 10 }), "#FF0A14F0");
    state = await call("image.command", { generation, action: "undo" });
    assert.equal(state.width, 100); assert.equal(state.height, 80);
    state = await call("image.command", { generation, action: "redo" });
    assert.equal(state.width, width); assert.equal(state.height, height);
    state = await call("image.command", { generation, action: "undo" });
  }
  results.push("네 방향 확장·예정 경계 일치·원본과 삽입 픽셀 보존·한 단계 실행 취소/다시 실행");
  const generation = state.generation;
  await call("image.zoom", { generation, zoom: 1 });
  state = await call("image.insert", { generation, ids: [source.id], x: 90, y: 30 });
  state = await call("image.pointer", { generation, events: [point("down", 110, 40), point("move", 50, 40)] });
  assert.equal(state.compositionBounds.width, 100);
  state = await call("image.pointer", { generation, events: [point("up", 50, 40)] });
  assert.equal(state.width, 100); assert.equal(state.height, 80);
  results.push("이미지를 안쪽으로 되돌리면 자동 확장 여백 축소");
  state = await call("image.expand", { generation, left: 20, top: 10, right: 30, bottom: 40 });
  assert.equal(state.width, 150); assert.equal(state.height, 130);
  state = await call("image.insert", { generation, ids: [source.id], x: 40, y: 40 });
  assert.equal(state.width, 150); assert.equal(state.height, 130);
  results.push("수동 확장한 캔버스 영역 보존");
  await writeFile(join(evidence, "result.json"), JSON.stringify({ portable, results, gui: false }, null, 2));
  console.log(results.join("\n"));
} finally { child.stdin.end(); await exited; }
