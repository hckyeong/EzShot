import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { copyFile, mkdir, mkdtemp, writeFile } from "node:fs/promises";
import { join, resolve } from "node:path";
const portable = resolve(process.argv[2] ?? "artifacts/dev/EzShot-release-0-2-4-8e060810");
const evidence = resolve("artifacts/validation/video-timeline-rust");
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


try {
  let state = await call("video.import", { paths: [paths[0]] });
  const asset = state.assets[0];
  state = await call("video.insert", { assetId: asset.id, at: 0 });
  const id = state.clips[0].id;
  state = await call("video.command", { operation: "seek", at: .713 });
  state = await call("video.command", { operation: "move", id, trackId: state.clips[0].trackId, at: .713, preserveTime: true });
  assert.ok(Math.abs(state.clips[0].start - .713) < .000001, `이동 미리보기 .713초와 확정 ${state.clips[0].start}초 불일치`);
  assert.equal(state.position, .713);
  const end = state.clips[0].end;
  state = await call("video.command", { operation: "undo" });
  assert.equal(state.clips[0].start, 0);
  state = await call("video.command", { operation: "redo" });
  assert.equal(state.clips[0].end, end);
  assert.ok(Math.abs(state.clips[0].start - .713) < .000001);
  state = await call("video.command", { operation: "move", id, trackId: state.clips[0].trackId, at: .813 });
  const fps = state.settings.frameRateNumerator / state.settings.frameRateDenominator;
  assert.ok(Math.abs(state.clips[0].start - Math.round(.813 * fps) / fps) < .000001, "기존 프레임 단위 명령 호환성 변경");
  console.log("통과: 드래그 시간 보존·재생 위치 유지·실행 취소/다시 실행·기존 프레임 정렬 호환성");
} finally { child.stdin.end(); await exited; }
