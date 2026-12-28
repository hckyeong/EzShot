import assert from "node:assert/strict";
import { readFile, writeFile } from "node:fs/promises";
import { join } from "node:path";
import { content, near, openLab, same, sample, solid, workspace } from "./video-lab.mjs";

const lab = await openLab("video-tracks-rust");
// 트랙의 영상을 끄거나 켭니다.
const show = (id, value) => lab.command("visibility", { id, value });
// 선행 렌더가 준비한 구간을 읽습니다.
const ready = async () => (await lab.call("video.cache", { revision: -1 }))?.ranges ?? [];

try {
  await lab.call("video.preferences", { divisor: 1 });
  let state = await lab.call("video.import", { paths: [sample("embedded"), sample("silent")] });
  const find = name => state.assets.find(asset => asset.name === name).id;
  const below = find("embedded"), above = find("silent");
  state = await lab.call("video.insert", { assetId: below, at: 0 });
  const bottom = state.clips[0].trackId, alone = await lab.pixels(.5);
  state = await lab.call("video.insert", { assetId: above, at: 0, x: 100, y: 80 });
  const top = state.clips.find(clip => clip.trackId !== bottom).trackId;
  const both = await lab.pixels(.5), sound = await lab.sound(0, .5), original = content(state);
  assert.ok(!both.equals(alone));
  assert.ok(sound.length > 24);

  state = await show(top, false);
  assert.equal(state.tracks.find(track => track.id === top).isVisible, false);
  same(await lab.pixels(.5), alone, "위쪽을 끄면 아래쪽 그림과 같아야 합니다.");
  state = await show(bottom, false);
  assert.deepEqual(solid(await lab.pixels(.5)), [0, 0, 0, 255]);
  await lab.command("background", { color: "#FF3366CC" });
  assert.deepEqual(solid(await lab.pixels(.5)), [0xcc, 0x66, 0x33, 255]);
  state = await lab.command("undo");
  assert.deepEqual({ ...content(state), tracks: original.tracks }, original, "트랙 표시 말고는 바뀌면 안 됩니다.");
  assert.deepEqual(state.activeClips.length, 2);
  assert.ok((await lab.sound(0, .5)).equals(sound), "꺼도 소리는 같아야 합니다.");
  console.log("통과: 위쪽 끄기·모두 끄기·배경색·소리·길이·캔버스 크기 유지");

  await lab.command("undo"); state = await lab.command("undo");
  same(await lab.pixels(.5), both, "실행 취소하면 처음 그림과 같아야 합니다.");
  assert.ok(state.tracks.every(track => track.isVisible));
  await lab.command("redo"); state = await lab.command("redo");
  assert.ok(state.tracks.every(track => !track.isVisible));
  state = await lab.restart();
  assert.ok(state.tracks.every(track => !track.isVisible));
  solid(await lab.pixels(.5));
  const path = await workspace(lab.root, "current-project.json");
  state = await lab.restart(async () => {
    const saved = JSON.parse(await readFile(path, "utf8"));
    assert.ok(saved.Tracks.every(track => track.IsVisible === false));
    for (const track of saved.Tracks) delete track.IsVisible;
    await writeFile(path, JSON.stringify(saved));
  });
  assert.ok(state.tracks.every(track => track.isVisible), "값이 없는 이전 편집본은 켜진 상태여야 합니다.");
  await lab.call("video.preferences", { divisor: 1 });
  same(await lab.pixels(.5), both, "다시 열어도 처음 그림과 같아야 합니다.");
  console.log("통과: 실행 취소·다시 실행·다시 열기·값이 없는 이전 편집본");

  await show(top, false);
  state = await lab.command("selectPlacements", { at: .5 });
  assert.deepEqual(state.selection.clipIds, state.clips.filter(clip => clip.trackId === bottom).map(clip => clip.id));
  const hidden = state.clips.find(clip => clip.trackId === top), shown = state.clips.find(clip => clip.trackId === bottom);
  await lab.command("select", { id: hidden.id });
  await lab.refused("place", { dx: 1, dy: 0 }, /꺼진 영상/);
  await assert.rejects(lab.call("video.placeDraft", { dx: 1, dy: 0 }), /꺼진 영상/);
  await lab.command("selectItems", { clipIds: [hidden.id, shown.id], effectIds: [] });
  state = await lab.command("place", { dx: 4, dy: 0 });
  const place = (value, clip) => value.placements.find(item => item.id === clip.placementId);
  near(place(state, shown).x, place(original, shown).x + 4, "보이는 영상만 이동");
  near(place(state, hidden).x, place(original, hidden).x, "꺼진 영상은 그대로");
  await lab.command("undo");
  await lab.command("clearSelection");
  state = await lab.command("split", { at: 2 });
  assert.equal(state.clips.filter(clip => clip.trackId === bottom).length, 2);
  assert.equal(state.clips.filter(clip => clip.trackId === top).length, 1);
  await lab.command("undo");
  await show(bottom, false);
  state = await lab.command("split", { at: 2 });
  assert.equal(state.clips.length, 3, "보이는 영상이 없으면 꺼진 영상을 나눠야 합니다.");
  await lab.command("undo");
  await show(bottom, true);
  state = await lab.command("move", { id: hidden.id, trackId: top, at: 1 });
  near(state.clips.find(clip => clip.id === hidden.id).start, 1, "꺼진 클립의 타임라인 이동");
  await lab.command("undo");
  console.log("통과: 캔버스 선택·이동 제외, 나누기 우선순위, 타임라인 편집");

  await lab.command("selectItems", { clipIds: [hidden.id], effectIds: [] });
  await lab.command("copy");
  state = await lab.command("paste", { at: 5 });
  const copy = state.clips.find(clip => clip.start === 5);
  assert.equal(state.tracks.find(track => track.id === copy.trackId).isVisible, false, "복사본도 꺼진 상태여야 합니다.");
  await lab.command("undo");
  await show(bottom, false);
  state = await lab.command("addEffect", { kind: "Rectangle", start: 0, end: 1, x: 10, y: 10, width: 60, height: 40, style: { fillColor: "#FF00FF00" } });
  const drawn = await lab.pixels(.5);
  const width = state.canvas.width;
  assert.deepEqual([...drawn.subarray((30 * width + 40) * 4, (30 * width + 40) * 4 + 4)], [0, 255, 0, 255], "효과는 계속 보여야 합니다.");
  assert.deepEqual([...drawn.subarray((200 * width + 400) * 4, (200 * width + 400) * 4 + 4)], [0, 0, 0, 255]);
  await lab.command("undo");
  console.log("통과: 복사본의 끄기 상태·꺼진 영상 위 효과");

  const output = join(lab.root, "off.mp4");
  await lab.call("video.export", { path: output });
  await lab.call("video.new");
  state = await lab.call("video.import", { paths: [output] });
  const result = state.assets.find(asset => asset.name === "off");
  assert.equal(result.hasAudio, true);
  near(Math.round(result.duration * 10) / 10, 5, "내보낸 길이");
  assert.deepEqual([result.width, result.height], [original.canvas.width, original.canvas.height]);
  state = await lab.call("video.insert", { assetId: result.id, at: 0 });
  const exported = await lab.pixels(.5);
  for (let offset = 0; offset < exported.length; offset += 4) assert.ok(exported[offset] < 6 && exported[offset + 1] < 6 && exported[offset + 2] < 6);
  const heard = await lab.sound(0, .5);
  assert.ok(similar(heard.subarray(24), sound.subarray(24)) > .95, "내보낸 소리가 편집본의 소리와 같아야 합니다.");
  console.log("통과: 모두 끈 편집본의 MP4 — 배경색 화면·원래 소리·길이·크기");

  await lab.call("video.new");
  state = await lab.call("video.insert", { assetId: above, at: 0 });
  state = await lab.call("video.insert", { assetId: above, at: 6, x: 0, y: 0 });
  const later = state.clips.find(clip => clip.start === 6).trackId;
  await lab.pixels(.1);
  await settle(([range, ...rest]) => !rest.length && range?.start === 0 && range.end > 10.9);
  await lab.call("video.interaction", { active: true });
  await show(later, false);
  await lab.pixels(.1);
  const kept = await ready();
  assert.ok(kept.some(range => range.start < .1 && range.end > 4.9), "앞쪽 가렌더는 남아야 합니다: " + JSON.stringify(kept));
  assert.ok(!kept.some(range => range.start < 10.5 && range.end > 6.5), "꺼진 구간만 다시 그려야 합니다: " + JSON.stringify(kept));
  await lab.call("video.interaction", { active: false });
  console.log("통과: 끈 구간의 가렌더만 다시 준비");
} finally { await lab.close(); }

// 두 소리의 파형이 얼마나 같은 모양인지 상관값으로 비교합니다. 인코더의 짧은 지연은 맞춰 봅니다.
function similar(left, right) {
  const a = new Float32Array(new Uint8Array(left).buffer), b = new Float32Array(new Uint8Array(right).buffer);
  let best = -1;
  for (let shift = -4096; shift <= 4096; shift += 2) {
    let product = 0, first = 0, second = 0;
    for (let i = 8192; i < Math.min(a.length, b.length) - 8192; i += 2) {
      const x = a[i], y = b[i + shift];
      product += x * y; first += x * x; second += y * y;
    }
    best = Math.max(best, product / Math.sqrt(first * second || 1));
  }
  return best;
}

// 가렌더가 원하는 구간까지 준비될 때까지 짧게 확인합니다.
async function settle(done) {
  for (let count = 0; count < 100; count++) {
    if (done(await ready())) return;
    await new Promise(resolve => setTimeout(resolve, 100));
  }
  assert.fail("가렌더가 준비되지 않았습니다: " + JSON.stringify(await ready()));
}
