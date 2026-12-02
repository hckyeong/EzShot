import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { copyFile, mkdir, mkdtemp, readdir, writeFile } from "node:fs/promises";
import { join, resolve } from "node:path";
import { parseImageFrame } from "../../src/EzShot.Desktop/src/image-editor-frame.ts";
import { picture } from "./image-test-host.mjs";

const portable = resolve(process.argv[2] ?? "artifacts/dev/EzShot-eraser-modes");
const evidence = resolve("artifacts/validation/eraser-rust");
await mkdir(evidence, { recursive: true });
const root = await mkdtemp(join(evidence, "isolated-"));
for (const name of ["libSkiaSharp.dll", "libHarfBuzzSharp.dll"]) await copyFile(join(portable, name), join(root, name));
const base = join(root, "base.png"), photo = join(root, "photo.png");
await writeFile(base, picture(640, 384, [255, 255, 255, 255]));
await writeFile(photo, picture(80, 80, [10, 200, 20, 255]));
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
let generation = 0;
// 같은 문서 세대를 사용해 사용자 입력과 저장 명령을 검증합니다.
const command = (method, args = {}) => call(method, { generation, ...args });
// 버튼을 선택하고 설정값을 차례대로 적용합니다.
async function tool(id, values = {}) {
  await command("image.tool", { tool: id });
  for (const [key, value] of Object.entries(values)) await command("image.option", { key, value });
}
// 선택한 도구에 실제 포인터 드래그 한 번을 전달합니다.
async function draw(x, y, ex = x, ey = y) {
  return command("image.pointer", { events: [point("down", x, y), point("move", ex, ey), point("up", ex, ey)] });
}
// 원본 사진을 다시 열어 앞 검사의 편집 이력과 독립시킵니다.
async function reset() {
  const state = await call("image.open", { path: base }); generation = state.generation;
  await command("image.command", { action: "reset" });
}
// 확정 결과의 알파와 RGB를 원본 픽셀 단위로 검사합니다.
const sample = (x, y) => command("image.sample", { x, y });
// 표시 프레임의 전체 이미지와 부분 교체를 실제 웹뷰와 같은 순서로 합칩니다.
function present(bytes, previous = null) {
  const frame = parseImageFrame(bytes.buffer.slice(bytes.byteOffset, bytes.byteOffset + bytes.byteLength));
  const width = Math.ceil(frame.width * frame.scale), height = Math.ceil(frame.height * frame.scale);
  const image = frame.mode === 3 || frame.mode === 0 ? previous : new Uint8Array(width * height * 4);
  for (const part of frame.parts) {
    assert.ok(part.layer === 0 || part.layer === 2);
    for (let row = 0; row < part.height; row++)
      image.set(part.pixels.subarray(row * part.width * 4, (row + 1) * part.width * 4), ((part.y + row) * width + part.x) * 4);
  }
  return { frame, image };
}
try {
  const catalog = await call("image.catalog");
  assert.ok(catalog.tools.some(tool => tool.id === "Eraser"));
  assert.ok(catalog.tools.some(tool => tool.id === "SmartEraser"));
  await reset();
  await tool("Pen", { color: "#FFFF0000", thickness: 8 }); await draw(40, 120, 500, 120);
  await tool("Pen", { color: "#FF0000FF", thickness: 8 }); await draw(40, 260, 500, 260);
  await tool("Eraser", { "Eraser.mode": "획 지우기", "Eraser.size": 12 });
  await draw(100, 120);
  assert.equal(await sample(400, 120), "#FFFFFFFF");
  assert.equal(await sample(400, 260), "#FF0000FF");
  await command("image.command", { action: "undo" });
  assert.equal(await sample(400, 120), "#FFFF0000");
  await draw(300, 50, 300, 300);
  assert.equal(await sample(400, 120), "#FFFFFFFF");
  assert.equal(await sample(400, 260), "#FFFFFFFF");
  await command("image.command", { action: "undo" });
  assert.equal(await sample(400, 120), "#FFFF0000");
  assert.equal(await sample(400, 260), "#FF0000FF");
  results.push("획 전체 삭제·빠른 드래그의 중간 획 판정·한 번 실행 취소로 복수 획 복원");

  await reset();
  await tool("Rectangle", { color: "#FFFF0000", thickness: 4 }); await draw(100, 80, 300, 200);
  await tool("Eraser", { "Eraser.size": 10 }); await draw(200, 140);
  assert.equal(await sample(100, 120), "#FFFF0000");
  await draw(100, 120);
  assert.equal(await sample(300, 120), "#FFFFFFFF");
  results.push("빈 바운드 내부는 보호하고 실제 사각형 선에 닿을 때만 획 삭제");

  await reset();
  await tool("Pen", { color: "#FFFF0000", thickness: 16 }); await draw(40, 120, 500, 120);
  await tool("Eraser", { "Eraser.mode": "픽셀 지우기", "Eraser.size": 24, "Eraser.background": false });
  await command("image.pointer", { events: [point("down", 100, 120)] });
  let preview = present(await command("image.frame", { force: true }));
  assert.deepEqual([...preview.image.slice((120 * 640 + 100) * 4, (120 * 640 + 100) * 4 + 4)], [255, 255, 255, 255]);
  assert.deepEqual([...preview.image.slice((120 * 640 + 400) * 4, (120 * 640 + 400) * 4 + 4)], [255, 0, 0, 255]);
  await command("image.pointer", { events: [point("move", 140, 120)] });
  const patch = await command("image.frame");
  preview = present(patch, preview.image);
  assert.equal(preview.frame.mode, 3);
  assert.ok(patch.length < 640 * 384 * 4 / 2);
  assert.deepEqual([...preview.image.slice((120 * 640 + 120) * 4, (120 * 640 + 120) * 4 + 4)], [255, 255, 255, 255]);
  await command("image.pointer", { events: [point("up", 140, 120)] });
  assert.equal(await sample(120, 120), "#FFFFFFFF"); assert.equal(await sample(400, 120), "#FFFF0000");
  await command("image.command", { action: "undo" }); assert.equal(await sample(120, 120), "#FFFF0000");
  await command("image.command", { action: "redo" }); assert.equal(await sample(120, 120), "#FFFFFFFF");
  results.push("픽셀만 삭제·배경 보호·드래그 중 타일 미리보기·실행 취소/다시 실행");

  await tool("Eraser", { "Eraser.background": true });
  await command("image.pointer", { events: [point("down", 300, 120)] });
  preview = present(await command("image.frame", { force: true }));
  assert.equal(preview.image[(120 * 640 + 300) * 4 + 3], 0);
  await command("image.pointer", { events: [point("cancel", 300, 120)] });
  assert.equal(await sample(300, 120), "#FFFF0000");
  await draw(300, 120); assert.equal(await sample(300, 120), "#00000000");
  await command("image.save", { path: join(root, "transparent.png") });
  const saved = await call("image.open", { path: join(root, "transparent.png") }); generation = saved.generation;
  assert.equal(await sample(300, 120), "#00000000");
  results.push("배경 포함 투명 삭제·미확정 취소 복원·실제 PNG 저장 후 알파 보존");

  await reset();
  await command("image.insert", { paths: [photo], x: 200, y: 100 });
  await tool("Pen", { color: "#FFFF0000", thickness: 8 }); await draw(210, 140, 270, 140);
  await tool("Eraser", { "Eraser.mode": "픽셀 지우기", "Eraser.background": false, "Eraser.size": 12 }); await draw(230, 140);
  assert.equal(await sample(230, 140), "#FF0AC814");
  await tool("Eraser", { "Eraser.background": true }); await draw(250, 140);
  assert.equal(await sample(250, 140), "#00000000");
  assert.equal(await sample(260, 110), "#FF0AC814");
  const state = await command("image.status"); assert.equal(state.width, 640); assert.equal(state.height, 384);
  await tool("Eraser", { "Eraser.mode": "획 지우기", "Eraser.background": true }); await draw(260, 110);
  assert.equal(await sample(260, 110), "#00000000");
  assert.equal(await sample(210, 110), "#FF0AC814");
  assert.equal((await command("image.status")).toolId, "Eraser");
  results.push("추가 사진 보호/삭제 선택·획 모드에서도 사진 일부만 삭제·도구 유지·캔버스 크기 보존");

  const values = { "Eraser.mode": "픽셀 지우기", "Eraser.size": 42, "Eraser.background": true };
  await call("image.preferences.save", { values });
  const preferences = await call("image.preferences.get");
  for (const [key, value] of Object.entries(values)) assert.equal(preferences[key], value);
  const reopened = await call("image.open", { path: base });
  for (const [key, value] of Object.entries(values)) assert.equal(reopened.options[key], value);
  results.push("지우개 방식·크기·배경 체크의 JSON 저장과 새 문서 복원");
  await writeFile(join(evidence, "result.json"), JSON.stringify({ portable, results, gui: false }, null, 2));
  console.log(results.join("\n"));
} finally { child.stdin.end(); await exited; }
