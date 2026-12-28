// 새 영상 편집 창의 마우스 조작을 실제 엔진으로 확인합니다.
import assert from "node:assert/strict";
import path from "node:path";
import { openLab, sampleVideo, delay } from "../EzShot.Desktop.ImageTests/window-lab.mjs";
const portable = path.resolve(process.argv[2] ?? "artifacts/dev/EzShot-tauri-rust-preview");
let ids = {}, last;
const lab = await openLab({ kind: "video", portable, native: { open_files: [] }, prepare: async context => {
  const { end, effect } = await sampleVideo(context);
  ids.mosaic = (await effect("Mosaic", [.1, .1, .3, .3], 0, end * .6)).selection.primary.id; ids.box = (await effect("Rectangle", [.5, .2, .3, .4], end * .1, end * .5)).selection.primary.id;
  ids.text = (await effect("Text", [.2, .7, .5, .15], end * .2, end * .7, { style: { text: "확인용 문구", fontSize: 40 } })).selection.primary.id;
  await context.host.call("video.command", { operation: "clearSelection" });
  await context.host.call("video.command", { operation: "seek", at: end * .3 });
}, answer: async (method, args, next) => { const value = await next(); if (value?.projectId && value.selection) last = value; return value ?? null; } });
const { page } = lab, ev = page.evaluate;
const noise = /^(video\.(cache|frame|thumbnail|waveform|interaction|draftTiles|audio|fonts)|plugin|editor_ready|window)/;
// 화면이 스스로 보내는 조회를 빼고 조작이 만든 명령만 짧게 적습니다.
const sent = async () => (await lab.calls()).filter(c => !noise.test(c.method ?? c.command)).map(c => c.method === "video.command" ? c.args.operation + JSON.stringify({ ...c.args, operation: undefined }) : (c.method ?? c.command) + JSON.stringify(c.args ?? {}));
const state = () => last;
// 속성 탭에 보이는 대상 이름입니다.
const title = () => ev(`document.querySelector(".v-properties h3 span")?.textContent`);
// 캔버스 안의 비율을 화면 좌표로 바꿉니다.
const point = (x, y) => ev(`(()=>{const c=document.querySelector(".v-frame").getBoundingClientRect();return{x:c.left+c.width*${x},y:c.top+c.height*${y}}})()`);
// 효과나 영상 안의 위치를 화면 좌표로 바꿉니다.
const at = (item, x = .5, y = .5) => { const c = state().canvas; return point((item.x + item.width * x - c.x) / c.width, (item.y + item.height * y - c.y) / c.height); };
const focusName = () => ev(`document.activeElement.className||document.activeElement.tagName`);
// 조작 하나가 만든 명령과 화면을 확인하고 실패하면 이름과 함께 바로 끝냅니다.
const step = async (name, run, check, wait = 300) => {
  try {
    await lab.clear(); await run(); await delay(wait);
    await check?.(await sent());
    console.log("통과: " + name);
  } catch (error) { throw new Error(name + ": " + error.message, { cause: error }); }
};
const effect = id => state().effects.find(item => item.id === id);
// Alt+우클릭으로 가로로 끈 채 멈추고, 놓을 자리를 돌려줍니다.
const stretch = async (from, distance) => {
  await page.mouse("mouseMoved", from, 1); await page.mouse("mousePressed", from, 1, "right");
  for (let i = 1; i <= 8; i++) { await page.mouse("mouseMoved", { x: from.x + distance * i / 8, y: from.y }, 1); await delay(12); }
  await delay(250);
  return { x: from.x + distance, y: from.y };
};
// 굵기 원의 지름과 함께 적힌 값, 영상 1픽셀이 화면에서 차지하는 크기입니다.
const brush = () => ev(`(()=>{const b=document.querySelector(".eu-brush"),t=b.querySelector("span");return b.hidden?null:{size:b.querySelector("i").getBoundingClientRect().width,text:t.hidden?"":t.textContent,scale:document.querySelector(".v-frame").getBoundingClientRect().width/${state().canvas.width}}})()`);
// 같은 명령이 정해진 횟수만 갔는지 확인합니다.
const only = (calls, name, count = 1) => assert.equal(calls.filter(call => call.startsWith(name)).length, count, name + " 횟수");
try {
  await delay(1300);
  assert.equal(await title(), "캔버스");
  await step("캔버스에서 사각형 효과를 눌러 고른다", async () => page.click(await point(.65, .205)), async calls => { only(calls, "select"); assert.equal(state().selection.primary.id, ids.box); assert.equal(await title(), "사각형"); assert.equal(await ev(`document.querySelector("[data-tab=properties]").getAttribute("aria-selected")`), "true"); });
  await step("고른 효과를 끌어 옮긴다", async () => page.drag(await point(.65, .4), await point(.7, .45)), calls => { only(calls, "effectPlace"); only(calls, "select", 0); });
  await step("고르지 않은 효과도 한 번에 끌어 옮긴다", async () => { const from = await at(effect(ids.mosaic), .3, .7); await page.drag(from, { x: from.x + 40, y: from.y + 30 }); }, calls => { only(calls, "select"); only(calls, "effectPlace"); assert.equal(state().selection.primary.id, ids.mosaic); });
  await step("실행 취소로 되돌린다", async () => lab.press("Ctrl+Z"), calls => only(calls, "undo"));
  await step("빈 곳을 누르면 선택을 푼다", async () => { await page.click(await point(.02, .9)); }, async calls => { only(calls, "clearSelection"); assert.equal(await title(), "캔버스"); });
  await step("사각형을 다시 고른다", async () => page.click(await at(effect(ids.box))), async () => assert.equal(await title(), "사각형"));
  await step("선색을 바로 바꾼다", async () => page.click('[aria-label="선색"] [aria-label="초록"]'), calls => { only(calls, "effectStyle"); assert.equal(effect(ids.box).style.strokeColor, "#FF30A46C"); });
  await step("채움색 없음에서 노랑으로 바꾼다", async () => page.click('[aria-label="채움색"] [aria-label="노랑"]'), () => assert.equal(effect(ids.box).style.fillColor, "#FFF5D90A"));
  await step("불투명도 막대를 끈다", async () => { const c = await page.center('[aria-label="불투명도 막대"]'); await page.drag({ x: c.x + 40, y: c.y }, { x: c.x - 10, y: c.y }); }, async calls => { only(calls, "effectStyle"); assert.ok(effect(ids.box).style.opacity < .6, String(effect(ids.box).style.opacity)); assert.match(await focusName(), /v-viewport/); }, 600);
  await step("선 굵기를 끌어서 바꾼다", async () => { const c = await page.center('[aria-label="선 굵기"]'); await page.drag(c, { x: c.x + 60, y: c.y }); }, async calls => { only(calls, "effectStyle"); assert.equal(effect(ids.box).style.strokeWidth, 14); assert.match(await focusName(), /v-viewport/); }, 600);
  await step("선 굵기를 적고 Enter로 확정한다", async () => { await page.click('[aria-label="선 굵기"]'); await ev(`document.activeElement.select()`); await page.send("Input.insertText", { text: "6" }); await lab.press("Enter"); }, async calls => { only(calls, "effectStyle"); assert.equal(effect(ids.box).style.strokeWidth, 6); assert.match(await focusName(), /v-viewport/); });
  await step("선 굵기를 적다가 Esc로 되돌린다", async () => { await page.click('[aria-label="선 굵기"]'); await ev(`document.activeElement.select()`); await page.send("Input.insertText", { text: "99" }); await lab.press("Esc"); }, async calls => { assert.deepEqual(calls, []); assert.equal(await ev(`document.querySelector('[aria-label="선 굵기"]').value`), "6"); });
  await step("Alt+우클릭으로 끌면 고른 사각형의 굵기가 초안으로 보이고 한 번만 확정된다", async () => {
    await ev(`void window.addEventListener("contextmenu",event=>{window.__menu=event.defaultPrevented})`);
    const end = await stretch(await point(.3, .6), 40), now = await brush(); assert.equal(now.text, "선 굵기 26 px"); assert.ok(Math.abs(now.size - 26 * now.scale) < .1, JSON.stringify(now));
    assert.ok((await lab.calls("video.draftTiles")).length > 0); assert.equal(effect(ids.box).style.strokeWidth, 6); await page.mouse("mouseReleased", end, 1, "right"); await delay(80); assert.equal(await ev("window.__menu"), true);
  }, async calls => { only(calls, "effectStyle"); assert.equal(calls.length, 1, calls.join(" | ")); assert.equal(effect(ids.box).style.strokeWidth, 26); assert.equal(await brush(), null); }, 600);
  await step("굵기를 끌다가 Esc를 누르면 처음 굵기로 돌아간다", async () => { const end = await stretch(await point(.3, .6), 60); await lab.press("Esc"); await page.mouse("mouseReleased", end, 1, "right"); }, async calls => { assert.deepEqual(calls, []); assert.equal(await ev(`document.querySelector('[aria-label="선 굵기"]').value`), "26"); assert.equal(await ev(`document.querySelector(".v-viewport").classList.contains("v-inspecting")`), false); }, 600);
  await step("도형 도구는 포인터에 굵기를 원으로 보이고 끌면 다음에 그릴 굵기만 바뀐다", async () => {
    await lab.press("a"); await page.mouse("mouseMoved", await point(.3, .6)); await delay(80); const before = await brush(); assert.equal(before.text, ""); assert.ok(before.size > 0);
    await page.mouse("mouseReleased", await stretch(await point(.3, .6), 20), 1, "right"); await delay(200); assert.ok((await brush()).size > before.size + 9 * before.scale); await lab.press("v");
  }, async calls => { only(calls, "video.preferences"); only(calls, "effectStyle", 0); only(calls, "addEffect", 0); assert.equal(await brush(), null); });
  await step("텍스트 효과를 고른다", async () => page.click(await at(effect(ids.text))), async () => assert.equal(await title(), "텍스트"));
  await step("글꼴을 바꾼다", async () => { await ev(`(()=>{const s=document.querySelector('[aria-label="글꼴"]');s.value="Arial";s.dispatchEvent(new Event("change",{bubbles:true}))})()`); }, calls => { only(calls, "effectStyle"); assert.equal(effect(ids.text).style.fontFamily, "Arial"); });
  await step("가운데 정렬로 바꾼다", async () => page.click('[aria-label="텍스트 정렬"] [aria-label="가운데 정렬"]'), () => assert.equal(effect(ids.text).style.textAlignment, "Center"));
  await step("글 칸에 적고 Enter로 확정한다", async () => { await page.click('[aria-label="텍스트 내용"]'); await ev(`document.activeElement.select()`); await page.send("Input.insertText", { text: "바꾼 글" }); await delay(150); await lab.press("Enter"); }, async calls => { only(calls, "effectStyle"); assert.equal(effect(ids.text).style.text, "바꾼 글"); assert.match(await focusName(), /v-viewport/); }, 600);
  await step("텍스트를 두 번 눌러 그 자리에서 고친다", async () => {
    const e = effect(ids.text), p = await at(e);
    await page.click(p); await delay(140); await page.send("Input.dispatchMouseEvent", { type: "mousePressed", ...p, button: "left", buttons: 1, clickCount: 2 }); await page.send("Input.dispatchMouseEvent", { type: "mouseReleased", ...p, button: "left", clickCount: 2 });
    await delay(300); assert.equal(await ev(`getComputedStyle(document.querySelector(".v-inline-text")).fontFamily`), "Arial"); await ev(`document.activeElement.select()`); await page.send("Input.insertText", { text: "직접 고침" }); await lab.press("v"); await lab.press("Enter"); }, async () => { assert.match(effect(ids.text).style.text, /^직접 고침/); assert.equal(await ev(`!!document.querySelector(".v-inline-text")`), false); });
  await step("R 키로 모자이크를 그린다", async () => { await lab.press("r"); await delay(80); assert.equal(await title(), "모자이크"); await page.drag(await point(.75, .75), await point(.95, .95)); }, async calls => { only(calls, "addEffect"); assert.equal(state().effects.length, 4); assert.equal(await title(), "모자이크"); assert.equal(await ev(`document.querySelector("[data-tool=Mosaic]").getAttribute("aria-pressed")`), "true"); }, 500);
  await step("도구를 켠 채 강도를 바꾸면 방금 그린 모자이크와 다음 모양이 함께 바뀐다", async () => { await page.click('[aria-label="강도"]'); await ev(`document.activeElement.select()`); await page.send("Input.insertText", { text: "33" }); await lab.press("Enter"); }, calls => { only(calls, "effectStyle"); only(calls, "video.preferences"); assert.equal(state().effects.at(-1).style.strength, 33); });
  await step("T 키로 텍스트를 그 자리에 쓴다", async () => { await lab.press("t"); await page.drag(await point(.3, .3), await point(.5, .4)); await delay(150); await page.send("Input.insertText", { text: "새 글" }); await lab.press("Enter"); }, async calls => { only(calls, "addEffect"); assert.equal(state().effects.at(-1).style.text, "새 글"); }, 500);
  await step("Esc로 도구를 끈다", async () => lab.press("Esc"), async () => assert.equal(await ev(`document.querySelector("[data-act=select]").getAttribute("aria-pressed")`), "true"));
  await step("그리기 메뉴에서 직선을 고르고 끈다", async () => { await page.click("[data-menu=draw]"); await ev(`[...document.querySelectorAll(".eu-menu button")].find(b=>b.textContent.startsWith("직선")).click()`); await delay(60); assert.equal(await ev(`document.querySelector("[data-menu=draw] span").textContent`), "직선"); await lab.press("Esc"); }, async () => assert.equal(await ev(`document.querySelector("[data-menu=draw] span").textContent`), "그리기"));
  for (const name of ["new", "settings", "edit", "quality"]) await step(name + " 메뉴를 연다", async () => { await page.click(`[data-menu=${name}]`); await lab.press("Esc"); }, async calls => { assert.deepEqual(calls, []); assert.equal(await ev(`!!document.querySelector(".eu-menu")`), false); });
  // 타임라인에 초점을 맞추고 단축키를 전달합니다.
  const shortcut = async (key, options) => { await ev('document.querySelector(".v-timeline").focus()'); await lab.press(key, options); };
  await step("방향키 탐색", () => shortcut("ArrowRight"), calls => only(calls, "seek"));
  await step("처음으로 탐색", () => shortcut("Home"), async () => { const calls = (await lab.calls("video.command")).filter(c => c.args.operation === "seek"); assert.equal(calls.length, 1); assert.equal(calls[0].args.at, 0); });
  for (const korean of [false, true]) for (const [key, selector] of [["V","[data-act=select]"],["C","[data-act=cut-tool]"],["T","[data-menu=draw]"],["R","[data-tool=Mosaic]"]]) await step(`${korean ? "한글" : "영문"} ${key} 도구`, () => shortcut(key, { korean }), async () => assert.equal(await ev(`document.querySelector('${selector}').getAttribute("aria-pressed")`), "true"));
  for (const [w,h] of [[1150,760],[720,470],[900,560]]) await step(`${w}×${h} 배치`, () => page.resize(w,h), async () => assert.deepEqual(await lab.layout(), []));
  await step("화면 오류 없음", async () => {}, () => assert.deepEqual(page.logs, []));
} finally { await lab.close(); }
