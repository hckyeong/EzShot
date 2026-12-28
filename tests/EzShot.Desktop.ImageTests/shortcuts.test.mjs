import assert from "node:assert/strict";
import { test } from "node:test";
import {
  ShortcutTools, findShortcuts, runShortcut, shortcutById, shortcutChord, shortcutInput, shortcutLabel, shortcutTitle, shortcuts
} from "../../src/EzShot.Desktop/src/shortcuts.ts";

const order = ["Ctrl", "Alt", "Shift"];
const codes = { "[": "BracketLeft", "]": "BracketRight", "=": "Equal", "-": "Minus", "\\": "Backslash", Space: "Space" };
const keys = { Space: " ", Esc: "Escape", "←": "ArrowLeft", "→": "ArrowRight", "↑": "ArrowUp", "↓": "ArrowDown" };

// 표의 표기를 실제 브라우저가 전달하는 입력 값으로 바꿉니다.
function press(chord, extra = {}) {
  const parts = chord.split("+"), main = parts.at(-1);
  const letter = /^[A-Z]$/.test(main), digit = /^\d$/.test(main);
  const event = {
    key: letter ? main.toLowerCase() : keys[main] ?? main,
    code: letter ? `Key${main}` : digit ? `Digit${main}` : codes[main] ?? keys[main] ?? main,
    ctrlKey: parts.includes("Ctrl"), altKey: parts.includes("Alt"), shiftKey: parts.includes("Shift"), metaKey: false,
    repeat: false, isComposing: false, defaultPrevented: false, target: null, ...extra
  };
  event.preventDefault = () => { event.defaultPrevented = true; };
  return event;
}

test("같은 창의 같은 범위에는 같은 키를 두 번 배정하지 않는다", () => {
  for (const [window, table] of Object.entries(shortcuts)) {
    const used = new Map(), ids = new Set();
    for (const item of table) {
      assert.ok(!ids.has(item.id), `${window} ${item.id} 이름 중복`);
      ids.add(item.id);
      assert.ok(item.label && item.group, `${window} ${item.id} 표시 이름`);
      assert.ok(item.keys.length || item.show, `${window} ${item.id} 키 또는 표시 문구`);
      for (const key of item.keys) {
        const name = `${item.place ?? "창 전체"}|${key}`;
        assert.ok(!used.has(name), `${window} ${name}: ${used.get(name)} / ${item.id}`);
        used.set(name, item.id);
      }
    }
  }
});

test("보조키는 정해진 순서로만 적고 넣지 않기로 한 조합은 표에 없다", () => {
  for (const [window, table] of Object.entries(shortcuts)) for (const item of table) for (const key of item.keys) {
    const modifiers = key.split("+").slice(0, -1);
    assert.deepEqual(modifiers, order.filter(name => modifiers.includes(name)), `${window} ${key}`);
    assert.ok(modifiers.length < 3, `${window} ${key}는 전역 캡처 단축키와 겹칠 수 있다`);
    assert.ok(!["Tab", "Alt+Space"].includes(key), `${window} ${key}`);
  }
  for (const key of ["H", "Z", "D", "X", "Ctrl+M"]) assert.deepEqual(findShortcuts("image", press(key), "canvas"), [], key);
  for (const key of ["I", "O", "M"]) assert.deepEqual(findShortcuts("video", press(key), "window"), [], key);
});

test("표의 모든 키는 실제 입력에서 그 동작 하나로 이어진다", () => {
  for (const [window, table] of Object.entries(shortcuts)) for (const item of table) for (const key of item.keys) {
    const found = findShortcuts(window, press(key), item.place ?? "window");
    assert.equal(found[0]?.id, item.id, `${window} ${key}`);
    assert.equal(shortcutChord(press(key)), key);
  }
});

test("한글 입력 상태와 입력기 처리 중인 글자는 자판 위치로 판별한다", () => {
  for (const [key, code, id] of [["ㅡ", "KeyM", "tool.marquee"], ["Process", "KeyT", "tool.text"], ["ㅍ", "KeyV", "tool.select"], ["ㅣ", "KeyL", "tool.lasso"]])
    assert.equal(findShortcuts("image", press("M", { key, code }), "canvas")[0]?.id, id, key);
  assert.equal(findShortcuts("image", press("Ctrl+J", { key: "ㅓ" }), "canvas")[0]?.id, "duplicate");
  assert.equal(findShortcuts("video", press("Shift+R", { key: "ㄲ" }), "window")[0]?.id, "tool.hide.next");
  // 영문 자판 배열이 다르면 자리보다 입력된 글자를 따릅니다.
  assert.equal(findShortcuts("image", press("A", { key: "a", code: "KeyQ" }), "canvas")[0]?.id, "tool.arrow");
  assert.equal(findShortcuts("image", press("Ctrl+0", { key: "0", code: "Numpad0" }), "canvas")[0]?.id, "fit");
  assert.equal(findShortcuts("image", press("Ctrl+=", { key: "+", code: "NumpadAdd" }), "canvas")[0]?.id, "zoomIn");
  assert.equal(findShortcuts("image", press("Ctrl+Shift+]", { key: "}" }), "canvas")[0]?.id, "front");
});

test("보조키가 정확히 같을 때만 실행하고 Windows 키가 함께 눌리면 무시한다", () => {
  assert.equal(findShortcuts("video", press("←"), "window")[0].id, "frame.prev");
  assert.equal(findShortcuts("video", press("Shift+←"), "window")[0].id, "frame.prev.far");
  assert.equal(findShortcuts("video", press("Alt+←"), "window")[0].id, "shift.prev");
  assert.equal(findShortcuts("video", press("Alt+Shift+←"), "window")[0].id, "shift.prev.far");
  assert.deepEqual(findShortcuts("video", press("Ctrl+←"), "window"), []);
  assert.deepEqual(findShortcuts("image", press("Ctrl+M"), "canvas"), []);
  assert.deepEqual(findShortcuts("image", press("Shift+V"), "canvas"), []);
  assert.deepEqual(findShortcuts("image", press("V", { metaKey: true }), "canvas"), []);
  assert.equal(findShortcuts("video", press("Delete"), "window")[0].id, "delete");
  assert.equal(findShortcuts("video", press("Shift+Delete"), "window")[0].id, "rippleDelete");
});

