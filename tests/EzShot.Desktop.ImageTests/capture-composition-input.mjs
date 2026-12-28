import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { createRequire } from "node:module";
import vm from "node:vm";
const require = createRequire(new URL("../../src/EzShot.Desktop/package.json", import.meta.url));
const ts = require("typescript");
const source = (await readFile(new URL("../../src/EzShot.Desktop/src/image-editor.ts", import.meta.url), "utf8"))
  .replace(/^import .*$/gm, "") + "\nexport { ImageEditor };";
const compiled = ts.transpileModule(source, { compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.CommonJS } }).outputText;
const sandbox = { exports: {}, AbortController, Blob, URL, window: { innerWidth: 1000, innerHeight: 700 } };
vm.runInNewContext(compiled, sandbox);
const { ImageEditor } = sandbox.exports;

// 브라우저나 실제 포인터 없이 입력 큐와 준비 응답의 순서만 제어합니다.
function editor() {
  const e = Object.create(ImageEditor.prototype), calls = [], errors = [];
  let ready;
  const preparation = new Promise(resolve => { ready = resolve; });
  const state = { generation: 3, width: 640, height: 480 };
  Object.assign(e, { life: new AbortController(), queue: Promise.resolve(), state, zoom: .25,
    captures: [{ id: "a" }, { id: "b" }], captureSelection: new Set(["a", "b"]),
    capturePress: { id: "b", point: { x: 700, y: 300 }, latest: { x: 700, y: 300 }, pointer: 1,
      hotSpot: { x: .5, y: .5 }, generation: 3, dragging: false, control: false, shift: false },
    history: { setPointerCapture() {}, hasPointerCapture() { return false; } },
    surface: { style: {}, getBoundingClientRect() { return { left: 100, top: 100, width: 160, height: 120 }; } },
    scroll: { scrollLeft: 0, scrollTop: 0, clientWidth: 600, clientHeight: 600, getBoundingClientRect() { return { left: 0, top: 0, right: 600, bottom: 600 }; } },
    status: { textContent: "" }, frame: { slide(by) { calls.push({ method: "slide", args: by }); } },
    context: { api: {
      async call(method, args) {
        calls.push({ method, args });
        if (method === "image.history.prepareDrop") return preparation;
        if (method === "image.history.transfer") return ["a.png", "b.png"];
        if (method === "image.history.drag") return { transferred: true };
        if (method === "image.insert") return { ...state, width: 700, height: 510, origin: { x: 60, y: 30 } };
        throw new Error(method);
      },
      async bytes() { return new ArrayBuffer(4); }
    } },
    completeText() {}, flushPointer() {}, clearDropPreview() {}, requestFrame() {}, showZoom() {}, drawOverlay() {},
    notify(error) { errors.push(String(error)); }, setState(next) { this.state = next; },
    selectCapture(...args) { calls.push({ method: "selectCapture", args }); },
    async fileDrag() {}, fit() { throw new Error("합성 후 배율이 바뀌면 안 됩니다."); }
  });
  return { e, calls, errors, ready: () => ready([{ id: "a", width: 80, height: 60 }, { id: "b", width: 40, height: 20 }]) };
}

// 내부 큐에 다시 예약된 삽입까지 끝나게 하며 실제 시간 지연은 만들지 않습니다.
async function drain(e) { for (let i = 0; i < 4; i++) { await e.queue; await new Promise(resolve => setImmediate(resolve)); } }

// 준비 전에 놓아도 선택 기록과 음수 원본 좌표가 정확히 한 번 삽입됩니다.
{
  const { e, calls, errors, ready } = editor();
  e.captureMove({ pointerId: 1, clientX: 90, clientY: 95, preventDefault() {} });
  e.captureUp({ pointerId: 1, clientX: 90, clientY: 95 });
  ready(); await drain(e);
  const inserted = calls.filter(x => x.method === "image.insert");
  assert.equal(inserted.length, 1);
  assert.deepEqual(JSON.parse(JSON.stringify(inserted[0].args)), { generation: 3, ids: ["a", "b"], x: -60, y: -30 });
  assert.ok(!calls.some(x => x.method === "image.history.transfer" || x.method === "image.history.drag"));
  assert.equal(e.zoom, .25); assert.equal(e.state.width, 700); assert.equal(e.capturePress, null);
  // 캔버스가 왼쪽 위로 넓어진 만큼 화면을 옮겨 보던 사진과 이전 그림을 같은 자리에 둡니다.
  assert.deepEqual([e.scroll.scrollLeft, e.scroll.scrollTop], [15, 7.5]);
  assert.deepEqual(JSON.parse(JSON.stringify(calls.filter(x => x.method === "slide").map(x => x.args))), [{ x: 60, y: 30 }]);
  assert.deepEqual(errors, []);
}

// 준비 중 취소하거나 다른 문서로 넘어간 늦은 응답은 캔버스를 바꾸지 않습니다.
for (const replace of [false, true]) {
  const { e, calls, errors, ready } = editor();
  e.captureMove({ pointerId: 1, clientX: 90, clientY: 95, preventDefault() {} });
  await new Promise(resolve => setImmediate(resolve));
  if (replace) e.state = { ...e.state, generation: 4 };
  e.cancelCaptureDrag(); ready(); await drain(e);
  assert.ok(!calls.some(x => x.method === "image.insert"));
  assert.equal(e.ownDrag, undefined); assert.deepEqual(errors, []);
}

// 이동 임계값 전 단순 클릭은 기존 기록 열기를 유지합니다.
{
  const { e, calls } = editor();
  e.captureUp({ pointerId: 1, clientX: 700, clientY: 300 });
  assert.equal(calls[0].method, "selectCapture"); assert.equal(calls[0].args[3], true);
}

// 창 밖 이동에서만 파일 전송 경로가 사용됩니다.
{
  const { e, calls, errors, ready } = editor();
  e.captureMove({ pointerId: 1, clientX: 1010, clientY: 300, preventDefault() {} });
  ready(); await drain(e);
  assert.equal(calls.filter(x => x.method === "image.history.drag").length, 1);
  assert.ok(!calls.some(x => x.method === "image.insert")); assert.deepEqual(errors, []);
}
console.log("목록 합성 입력 검사 통과: 빠른 놓기·복수 선택·음수 좌표·보던 자리 유지·취소·세대 교체·클릭·외부 전송");
