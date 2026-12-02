import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { copyFile, mkdir, mkdtemp, writeFile } from "node:fs/promises";
import { join, resolve } from "node:path";
const portable = resolve(process.argv[2] ?? "artifacts/dev/EzShot-tauri-rust-video-drop");
const evidence = resolve("artifacts/validation/video-drop-rust");
await mkdir(evidence, { recursive: true });
const root = await mkdtemp(join(evidence, "isolated-"));
for (const name of ["libSkiaSharp.dll", "libHarfBuzzSharp.dll"]) await copyFile(join(portable, name), join(root, name));
const paths = ["silent.mp4", "rotated.mp4"].map(name => resolve("artifacts/migration/media-samples", name));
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


const results = [];
try {
  let state = await call("video.import", { paths });
  const a = state.assets.find(asset => asset.name.includes("silent")), b = state.assets.find(asset => asset.name.includes("rotated"));
  assert.ok(a && b);
  const prepared = await call("video.prepareDrop", { projectId: state.projectId, assetIds: [a.id, b.id] });
  const [first, second] = prepared.items;
  assert.ok(first.width > 0 && first.height > 0 && second.width > 0 && second.height > 0);
  assert.deepEqual(prepared.items.map(item => item.id), [a.id, b.id]);
  results.push("목록 원본의 실제 표시 치수와 순서를 읽기 전용으로 준비");
  state = await call("video.insert", { projectId: state.projectId, assetId: a.id, at: 0 });
  const initial = state.canvas;
  assert.equal(state.clips.length, 1); assert.equal(initial.width, first.width);
  state = await call("video.command", { operation: "seek", at: .2 });
  const at = state.position, projectId = state.projectId;
  const x = -Math.ceil(second.width / 2) - 30, y = -40;
  state = await call("video.insert", { projectId, assetIds: [b.id, a.id], at, x, y, spacing: 24 });
  assert.equal(state.clips.length, 3); assert.equal(state.tracks.length, 3);
  assert.equal(state.selection.clipIds.length, 2);
  assert.equal(state.clips[1].start, state.clips[2].start);
  assert.ok(Math.abs(state.clips[1].start - at) <= state.settings.frameRateDenominator / state.settings.frameRateNumerator);
  assert.equal(state.position, at);
  const placements = state.clips.slice(1).map(clip => state.placements.find(item => item.id === clip.placementId));
  assert.equal(placements[0].x, x); assert.equal(placements[0].y, y);
  assert.equal(placements[1].x, x + 24); assert.equal(placements[1].y, y + 24);
  const right = Math.max(first.width, x + second.width, x + 24 + first.width);
  const bottom = Math.max(first.height, y + second.height, y + 24 + first.height);
  assert.deepEqual(state.canvas, { x, y, width: Math.ceil((right - x) / 2) * 2, height: Math.ceil((bottom - y) / 2) * 2 });
  assert.equal(state.settings.width, state.canvas.width); assert.equal(state.settings.height, state.canvas.height);
  const expanded = state.canvas;
  results.push("복수 영상을 같은 시각의 독립 트랙으로 삽입·음수 좌표·전체 바운드 및 출력 해상도 갱신");
  state = await call("video.command", { operation: "undo" }); assert.equal(state.clips.length, 1); assert.deepEqual(state.canvas, initial);
  state = await call("video.command", { operation: "redo" }); assert.equal(state.clips.length, 3); assert.deepEqual(state.canvas, expanded);
  state = await call("video.command", { operation: "delete" }); assert.equal(state.clips.length, 1); assert.deepEqual(state.canvas, initial);
  results.push("복수 삽입 한 단계 실행 취소·다시 실행·삭제 후 자동 축소");
  state = await call("video.insert", { projectId, assetIds: [b.id], at: 0, x: first.width + 30, y: 0 });
  const previousWidth = state.canvas.width;
  state = await call("video.command", { operation: "place", dx: -first.width - 30, dy: 0 });
  assert.ok(state.canvas.width < previousWidth);
  assert.equal(state.canvas.width, Math.max(first.width, second.width));
  results.push("이미 배치한 영상도 안쪽으로 이동하면 캔버스 자동 축소");
  state = await call("video.new");
  await assert.rejects(call("video.insert", { projectId, assetIds: [a.id], at: 0 }), /편집이 바뀌어/);
  state = await call("video.state"); assert.equal(state.clips.length, 0);
  results.push("이전 프로젝트에서 시작된 늦은 드롭 거부");
  await writeFile(join(evidence, "result.json"), JSON.stringify({ portable, gui: false, results }, null, 2));
  console.log(results.join("\n"));
} finally { child.stdin.end(); await exited; }
