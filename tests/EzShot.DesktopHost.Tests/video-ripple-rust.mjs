import assert from "node:assert/strict";
import { content, near, openLab, sample } from "./video-lab.mjs";

const lab = await openLab("video-ripple-rust");
const frame = 1 / 60;
// 각 클립과 효과의 시작·끝을 이름으로 비교합니다.
const times = (state, ids) => Object.fromEntries(Object.entries(ids).map(([name, id]) => {
  const item = [...state.clips, ...state.effects].find(value => value.id === id);
  return [name, item ? [round(item.start), round(item.end)] : null];
}));
// 틱 단위 반올림이 비교에 섞이지 않게 마이크로초에서 끊습니다.
const round = value => Math.round(value * 1e6) / 1e6;
// 여러 항목을 함께 선택합니다.
const pick = (clipIds, effectIds = []) => lab.command("selectItems", { clipIds, effectIds });

// 한 명령이 실행 취소 한 번으로 정확히 되돌아오는지 확인하고 명령 결과를 돌려줍니다.
async function once(operation, args) {
  const before = await lab.call("video.state");
  const after = await lab.command(operation, args);
  assert.notDeepEqual(content(after), content(before), operation + " 결과가 있어야 합니다.");
  const back = await lab.command("undo");
  assert.deepEqual(content(back), content(before), operation + " 실행 취소 한 번");
  const again = await lab.command("redo");
  assert.deepEqual(content(again), content(after), operation + " 다시 실행 한 번");
  return after;
}

// 한 트랙에 이어진 세 클립, 위 트랙에 떨어진 한 클립, 구간별 모자이크가 있는 편집본을 만듭니다.
async function build() {
  await lab.call("video.new");
  let state = await lab.call("video.import", { paths: [sample("silent")] });
  const asset = state.assets[0].id;
  state = await lab.call("video.insert", { assetId: asset, at: 0 });
  const track = state.clips[0].trackId;
  state = await lab.call("video.insert", { assetId: asset, trackId: track, at: 5 });
  state = await lab.call("video.insert", { assetId: asset, trackId: track, at: 10 });
  const [a, b, c] = state.clips.toSorted((x, y) => x.start - y.start).map(clip => clip.id);
  state = await lab.call("video.insert", { assetId: asset, at: 12, x: 0, y: 0 });
  const d = state.clips.find(clip => clip.trackId !== track).id;
  const effects = {};
  for (const [name, start, end] of [["앞", 1, 3], ["걸침", 4, 7], ["안", 6, 8], ["뒤", 11, 13]]) {
    state = await lab.command("addEffect", { kind: "Mosaic", start, end, x: 10, y: 10, width: 40, height: 40 });
    effects[name] = state.effects.find(effect => effect.start === start).id;
  }
  const ids = { a, b, c, d, ...effects };
  assert.deepEqual(times(state, ids), { a: [0, 5], b: [5, 10], c: [10, 15], d: [12, 17], 앞: [1, 3], 걸침: [4, 7], 안: [6, 8], 뒤: [11, 13] });
  return { ids, asset, track, state };
}

