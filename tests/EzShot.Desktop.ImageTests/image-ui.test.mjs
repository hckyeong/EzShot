import assert from "node:assert/strict";
import { registerHooks } from "node:module";
import { test } from "node:test";

// 화면 코드는 확장자 없이 서로를 불러오므로 Node에서도 같은 TypeScript 파일을 찾게 합니다.
registerHooks({ resolve: (specifier, context, next) => next(specifier.startsWith(".") && !/\.\w+$/.test(specifier) ? specifier + ".ts" : specifier, context) });
const source = "../../src/EzShot.Desktop/src/";
const { dragImageNumber, imageTextKey } = await import(source + "image-editor-controls.ts");
const { parseImageFrame } = await import(source + "image-editor-frame.ts");
const { imageEditorView } = await import(source + "image-editor-view.ts");
const { findShortcuts, shortcutTitle, ShortcutTools } = await import(source + "shortcuts.ts");

test("명령·왼쪽 도구·속성·편집 화면·최근 캡처·효과·배율 순서를 유지한다", () => {
  const view = imageEditorView();
  const choices = ["ie-command", "copyAll", '"save"', "eu-tools", "ie-options", "ie-surface", "ie-side", "ie-panel-history", "ie-panel-effects", "ie-footer", "ie-zoom"];
  let offset = 0;
  for (const name of choices) {
    const next = view.indexOf(name, offset);
    assert.ok(next >= offset, name);
    offset = next + name.length;
  }
  assert.match(view, /class="eu-tools"[^>]*aria-orientation="vertical"/);
  assert.match(view, /role="status"/);
});

test("단추 설명은 단축키 표와 같은 키를 보인다", () => {
  const view = imageEditorView();
  for (const id of ["undo", "redo", "help", "copyAll", "save", "duplicate", "forward", "backward", "list.copy", "list.save", "list.delete", "zoomOut", "fit", "actual"]) {
    const [tag] = view.slice(view.indexOf(`data-action="${id}"`)).split(">");
    assert.ok(tag.includes(`title="${shortcutTitle("image", id)}"`), `${id}: ${tag}`);
  }
});

// 텍스트 조합을 보존하면서 지우개 E를 기존 도구 단축키에 함께 연결합니다.
test("한글 조합 Enter와 Shift+Enter는 확정하지 않고 원래 도구 단축키는 보존한다", () => {
  assert.equal(imageTextKey("Enter", false, true), null);
  assert.equal(imageTextKey("Enter", true, false), null);
  assert.equal(imageTextKey("Enter", false, false), "apply");
  assert.equal(imageTextKey("Escape", false, false), "cancel");
  const tools = new ShortcutTools("image");
  for (const [key, id] of [["m", "MarqueeSelection"], ["l", "LassoSelection"], ["g", "BucketFill"], ["e", "Eraser"]]) {
    const [item] = findShortcuts("image", { key, code: "Key" + key.toUpperCase(), ctrlKey: false, altKey: false, shiftKey: false, metaKey: false }, "canvas");
    assert.equal(tools.pick(item), id);
  }
});

test("숫자 끌기는 6 DIP 이후 첫 이동 축을 고정하고 원래 단계만 사용한다", () => {
  const origin = { x: 0, y: 0, value: 4, axis: null };
  assert.equal(dragImageNumber(origin, 5, -4, 0, 10, 1), null);
  assert.equal(dragImageNumber(origin, 6, 1, 0, 10, 1), 5);
  assert.equal(dragImageNumber(origin, 12, -80, 0, 10, 1), 6);
  assert.equal(dragImageNumber(origin, -90, 0, 0, 10, 1), 0);
  const vertical = { x: 0, y: 0, value: 3, axis: null };
  assert.equal(dragImageNumber(vertical, 0, -12, 0, 10, 2), 7);
  assert.equal(dragImageNumber(vertical, 70, 6, 0, 10, 2), 1);
});

test("원시 RGBA 패킷은 알파를 바꾸지 않고 잘린 레코드를 거절한다", () => {
  const buffer = new ArrayBuffer(48);
  const header = new DataView(buffer);
  header.setUint32(0, 0x4d495a45, true);
  for (const offset of [4, 8, 12, 16, 36, 40]) header.setInt32(offset, 1, true);
  header.setFloat32(20, 1, true);
  new Uint8Array(buffer, 44).set([12, 34, 56, 128]);
  assert.deepEqual([...parseImageFrame(buffer).parts[0].pixels], [12, 34, 56, 128]);
  assert.throws(() => parseImageFrame(buffer.slice(0, -1)), /범위/);
});
