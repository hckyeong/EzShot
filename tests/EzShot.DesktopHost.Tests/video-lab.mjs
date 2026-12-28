import assert from "node:assert/strict";
import { copyFile, mkdir, mkdtemp, readdir, rm } from "node:fs/promises";
import { join, resolve } from "node:path";
import { openHost, repo } from "../EzShot.Desktop.ImageTests/image-test-host.mjs";

export const portable = resolve(process.argv[2] ?? "artifacts/dev/EzShot-tauri-rust-preview");

// 표본 영상의 절대 경로를 돌려줍니다.
export function sample(name) {
  return join(repo, "artifacts/migration/media-samples", name + ".mp4");
}

// 사용자 작업과 분리된 폴더에서 호스트를 열고 닫았다 다시 여는 영상 검사 도구를 만듭니다.
export async function openLab(name) {
  const evidence = join(repo, "artifacts/validation", name);
  await mkdir(evidence, { recursive: true });
  const root = await mkdtemp(join(evidence, "isolated-"));
  for (const file of ["libSkiaSharp.dll", "libHarfBuzzSharp.dll"]) await copyFile(join(portable, file), join(root, file));
  const start = () => openHost(root, join(portable, "host/EzShot.DesktopHost.exe"));
  let host = start();
  const lab = {
    root,
    // 응답을 기다리는 영상 요청을 보냅니다.
    call: (method, args = {}) => host.call(method, args),
    // 편집 명령을 보내고 새 상태를 받습니다.
    command: (operation, args = {}) => host.call("video.command", { operation, ...args }),
    // 편집 명령이 거부되고 편집본이 그대로인지 확인합니다.
    async refused(operation, args, reason) {
      const before = await host.call("video.state");
      await assert.rejects(host.call("video.command", { operation, ...args }), reason);
      const after = await host.call("video.state");
      assert.deepEqual(content(after), content(before));
      assert.equal(after.canUndo, before.canUndo);
    },
    // 지정 시각의 픽셀만 읽습니다.
    pixels: async at => Buffer.from(await host.call("video.frame", { at })).subarray(24),
    // 지정 구간에서 재생되는 소리를 읽습니다.
    async sound(at, seconds) {
      const info = await host.call("video.prepareAudio");
      if (!info.ready) return Buffer.alloc(0);
      return Buffer.from(await host.call("video.audio", { at, seconds }) ?? []);
    },
    // 앱을 닫았다 다시 연 것처럼 같은 폴더로 호스트를 새로 시작합니다.
    async restart(change) { await host.close(); await change?.(); host = start(); return host.call("video.state"); },
    // 호스트가 파일을 모두 놓은 뒤 격리 폴더를 지웁니다.
    async close() { await host.close(); await rm(root, { recursive: true, force: true, maxRetries: 5, retryDelay: 100 }); },
  };
  return lab;
}

// 격리 폴더에서 영상 작업 폴더 안의 파일 경로를 구합니다.
export async function workspace(root, ...names) {
  const marker = (await readdir(root, { recursive: true })).find(name => name.endsWith("windows-session.json"));
  return join(root, marker, "..", ...names);
}

// 편집본에서 이력과 보기 상태를 뺀 실제 내용만 고릅니다.
export function content(state) {
  const { projectId, clips, effects, tracks, effectTracks, placements, layerOrder, settings, canvas, duration, backgroundColor } = state;
  return { projectId, clips, effects, tracks, effectTracks, placements, layerOrder, settings, canvas, duration, backgroundColor };
}

// 부동소수점 초 단위 값이 한 마이크로초 안에서 같은지 확인합니다.
export function near(actual, expected, message) {
  assert.ok(Math.abs(actual - expected) < .000001, `${message ?? "시각"}: ${actual} ≠ ${expected}`);
}

// 따로 그린 두 그림이 같은지 확인합니다. 크기·색 변환의 반올림 차이인 1단계까지는 같은 그림으로 봅니다.
export function same(actual, expected, message) {
  assert.equal(actual.length, expected.length, message);
  for (let index = 0; index < actual.length; index++) assert.ok(Math.abs(actual[index] - expected[index]) <= 1, message);
}

// 모든 픽셀이 같은 색인지 확인하고 그 색을 돌려줍니다.
export function solid(pixels) {
  const first = pixels.readUInt32LE(0);
  for (let offset = 4; offset < pixels.length; offset += 4) assert.equal(pixels.readUInt32LE(offset), first, `${offset / 4}번째 픽셀`);
  return [...pixels.subarray(0, 4)];
}