try {
  let { ids } = await build(), state;
  await lab.command("seek", { at: 11 });
  await pick([ids.b]);
  state = await once("rippleDelete");
  assert.deepEqual(times(state, ids), { a: [0, 5], b: null, c: [5, 10], d: [7, 12], 앞: [1, 3], 걸침: [4, 5], 안: null, 뒤: [6, 8] });
  near(state.position, 11, "재생 위치 유지");
  near(state.duration, 12, "전체 길이");
  await lab.command("undo");
  await pick([ids.c]);
  await lab.refused("rippleDelete", {}, /다른 트랙의 영상/);
  await pick([ids.c, ids.d]);
  state = await once("rippleDelete");
  assert.deepEqual(times(state, ids), { a: [0, 5], b: [5, 10], c: null, d: null, 앞: [1, 3], 걸침: [4, 7], 안: [6, 8], 뒤: null });
  near(state.position, 10, "끝을 넘은 재생 위치");
  await lab.command("undo");
  await pick([], [ids["걸침"]]);
  state = await once("rippleDelete");
  assert.deepEqual(times(state, ids), { a: [0, 5], b: [5, 10], c: [10, 15], d: [12, 17], 앞: [1, 3], 걸침: null, 안: [6, 8], 뒤: [11, 13] });
  await lab.command("undo");
  await lab.command("clearSelection");
  const idle = await lab.call("video.state");
  state = await lab.command("rippleDelete");
  assert.deepEqual(content(state), content(idle));
  assert.equal(state.canRedo, idle.canRedo, "선택이 없으면 이력도 그대로여야 합니다.");
  await pick([ids.b]);
  state = await once("delete");
  assert.deepEqual(times(state, ids), { a: [0, 5], b: null, c: [10, 15], d: [12, 17], 앞: [1, 3], 걸침: [4, 7], 안: [6, 8], 뒤: [11, 13] });
  await lab.command("undo");
  console.log("통과: 지우고 당기기 — 모든 트랙·효과, 걸친 영상 거부, 효과만 지우기, 기존 Delete 유지");

  await lab.command("clearSelection");
  await lab.command("seek", { at: 7 });
  state = await once("rippleTrim", { side: "start", at: 7 });
  assert.deepEqual(times(state, ids), { a: [0, 5], b: [5, 8], c: [8, 13], d: [10, 15], 앞: [1, 3], 걸침: [4, 5], 안: [5, 6], 뒤: [9, 11] });
  near(state.clips.find(clip => clip.id === ids.b).sourceIn, 2, "앞을 자른 원본 시작");
  state = await lab.command("undo");
  await lab.command("seek", { at: 7 });
  state = await lab.command("rippleTrim", { side: "start", at: 7 });
  near(state.position, 5, "앞을 자르면 보던 장면을 따라가야 합니다.");
  await lab.command("undo");
  await lab.command("seek", { at: 7 });
  state = await lab.command("rippleTrim", { side: "end", at: 7 });
  assert.deepEqual(times(state, ids), { a: [0, 5], b: [5, 7], c: [7, 12], d: [9, 14], 앞: [1, 3], 걸침: [4, 7], 안: [6, 7], 뒤: [8, 10] });
  near(state.position, 7, "뒤를 자르면 재생 위치가 그대로여야 합니다.");
  await lab.command("undo");
  await lab.refused("rippleTrim", { side: "start", at: 5 }, /잘라 낼 영상이 없습니다/);
  await lab.refused("rippleTrim", { side: "end", at: 18 }, /잘라 낼 영상이 없습니다/);
  await lab.refused("rippleTrim", { side: "end", at: 13 }, /다른 트랙의 영상/);
  await pick([ids.c, ids.d]);
  state = await once("rippleTrim", { side: "end", at: 13 });
  assert.deepEqual(times(state, ids), { a: [0, 5], b: [5, 10], c: [10, 13], d: [12, 13], 앞: [1, 3], 걸침: [4, 7], 안: [6, 8], 뒤: [11, 13] });
  await lab.command("undo");
  console.log("통과: 재생 위치 앞·뒤 잘라 내기 — 재생 위치, 가장자리, 걸친 영상, 함께 선택한 영상");

  const before = await lab.call("video.state");
  await lab.command("visibility", { id: before.clips.find(clip => clip.id === ids.d).trackId, value: false });
  await lab.command("visibility", { id: before.effects.find(effect => effect.id === ids["뒤"]).trackId, value: false });
  await lab.command("clearSelection");
  state = await once("splitAll", { at: 12.5 });
  assert.equal(state.clips.length, 6);
  assert.equal(state.effects.length, 5);
  assert.deepEqual(times(state, { c: ids.c, d: ids.d, 뒤: ids["뒤"] }), { c: [10, 12.5], d: [12, 12.5], 뒤: [11, 12.5] });
  for (const [start, end] of [[12.5, 15], [12.5, 17]]) assert.ok(state.clips.some(clip => near2(clip, start, end)), `${start}~${end}`);
  assert.ok(state.effects.some(effect => near2(effect, 12.5, 13)));
  const same = await lab.command("splitAll", { at: 12.5 });
  assert.deepEqual(content(same), content(state), "이미 나눈 자리는 그대로여야 합니다.");
  await lab.command("undo");
  state = await lab.call("video.state");
  assert.equal(state.clips.length, 4, "나눌 것이 없으면 이력을 만들지 않아야 합니다.");
  console.log("통과: 모든 트랙 나누기 — 꺼진 영상·숨긴 효과 포함, 한 단계 이력");

  ({ ids } = await build());
  await pick([ids.d], [ids["뒤"]]);
  const origin = await lab.call("video.state");
  state = await once("shift", { frames: 1 });
  near(state.clips.find(clip => clip.id === ids.d).start, 12 + frame, "클립 한 프레임");
  near(state.effects.find(effect => effect.id === ids["뒤"]).start, 11 + frame, "효과 한 프레임");
  state = await once("shift", { frames: 5 });
  near(state.clips.find(clip => clip.id === ids.d).start, 12 + 6 * frame, "다섯 프레임");
  await lab.command("undo"); state = await lab.command("undo");
  assert.deepEqual(content(state), content(origin));
  await lab.command("shift", { frames: 1 });
  for (let count = 0; count < 9; count++) state = await lab.command("shift", { frames: 1, repeat: true });
  near(state.clips.find(clip => clip.id === ids.d).start, 12 + 10 * frame, "누르고 있는 이동");
  state = await lab.command("undo");
  assert.deepEqual(content(state), content(origin), "누르고 있는 이동은 실행 취소 한 번이어야 합니다.");
  await lab.command("shift", { frames: 1 }); await lab.command("shift", { frames: 1 });
  state = await lab.command("undo");
  near(state.clips.find(clip => clip.id === ids.d).start, 12 + frame, "따로 누른 이동은 단계가 나뉘어야 합니다.");
  await lab.command("undo");
  await lab.command("shift", { frames: 1 });
  state = await lab.command("shift", { frames: -1, repeat: true });
  assert.deepEqual(content(state), content(origin));
  assert.equal(state.canRedo, false, "제자리로 돌아온 이동도 새 편집이라 이전 다시 실행은 사라져야 합니다.");
  await lab.command("undo"); state = await lab.command("undo");
  assert.deepEqual(content(state), content(origin));
  await pick([ids.a]);
  const still = await lab.call("video.state");
  state = await lab.command("shift", { frames: -5 });
  assert.deepEqual(content(state), content(still), "0초보다 앞으로 갈 수 없습니다.");
  await lab.refused("shift", { frames: 1 }, /막혀/);
  await pick([ids.d]);
  await lab.command("move", { id: ids.d, trackId: still.clips.find(clip => clip.id === ids.d).trackId, at: 12.004, preserveTime: true });
  state = await lab.command("shift", { frames: 1 });
  near(state.clips.find(clip => clip.id === ids.d).start, 12 + frame, "격자를 벗어난 항목은 다음 프레임에 맞아야 합니다.");
  await lab.command("undo"); await lab.command("undo");
  console.log("통과: 프레임 이동 — 함께 이동, 누르고 있는 동안 한 단계, 0초·이웃 영상, 프레임 격자");

  await lab.command("seek", { at: 13 });
  await pick([ids.d]);
  const start = await lab.call("video.state");
  const placement = value => value.placements.find(item => item.id === value.clips.find(clip => clip.id === ids.d).placementId);
  await lab.command("place", { dx: 1, dy: 0 });
  for (let count = 0; count < 4; count++) state = await lab.command("place", { dx: 1, dy: 0, repeat: true });
  near(placement(state).x, placement(start).x + 5, "화면 위치 이동");
  state = await lab.command("undo");
  assert.deepEqual(content(state), content(start));
  const mosaic = value => value.effects.find(effect => effect.id === ids["뒤"]);
  await pick([], [ids["뒤"]]);
  await lab.command("effectPlace", { id: ids["뒤"], dx: 0, dy: 10 });
  state = await lab.command("effectPlace", { id: ids["뒤"], dx: 0, dy: 10, repeat: true });
  near(mosaic(state).y, mosaic(start).y + 20, "효과 위치 이동");
  const kept = await lab.command("effectPlace", { id: ids["안"], dx: 0, dy: 10, repeat: true });
  state = await lab.command("undo");
  assert.deepEqual(mosaic(state), mosaic(kept), "다른 항목의 이동은 합치지 않아야 합니다.");
  state = await lab.command("undo");
  assert.deepEqual(content(state), content(start));
  console.log("통과: 화면 위치 이동 — 누르고 있는 동안 한 단계, 다른 항목과 분리");

  await lab.command("undo");
  const saved = await lab.call("video.state");
  assert.deepEqual(content(await lab.restart()), content(saved));
  console.log("통과: 이력을 합친 뒤 저장한 편집본 다시 열기");
} finally { await lab.close(); }

// 항목의 구간이 원하는 시작과 끝인지 봅니다.
function near2(item, start, end) { return Math.abs(item.start - start) < 1e-6 && Math.abs(item.end - end) < 1e-6; }
