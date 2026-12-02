import assert from "node:assert/strict";
import { test } from "node:test";
import { dragImageNumber, imageTextKey, imageToolKey } from "../../src/EzShot.Desktop/src/image-editor-controls.ts";
import { parseImageFrame } from "../../src/EzShot.Desktop/src/image-editor-frame.ts";
import { imageEditorView } from "../../src/EzShot.Desktop/src/image-editor-view.ts";

test("제목 아래 명령·도구·편집 화면·최근 캡처와 출력 순서를 유지한다", () => {
  const choices = ["ie-command", "ie-groups", "ie-options", "ie-surface", "ie-effects", "ie-zoom", "최근 캡처", "파일 저장", "닫기"];
  let offset = 0;
  for (const name of choices) {
    const next = imageEditorView.indexOf(name, offset);
    assert.ok(next >= offset, name);
    offset = next + name.length;
  }
  assert.match(imageEditorView, /aria-multiselectable="true"/);
  assert.match(imageEditorView, /role="status"/);
});

// 텍스트 조합을 보존하면서 지우개 E를 기존 도구 단축키에 함께 연결합니다.
test("한글 조합 Enter와 Shift+Enter는 확정하지 않고 원래 도구 단축키는 보존한다", () => {
  assert.equal(imageTextKey("Enter", false, true), null);
  assert.equal(imageTextKey("Enter", true, false), null);
  assert.equal(imageTextKey("Enter", false, false), "apply");
  assert.equal(imageTextKey("Escape", false, false), "cancel");
  assert.equal(imageToolKey("M"), "MarqueeSelection");
  assert.equal(imageToolKey("L"), "LassoSelection");
  assert.equal(imageToolKey("G"), "BucketFill");
  assert.equal(imageToolKey("E"), "Eraser");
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
