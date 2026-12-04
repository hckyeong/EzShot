import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { copyFile, mkdir, mkdtemp, writeFile } from "node:fs/promises";
import { join, resolve } from "node:path";
const portable = resolve(process.argv[2] ?? "artifacts/dev/EzShot-recording-priority");
const evidence = resolve("artifacts/validation/video-drag-performance");
await mkdir(evidence, { recursive: true });
const root = await mkdtemp(join(evidence, "isolated-"));
for (const name of ["libSkiaSharp.dll", "libHarfBuzzSharp.dll"]) await copyFile(join(portable, name), join(root, name));
const paths = ["silent.mp4", "rotated.mp4"].map(name => resolve("artifacts/migration/media-samples", name));
const label = process.argv[3] ?? "baseline";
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


// 동일한 표시 배율에서 단일·복수 선택 이동과 크기 조절의 실제 IPC 시간을 측정합니다.
async function measure(state, name, ids, handle) {
  state = await call("video.command", { operation: "selectItems", clipIds: ids, effectIds: [] });
  await call("video.frame", { at: .2 });
  await call("video.interaction", { active: true });
  const samples = [], bytes = [];
  let first;
  for (let i = 0; i < 13; i++) {
    const before = performance.now();
    const pixels = await call("video.draftTiles", { kind: "place", handle, dx: 20 + i*12, dy: 10 + i*6, zoom: .25, renderScale: .25, snap: false });
    const elapsed = performance.now() - before;
    if (i === 0) first = elapsed; else { samples.push(elapsed); bytes.push(pixels.length); }
    const length = pixels.readUInt32LE(), meta = JSON.parse(pixels.subarray(4, 4+length));
    assert.equal(meta.draft.placements.length, ids.length);
  }
  await call("video.interaction", { active: false });
  samples.sort((a,b) => a-b);
  return { name, first, median: samples[Math.floor(samples.length/2)], p95: samples[Math.ceil(samples.length*.95)-1], meanBytes: bytes.reduce((a,b)=>a+b,0)/bytes.length };
}
const results = [];
try {
  let state = await call("video.import", { paths });
  const [a, b] = state.assets;
  console.log("검사 원본:", state.assets.map(a => `${a.name} ${a.width}×${a.height}`).join(", "));
  state = await call("video.insert", { assetId: a.id, at: 0, x: 0, y: 0 });
  state = await call("video.insert", { assetId: b.id, at: 0, x: a.width, y: 0 });
  state = await call("video.command", { operation: "resize", width: 3840, height: 2160 });
  state = await call("video.preferences", { divisor: 1, fps: 24 });
  state = await call("video.command", { operation: "seek", at: .2 });
  const ids = state.clips.map(clip => clip.id);
  for (const [name, chosen, handle] of [["단일 이동", [ids[1]], -1], ["단일 크기", [ids[1]], 4], ["복수 이동", ids, -1], ["복수 크기", ids, 4]]) {
    results.push(await measure(state, name, chosen, handle));
    console.log(JSON.stringify(results.at(-1)));
  }
  await writeFile(join(evidence, label+".json"), JSON.stringify({ portable, canvas: state.canvas, scale: .25, results }, null, 2));
} finally { child.stdin.end(); await exited; }