test("목록과 캔버스는 같은 키에 자신의 동작을 먼저 사용한다", () => {
  assert.equal(findShortcuts("image", press("Ctrl+S"), "canvas")[0].id, "save");
  assert.equal(findShortcuts("image", press("Ctrl+S"), "list")[0].id, "list.save");
  assert.equal(findShortcuts("image", press("Ctrl+A"), "canvas")[0].id, "selectAll");
  assert.equal(findShortcuts("image", press("Ctrl+A"), "list")[0].id, "list.all");
  assert.equal(findShortcuts("image", press("Delete"), "list")[0].id, "list.delete");
  assert.deepEqual(findShortcuts("video", press("←"), "canvas").map(item => item.id), ["nudge", "frame.prev"]);
  assert.deepEqual(findShortcuts("video", press("Ctrl+A"), "list").map(item => item.id), ["list.all", "selectAll"]);
});

// 지정한 선택자에 해당하는 요소처럼 동작하는 입력 대상을 만듭니다.
function field(kind) {
  const match = selector => kind === "textarea" ? selector.includes("textarea")
    : kind === "text" ? selector.includes("input:not(") : selector.includes(`input[type='${kind}']`);
  return { closest: selector => match(selector) ? {} : null, matches: match };
}

test("입력 칸에서는 실행하지 않고 막대와 확인란은 자신의 키만 처리한다", () => {
  assert.equal(shortcutInput(field("textarea")), true);
  assert.equal(shortcutInput(field("text")), true);
  assert.equal(shortcutInput(field("range")), false);
  assert.equal(shortcutInput(null), false);
  const run = (key, target, extra) => {
    let ran = 0; const event = press(key, { target, ...extra });
    return [runShortcut("video", event, "window", () => { ran++; }), ran, event.defaultPrevented];
  };
  assert.deepEqual(run("V", field("text")), [false, 0, false]);
  assert.deepEqual(run("Space", field("textarea")), [false, 0, false]);
  assert.deepEqual(run("←", field("range")), [false, 0, false]);
  assert.deepEqual(run("Space", field("range")), [true, 1, true]);
  assert.deepEqual(run("Space", field("checkbox")), [false, 0, false]);
  assert.deepEqual(run("V", field("checkbox")), [true, 1, true]);
  assert.deepEqual(run("V", null, { isComposing: true }), [false, 0, false]);
});

test("재생과 도구는 누르고 있어도 한 번만, 이동은 계속 실행한다", () => {
  const count = (window, key, place = "window") => {
    let ran = 0;
    for (const repeat of [false, true, true]) runShortcut(window, press(key, { repeat }), place, () => { ran++; });
    return ran;
  };
  assert.equal(count("video", "Space"), 1);
  assert.equal(count("video", "Q"), 1);
  assert.equal(count("image", "M", "canvas"), 1);
  assert.equal(count("image", "Shift+R", "canvas"), 1);
  assert.equal(count("video", "→"), 3);
  assert.equal(count("video", "Alt+→"), 3);
  assert.equal(count("image", "←", "canvas"), 3);
  for (const [window, table] of Object.entries(shortcuts)) for (const item of table)
    if (item.tools || item.id === "play") assert.ok(!item.repeat, `${window} ${item.id}`);
});

test("현재 범위에서 쓸 수 없는 동작은 창 전체 항목으로 넘긴다", () => {
  const used = [];
  assert.equal(runShortcut("video", press("←"), "canvas", item => { used.push(item.id); return item.id !== "nudge"; }), true);
  assert.deepEqual(used, ["nudge", "frame.prev"]);
  const event = press("Ctrl+S");
  assert.equal(runShortcut("image", event, "canvas", () => false), false);
  assert.equal(event.defaultPrevented, false);
});

test("글자는 마지막에 쓴 도구를, Shift+글자는 다음 도구를 고른다", () => {
  const tools = new ShortcutTools("image");
  const shape = shortcutById("image", "tool.shape"), next = shortcutById("image", "tool.shape.next");
  assert.equal(tools.pick(shape), "Rectangle");
  assert.equal(tools.pick(next), "Ellipse");
  assert.equal(tools.pick(shape), "Ellipse");
  assert.equal(tools.pick(next), "Line");
  assert.equal(tools.pick(next), "Rectangle");
  tools.use("Line");
  assert.equal(tools.pick(shape), "Line");
  assert.equal(tools.key("Line"), "U");
  assert.equal(tools.key("Rectangle"), "Shift+U");
  assert.equal(tools.key("Ellipse"), "");
  assert.equal(tools.key("Emoji"), "");
  assert.equal(new ShortcutTools("video").pick(shortcutById("video", "tool.hide.next")), "Blur");
});

test("표시 문구는 표의 대표 키를 그대로 사용한다", () => {
  assert.equal(shortcutLabel("image", "redo"), "Ctrl+Y");
  assert.equal(shortcutLabel("image", "pan"), "Space+끌기");
  assert.equal(shortcutTitle("image", "save", "저장"), "저장 (Ctrl+S)");
  assert.equal(shortcutTitle("video", "play"), "재생·일시정지 (Space)");
  assert.throws(() => shortcutById("video", "없는 동작"), /단축키 표/);
});
