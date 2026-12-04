import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { copyFile, mkdir, mkdtemp, writeFile } from "node:fs/promises";
import { join, resolve } from "node:path";
const portable = resolve(process.argv[2] ?? "artifacts/dev/EzShot-video-drag-fast");
const evidence = resolve("artifacts/validation/video-drag-regression");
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


// 타일 순서와 관계없이 좌표별 원시 픽셀을 비교합니다.
function unpack(packet) {
  const length = packet.readUInt32LE(), meta = JSON.parse(packet.subarray(4, 4 + length));
  let offset = 4 + length;
  const tiles = new Map();
  for (const tile of meta.tiles) {
    const size = tile.width * tile.height * 4;
    tiles.set(`${tile.x},${tile.y}`, packet.subarray(offset, offset + size)); offset += size;
  }
  assert.equal(offset, packet.length); return { meta, tiles };
}
// 드래그가 저장된 편집 내용이나 재생 위치를 바꾸지 않는지 확인합니다.
function stable(state) {
  return { canvas: state.canvas, clips: state.clips, placements: state.placements, position: state.position };
}
const results = [];
try {
  let state = await call("video.import", { paths });
  const [a, b] = state.assets;
  await call("video.insert", { assetId: a.id, at: 0, x: 0, y: 0 });
  await call("video.insert", { assetId: b.id, at: 0, x: a.width, y: 0 });
  state = await call("video.command", { operation: "resize", width: 3840, height: 2160 });
  await call("video.command", { operation: "selectItems", clipIds: state.clips.map(c => c.id), effectIds: [] });
  await call("video.preferences", { divisor: 1, fps: 24 });
  state = await call("video.command", { operation: "seek", at: .2 });
  const expected = stable(state), original = await call("video.frame", { at: .2 });
  assert.equal(original.readUInt32LE(0), 3840); assert.equal(original.readUInt32LE(4), 2160);
  for (const handle of [-1, 4]) {
    const request = { kind: "place", handle, dx: 42, dy: 22, zoom: .25, snap: false };
    await call("video.preferences", { divisor: 4 });
    await call("video.frame", { at: .2 });
    await call("video.interaction", { active: true });
    const reference = unpack(await call("video.draftTiles", request));
    await call("video.interaction", { active: false });
    await call("video.preferences", { divisor: 1 });
    await call("video.frame", { at: .2 });
    await call("video.interaction", { active: true });
    const actual = unpack(await call("video.draftTiles", { ...request, renderScale: .25 }));
    assert.deepEqual(actual.meta.draft, reference.meta.draft);
    assert.deepEqual(actual.meta.canvasBounds, reference.meta.canvasBounds);
    assert.equal(actual.meta.scaleX, reference.meta.scaleX); assert.equal(actual.meta.scaleY, reference.meta.scaleY);
    assert.equal(actual.tiles.size, reference.tiles.size); assert.ok(actual.tiles.size > 0);
    for (const [key, pixels] of actual.tiles) assert.deepEqual(pixels, reference.tiles.get(key), `타일 불일치 ${key}`);
    const unchanged = unpack(await call("video.draftTiles", { ...request, renderScale: .25 }));
    assert.equal(unchanged.tiles.size, 0);
    assert.deepEqual(stable(await call("video.state")), expected);
    await call("video.interaction", { active: false });
    const restored = await call("video.frame", { at: .2 });
    assert.deepEqual(restored, original);
    results.push(`${handle === -1 ? "복수 이동" : "복수 크기 조절"}: 축소 픽셀 일치·동일 타일 재사용·편집 상태 유지·원래 화질 복귀`);
  }
  await writeFile(join(evidence, "result.json"), JSON.stringify({ portable, results }, null, 2));
  console.log(results.join("\n"));
} finally { child.stdin.end(); await exited; }
