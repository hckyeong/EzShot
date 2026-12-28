import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { createRequire } from "node:module";
import vm from "node:vm";
const require = createRequire(new URL("../../src/EzShot.Desktop/package.json", import.meta.url)), ts = require("typescript");
const sandbox = { exports: {}, window: { setTimeout }, console };
vm.createContext(sandbox);
const options = { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.CommonJS };
// 편집기를 읽을 때 바로 쓰는 실제 함수를 먼저 준비하고 같은 exports를 이어서 씁니다.
for (const name of ["video-drop", "shortcuts"]) {
  const helper = await readFile(new URL(`../../src/EzShot.Desktop/src/${name}.ts`, import.meta.url), "utf8");
  vm.runInContext(ts.transpileModule(helper, { compilerOptions: options }).outputText, sandbox);
}
Object.assign(sandbox, sandbox.exports);
const source = (await readFile(new URL("../../src/EzShot.Desktop/src/video-editor.ts", import.meta.url), "utf8"))
  .replace(/^import .*$/gm, "") + "\nexport { VideoEditor };";
// 실제 이벤트 메서드 본문을 DOM 없는 인스턴스에 연결하도록 화살표 필드만 메서드로 변환합니다.
const methods = context => {
  const visit = node => {
    if (ts.isPropertyDeclaration(node) && node.initializer && ts.isArrowFunction(node.initializer)) {
      const fn = node.initializer;
      return ts.factory.createMethodDeclaration([...(node.modifiers ?? []), ...(fn.modifiers ?? [])], undefined, node.name,
        undefined, fn.typeParameters, fn.parameters, fn.type, ts.isBlock(fn.body) ? fn.body : ts.factory.createBlock([ts.factory.createReturnStatement(fn.body)]));
    }
    return ts.visitEachChild(node, visit, context);
  };
  return node => ts.visitNode(node, visit);
};
vm.runInContext(ts.transpileModule(source, { compilerOptions: options, transformers: { before: [methods] } }).outputText, sandbox);
const { VideoEditor } = sandbox.exports;

// 영상 준비 응답만 지연하고 실제 포인터·재생·파일은 사용하지 않습니다.
function fixture(sourceMode = false) {
  const e = Object.create(VideoEditor.prototype), calls = [], errors = [];
  let ready;
  const pending = new Promise(resolve => { ready = resolve; });
  const items = [{ id: "a", width: 40, height: 20 }, { id: "b", width: 20, height: 40 }];
  const drop = { replaceChildren() {}, hidden: true }, library = { focus() {} };
  Object.assign(e, { disposed: false, queue: Promise.resolve(), selectedAssets: new Set(["a", "b"]),
    state: { projectId: "p", revision: 1, sourceMode, position: sourceMode ? .2 : 2.5,
      canvas: { x: 0, y: 0, width: 100, height: 80 }, view: { zoom: 1, offsetX: 0, offsetY: 0 },
      clips: [{ id: "old", placementId: "old" }], placements: [{ id: "old", x: 0, y: 0, width: 100, height: 80 }], effects: [],
      assets: items.map(item => ({ ...item, available: true })) },
    stage: { left: 50, top: 20, scale: .5 },
    viewport: { clientWidth: 600, clientHeight: 400, getBoundingClientRect() { return { left: 0, top: 0, right: 600, bottom: 400 }; } },
    timeline: { root: { getBoundingClientRect() { return { left: 0, top: 500, right: 1000, bottom: 700 }; } }, targetAt() { return { at: 4, trackId: "track" }; } },
    assetDrag: { pointer: 1, assetId: "b", projectId: "p", start: { x: 800, y: 200 }, latest: { x: 800, y: 200 }, moved: false, ids: [] },
    root: { classList: { add() {}, remove() {} }, setPointerCapture() {}, hasPointerCapture() { return false; } },
    find(selector) { return selector === ".v-assets" ? library : drop; },
    stop() {}, canvasCancel() {}, renderAssets() {}, controls() {}, effectOptions() {}, showAssetDrop() {}, placeStage() {}, drawGuides() {},
    status(error) { errors.push(String(error)); }, async fitTimeline() { calls.push({ method: "fit" }); },
    context: { api: { async call(method, args) { calls.push({ method, args }); return pending; } } },
    async update(method, args) {
      calls.push({ method, args });
      if (method === "video.program") this.state = { ...this.state, sourceMode: false, position: 2.5 };
      if (method === "video.insert") this.state = { ...this.state, revision: 2, clips: [...this.state.clips, {}, {}] };
    }, async command(operation, args) { calls.push({ method: operation, args }); }
  });
  return { e, calls, errors, ready: () => ready({ projectId: "p", at: 2.5, items }) };
}

