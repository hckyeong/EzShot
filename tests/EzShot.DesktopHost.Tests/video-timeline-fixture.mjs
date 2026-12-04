import { VideoTimeline } from "../../src/EzShot.Desktop/src/video-timeline.ts";
const results = [];
// 검사 조건이 틀리면 해당 동작 이름과 실제 값을 보고합니다.
function check(value, message) { if (!value) throw new Error(message); }
// 호스트 응답 순서만 조절하고 실제 영상 파일과 사용자 앱에는 접근하지 않습니다.
function deferred() { let resolve; const promise = new Promise(done => { resolve = done; }); return { promise, resolve }; }
// 선택·이동 응답을 늦출 수 있는 실제 타임라인 DOM을 만듭니다.
function fixture(selected = [], effects = []) {
  const root = document.createElement("div"); document.body.append(root);
  Object.assign(root.style, { width: "1000px", height: "300px", position: "relative", overflow: "auto" });
  const captures = new Set();
  root.setPointerCapture = id => captures.add(id);
  root.hasPointerCapture = id => captures.has(id);
  root.releasePointerCapture = id => captures.delete(id);
  const clip = (id, start, end, trackId = "t1") => ({ id, start, end, trackId, assetId: "abc123", placementId: id, sourceIn: 0, sourceOut: end-start, speed: 1 });
  let state = { projectId: "p", revision: 1, duration: 12, pixelsPerSecond: 100, position: 6,
    selection: { clipIds: selected, effectIds: effects, primary: null },
    tracks: [{ id: "t1", name: "영상 1" }, { id: "t2", name: "영상 2" }], effectTracks: [{ id: "e1", name: "효과" }], layerOrder: ["t1", "t2", "e1"],
    clips: [clip("a", 1, 3), clip("b", 4, 5), clip("c", 8, 9, "t2")],
    effects: [{ id: "e", trackId: "e1", start: 2, end: 3, kind: "Rectangle", style: {} }],
    assets: [{ id: "abc123", name: "원본", hasAudio: true }], settings: { frameRateNumerator: 30, frameRateDenominator: 1, playbackSpeed: 1 } };
  const selection = deferred(), commit = deferred(), calls = [], interactions = [], errors = [];
  const timeline = new VideoTimeline(root, { async call() { return { failed: true }; } }, {
    async run(operation, args) {
      calls.push({ operation, args });
      if (operation === "select") {
        await selection.promise;
        state = { ...state, selection: { clipIds: args.effect ? [] : [args.id], effectIds: args.effect ? [args.id] : [], primary: null } };
      } else if (operation === "move") {
        await commit.promise;
        const delta = args.delta;
        state = { ...state, revision: state.revision + 1,
          clips: state.clips.map(item => (!args.effect && item.id === args.id || args.group && state.selection.clipIds.includes(item.id)) ? { ...item, start: item.start+delta, end: item.end+delta } : item),
          effects: state.effects.map(item => (args.effect && item.id === args.id || args.group && state.selection.effectIds.includes(item.id)) ? { ...item, start: item.start+delta, end: item.end+delta } : item) };
      }
      timeline.render(state);
    }, seek() {}, interact(active) { interactions.push(active); }, trim() {}, insertAsset() {}, textEffect() {}, status(error) { errors.push(error); }
  });
  timeline.render(state); timeline.setPosition(6);
  // 실제 막대의 행 좌표에 포인터 이벤트를 전달합니다.
  function pointer(kind, x, target = root.querySelector(".v-track-video .v-span[data-id='a']"), y) {
    const rect = target.getBoundingClientRect();
    target.dispatchEvent(new PointerEvent(kind, { bubbles: true, pointerId: 1, button: 0, clientX: root.getBoundingClientRect().left + 110 + x*100, clientY: y ?? rect.top + rect.height/2 }));
  }
  return { root, timeline, calls, interactions, errors, selection, commit, pointer,
    bars: id => [...root.querySelectorAll(`.v-span[data-id='${id}']`)],
    replace(next) { state = next; timeline.render(state); }, get state() { return state; },
    dispose() { timeline.dispose(); root.remove(); } };
}
// 실제 시간 대기 없이 선택·확정 응답과 후속 처리를 모두 실행합니다.
async function drain() { for (let i = 0; i < 12; i++) await Promise.resolve(); }
// 각 검사는 독립 DOM에서 실행하고 실패해도 다음 회귀 조건을 확인합니다.
async function test(name, run) { try { await run(); results.push({ name, passed: true }); } catch (error) { results.push({ name, passed: false, error: String(error) }); } }