// 중첩 비동기 준비·삽입이 끝날 때까지 실제 시간을 기다리지 않고 작업 큐만 비웁니다.
async function drain() { for (let i = 0; i < 7; i++) await new Promise(resolve => setImmediate(resolve)); }

// 원본 탭의 시각 대신 편집본 시각에 복수 영상을 넣고 축소 화면의 음수 좌표를 유지합니다.
{
  const { e, calls, errors, ready } = fixture(true);
  e.assetMove({ pointerId: 1, clientX: 20, clientY: 10, preventDefault() {} });
  e.assetUp({ pointerId: 1, clientX: 20, clientY: 10 }); ready(); await drain();
  const inserted = calls.filter(x => x.method === "video.insert"); assert.equal(inserted.length, 1);
  assert.deepEqual(JSON.parse(JSON.stringify(inserted[0].args)), { projectId: "p", assetIds: ["a", "b"], at: 2.5, x: -60, y: -20, spacing: 48 });
  assert.ok(calls.some(x => x.method === "video.program")); assert.ok(calls.some(x => x.method === "view")); assert.deepEqual(errors, []);
}

// 타임라인에 놓으면 화면 좌표 없이 기존 트랙과 스냅된 시작 시각으로 추가합니다.
{
  const { e, calls, ready } = fixture();
  e.assetMove({ pointerId: 1, clientX: 300, clientY: 600, preventDefault() {} });
  e.assetUp({ pointerId: 1, clientX: 300, clientY: 600 }); ready(); await drain();
  const inserted = calls.find(x => x.method === "video.insert");
  assert.deepEqual(JSON.parse(JSON.stringify(inserted.args)), { projectId: "p", assetIds: ["a", "b"], at: 4, trackId: "track" });
}

// 준비 중 취소와 프로젝트 교체의 늦은 응답은 삽입하지 않습니다.
for (const change of [false, true]) {
  const { e, calls, ready } = fixture();
  e.assetMove({ pointerId: 1, clientX: 20, clientY: 10, preventDefault() {} }); await drain();
  if (change) e.state = { ...e.state, projectId: "other" };
  e.cancelAssetDrag(); ready(); await drain(); assert.ok(!calls.some(x => x.method === "video.insert"));
}

// 단순 클릭은 드래그 명령을 만들지 않아 기존 목록 클릭 처리에 남습니다.
{
  const { e, calls } = fixture(); e.assetUp({ pointerId: 1, clientX: 800, clientY: 200 });
  assert.equal(e.assetDrag, undefined); assert.equal(calls.length, 0);
}

// 홀수·음수 경계와 바뀐 캔버스의 표시 배율이 네이티브 규칙에 맞습니다.
{
  const rect = sandbox.videoCanvasBounds([{ x: -1.2, y: -2.2, width: 10, height: 20 }]);
  assert.deepEqual(JSON.parse(JSON.stringify(rect)), { x: -2, y: -3, width: 12, height: 22 });
  const old = { x: 0, y: 0, width: 100, height: 80 }, next = { x: -60, y: -20, width: 160, height: 100 };
  const view = sandbox.preserveVideoDropView(old, next, { left: 50, top: 20, scale: .5 }, 600, 400);
  const scale = Math.min(600 / next.width, 400 / next.height) * view.zoom;
  assert.equal(scale, .5);
  assert.equal((600 - next.width * scale) / 2 + view.offsetX - next.x * scale, 50);
}
console.log("영상 목록 드롭 검사 통과: 복수 합성·빠른 놓기·편집본 시각·타임라인·취소·짝수 경계·배율 보존");