await test("선택 응답 뒤에도 이동 막대와 연결 오디오 유지", async () => {
  const f = fixture();
  try {
    const [video, audio] = f.bars("a");
    f.pointer("pointerdown", 1.5, video); f.pointer("pointermove", 2.5, video);
    f.selection.resolve(); await drain();
    check(video.isConnected, "선택 응답에서 이동 중인 막대가 교체됨");
    check(video.style.transform && video.style.transform === audio.style.transform, "영상·오디오 이동 표시가 다름");
    check(video.classList.contains("selected"), "선택 응답이 시각화되지 않음");
  } finally { f.dispose(); }
});
await test("놓은 위치는 이동 응답까지 유지", async () => {
  const f = fixture(["a"]);
  try {
    const [video] = f.bars("a");
    f.pointer("pointerdown", 1.5, video); f.pointer("pointermove", 2.5, video);
    const preview = video.style.transform;
    f.pointer("pointerup", 2.5, video); await drain();
    check(video.isConnected && preview && video.style.transform === preview, "확정 응답 전에 이동 표시가 초기화됨");
    check(f.calls.filter(call => call.operation === "move").length === 1, "이동 명령은 한 번이어야 함");
    f.commit.resolve(); await drain();
    check(f.bars("a")[0].style.left === "310px" && !f.bars("a")[0].style.transform, "최종 위치가 다름");
    check(f.interactions.at(-1) === false, "편집 보류가 해제되지 않음");
  } finally { f.dispose(); }
});
await test("복수 조각·연결 오디오·효과가 같은 간격으로 이동", async () => {
  const f = fixture(["a", "b"], ["e"]);
  try {
    const [video] = f.bars("b");
    f.pointer("pointerdown", 4.5, video); f.pointer("pointermove", 3, video);
    const transforms = [...f.bars("a"), ...f.bars("b"), ...f.bars("e")].map(bar => bar.style.transform);
    check(transforms.every(value => value && value === transforms[0]), "복수 선택 미리보기 간격이 다름");
    f.pointer("pointerup", 3, video); await drain();
    check(f.calls.find(call => call.operation === "move")?.args.delta === -1, "0초 경계에서 묶음 간격이 깨짐");
    f.commit.resolve(); await drain();
  } finally { f.dispose(); }
});
await test("취소 후 늦게 도착한 선택 응답은 이동하지 않음", async () => {
  const f = fixture();
  try {
    const [video] = f.bars("a");
    f.pointer("pointerdown", 1.5, video); f.pointer("pointermove", 2.5, video);
    f.root.dispatchEvent(new KeyboardEvent("keydown", { bubbles: true, key: "Escape" }));
    f.selection.resolve(); await drain();
    check(!f.calls.some(call => call.operation === "move"), "취소한 이동이 실행됨");
    check(f.bars("a")[0].style.left === "210px" && !f.bars("a")[0].style.transform, "취소 위치가 복구되지 않음");
  } finally { f.dispose(); }
});
await test("편집 전환 후 이전 드래그의 늦은 확정 차단", async () => {
  const f = fixture();
  try {
    const [video] = f.bars("a");
    f.pointer("pointerdown", 1.5, video); f.pointer("pointermove", 2.5, video); f.pointer("pointerup", 2.5, video);
    f.replace({ ...f.state, projectId: "other" }); f.selection.resolve(); await drain();
    check(!f.calls.some(call => call.operation === "move"), "다른 프로젝트에 이전 이동이 전달됨");
  } finally { f.dispose(); }
});
await test("선택 응답 전에 놓아도 표시와 최종 이동 일치", async () => {
  const f = fixture();
  try {
    const [video] = f.bars("a");
    f.pointer("pointerdown", 1.5, video); f.pointer("pointermove", 2.213, video); f.pointer("pointerup", 2.213, video);
    const preview = video.style.transform;
    f.selection.resolve(); await drain();
    check(video.isConnected && preview === video.style.transform, "늦은 선택 응답이 이동 표시를 지움");
    check(Math.abs(f.calls.find(call => call.operation === "move").args.at - 1.713) < .000001, "미리보기와 전달 시간이 다름");
    f.commit.resolve(); await drain();
    check(Math.abs(parseFloat(f.bars("a")[0].style.left) - 281.3) < .000001, "확정 위치가 다름");
  } finally { f.dispose(); }
});
await test("포인터 캡처 손실은 취소하고 다시 이동 가능", async () => {
  const f = fixture(["a"]);
  try {
    const [video] = f.bars("a");
    f.pointer("pointerdown", 1.5, video); f.pointer("pointermove", 2.5, video);
    f.root.dispatchEvent(new PointerEvent("lostpointercapture", { pointerId: 1 }));
    check(!f.bars("a")[0].style.transform, "캡처 손실 후 초안이 남음");
    const next = f.bars("a")[0];
    f.pointer("pointerdown", 1.5, next); f.pointer("pointermove", 2.5, next); f.pointer("pointerup", 2.5, next);
    f.root.dispatchEvent(new PointerEvent("lostpointercapture", { pointerId: 1 }));
    await drain();
    check(f.calls.filter(call => call.operation === "move").length === 1, "놓은 뒤 정상 캡처 해제가 이동을 취소함");
    f.commit.resolve(); await drain();
  } finally { f.dispose(); }
});
document.body.replaceChildren();
const output = document.createElement("pre"); output.id = "results"; output.textContent = JSON.stringify(results); document.body.append(output);
