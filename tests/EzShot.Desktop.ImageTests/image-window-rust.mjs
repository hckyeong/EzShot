// 새 이미지 편집 창의 마우스·키보드 조작을 실제 엔진으로 확인합니다. 클립보드와 창 밖 끌기는 보낸 요청만 봅니다.
import assert from "node:assert/strict";
import fs from "node:fs/promises";
import path from "node:path";
import { openLab, samplePictures, delay } from "./window-lab.mjs";
import { repo } from "./image-test-host.mjs";

const portable = path.resolve(process.argv[2] ?? "artifacts/dev/EzShot-tauri-rust-preview");
const { tools } = JSON.parse(await fs.readFile(path.join(repo, "src/EzShot.RustHost/src/image/catalog.json"), "utf8"));
const saved = path.join(repo, "artifacts", "lab", "saved-" + process.pid);
await fs.mkdir(saved, { recursive: true });
const lab = await openLab({ kind: "image", portable, native: { open_files: [], save_file: null, pick_folder: saved }, prepare: samplePictures, answer: async (method, args, next) => {
  if (method === "image.copy" || method === "image.paste") return next("image.status", {});
  if (/^image\.history\.(copy|drag|transfer)$/.test(method)) return method.endsWith("transfer") ? [] : null;
} });
const { page, host, press } = lab, ev = page.evaluate;
const state = () => host.call("image.status", {});
const noise = /^(image\.(frame|zoom|preferences|history$|history\.(dimensions|thumbnail)|catalog|status|fonts|effect\.preview)|plugin|editor_ready|window)/;
// 화면이 스스로 보내는 조회를 빼고 조작이 만든 명령만 짧게 적습니다.
const sent = async () => (await lab.calls()).filter(call => !noise.test(call.method ?? call.command)).map(call => {
  const { generation, ...rest } = call.args ?? {}, name = call.method ?? call.command;
  return name === "image.command" ? rest.action : name === "image.tool" ? "tool:" + rest.tool : name + (Object.keys(rest).length ? JSON.stringify(rest) : "");
});
// 이미지 좌표를 화면 좌표로 바꿉니다.
const at = async (x, y) => ev(`(()=>{const s=document.querySelector(".ie-surface"),r=s.getBoundingClientRect(),z=r.width/${(await state()).width};return{x:r.left+${x}*z,y:r.top+${y}*z}})()`);
// 처음 연 그림의 왼쪽 위 픽셀이 지금 화면에서 보이는 자리입니다.
const corner = async () => { const s = await state(), r = await ev(`(()=>{const r=document.querySelector(".ie-surface").getBoundingClientRect();return{x:r.left,y:r.top,w:r.width}})()`), z = r.w / s.originalSize.width; return [r.x + s.origin.x * z, r.y + s.origin.y * z, z]; };
// 고른 항목의 경계를 손잡이에서 구합니다.
const box = async () => { const { handles } = await state(); if (!handles.length) return null; const xs = handles.slice(0, 8).map(p => p.x), ys = handles.slice(0, 8).map(p => p.y); return { x: Math.min(...xs), y: Math.min(...ys), w: Math.max(...xs) - Math.min(...xs), h: Math.max(...ys) - Math.min(...ys) }; };
const near = (a, b, by = 1.5) => assert.ok(Math.abs(a - b) <= by, `${a} ≠ ${b}`);
// 두 화면 자리가 같은지 비교합니다.
const held = async before => { const after = await corner(); before.forEach((value, index) => near(after[index], value, index < 2 ? 1 : .001)); };
// 이미지 좌표로 누른 채 움직이고, hold면 놓지 않은 채 끝 자리를 돌려줍니다.
const drag = async (from, to, { modifiers = 0, hold = false, steps = 8 } = {}) => {
  const a = await at(...from), b = await at(...to);
  await page.mouse("mouseMoved", a, modifiers); await page.mouse("mousePressed", a, modifiers);
  for (let i = 1; i <= steps; i++) { await page.mouse("mouseMoved", { x: a.x + (b.x - a.x) * i / steps, y: a.y + (b.y - a.y) * i / steps }, modifiers); await delay(10); }
  if (!hold) await page.mouse("mouseReleased", b, modifiers);
  return b;
};
const click = async (x, y, modifiers) => page.click(await at(x, y), modifiers);
// 화면 자리에서 Alt+우클릭으로 가로로 끌고, end가 있으면 그 자리에서 놓으며 null이면 누른 채 둡니다.
const stretch = async (from, distance, end) => {
  await page.mouse("mouseMoved", from, 1); await page.mouse("mousePressed", from, 1, "right");
  for (let i = 1; i <= 8; i++) { await page.mouse("mouseMoved", { x: from.x + distance * i / 8, y: from.y + i }, 1); await delay(12); }
  await delay(150);
  if (end !== null) await page.mouse("mouseReleased", end ?? { x: from.x + distance, y: from.y + 8 }, 1, "right");
};
// 굵기 원의 가운데와 지름, 함께 적힌 값입니다.
const brush = () => ev(`(()=>{const b=document.querySelector(".eu-brush"),r=b.querySelector("i").getBoundingClientRect(),t=b.querySelector("span");return b.hidden?null:{x:r.left+r.width/2,y:r.top+r.height/2,size:r.width,text:t.hidden?"":t.textContent}})()`);
// 같은 자리를 두 번 누릅니다.
const double = async (x, y) => { const p = await at(x, y); await page.click(p); await delay(140); for (const type of ["mousePressed", "mouseReleased"]) await page.send("Input.dispatchMouseEvent", { type, ...p, button: "left", buttons: type === "mousePressed" ? 1 : 0, clickCount: 2 }); };
const type = text => page.send("Input.insertText", { text });
const text = selector => ev(`document.querySelector(${JSON.stringify(selector)})?.textContent`);
const color = async (x, y) => host.call("image.sample", { generation: (await state()).generation, x, y });
const row = index => `[data-capture]:nth-child(${index + 1}) > button`, mark = index => `[data-capture]:nth-child(${index + 1}) > input`;
const picked = () => ev(`[...document.querySelectorAll("[data-capture] input")].flatMap((input,index)=>input.checked?[index]:[])`);
// 목록의 그림을 잡아 화면의 한 점까지 끌고, 놓지 않은 채 끝냅니다.
const carry = async (index, to) => {
  const a = await page.center(row(index) + " img");
  await page.mouse("mouseMoved", a); await page.mouse("mousePressed", a);
  for (let i = 1; i <= 8; i++) { await page.mouse("mouseMoved", { x: a.x + (to.x - a.x) * i / 8, y: a.y + (to.y - a.y) * i / 8 }); await delay(30); }
  await delay(200);
};
// 조작 하나가 만든 명령과 화면을 확인하고 실패하면 이름과 함께 바로 끝냅니다.
const step = async (name, run, check, wait = 260) => {
  try { await lab.clear(); await run(); await delay(wait); await check?.(await sent()); console.log("통과: " + name); }
  catch (error) { throw new Error(name + ": " + error.message, { cause: error }); }
};
// 목록이나 이미지에 초점을 두고 단축키를 누릅니다.
const key = (chord, options, place = ".ie-scroll") => ev(`document.querySelector(${JSON.stringify(place)}).focus()`).then(() => press(chord, options));
// 화면의 도구 줄이나 더 보기 목록에서 도구를 고릅니다.
const choose = tool => ev(`(async()=>{const button=document.querySelector('.eu-tools [data-tool="${tool.id}"]');if(button){if(button.getAttribute("aria-pressed")!=="true")button.click();return true}
  for(const more of document.querySelectorAll(".ie-more")){more.click();await new Promise(done=>setTimeout(done,15));const item=[...document.querySelectorAll(".eu-menu button")].find(b=>b.querySelector("span").textContent===${JSON.stringify(tool.title)});if(item){item.click();return true}more.click()}return false})()`);
// 글자 키는 마지막에 쓴 도구를 고르므로 정해진 도구가 필요할 때는 이름으로 고릅니다.
const use = async id => { await choose(tools.find(tool => tool.id === id)); await delay(150); };

try {
  await delay(1200);
  const { id } = await state(), ids = await ev(`[...document.querySelectorAll("[data-capture]")].map(row=>row.dataset.capture)`);
  assert.equal(tools.length, 34);
  assert.equal(ids.length, 4);
  for (const [width, height] of [[1150, 760], [900, 560], [720, 470]]) {
    await step(`${width}×${height}에서 도구가 왼쪽에 있고 34개 모두 고를 수 있으며 잘리거나 겹치지 않는다`, async () => {
      await page.resize(width, height); await delay(350);
      assert.ok(await ev(`(()=>{const t=document.querySelector(".eu-tools").getBoundingClientRect(),w=document.querySelector(".ie-work").getBoundingClientRect();return t.left<=1&&t.right<=w.left+1&&t.height>t.width})()`), "왼쪽 도구 줄");
      for (const tool of tools) {
        assert.ok(await choose(tool), tool.title); await delay(110);
        assert.equal((await state()).toolId, tool.id);
        assert.ok(await ev(`(()=>{const row=document.querySelector(".ie-options");return row.scrollWidth<=row.clientWidth})()`), tool.title + " 속성 줄");
        // 좁은 창에서 열린 서랍은 다른 부분을 덮으므로 서랍 안과 밖을 따로 확인합니다.
        const drawer = await ev(`document.querySelector(".ie-root").classList.contains("ie-drawer")`);
        for (const skip of drawer ? [".ie-root > :not(.ie-side)", ".ie-side, .ie-zoom, .ie-command"] : [""])
          assert.deepEqual(await lab.layout([".ie-more", ".ie-capture > input", skip].filter(Boolean).join(",")), [], tool.title);
      }
    });
  }
  await page.resize(1150, 760); await delay(300);

  await step("사각형을 그려도 도구는 그대로이고 고르지 않는다", async () => { await use("Rectangle"); await drag([200, 120], [400, 260]); }, async () => { const s = await state(); assert.equal(s.toolId, "Rectangle"); assert.equal(s.selection, false); assert.equal(s.canUndo, true); });
  await step("누르면 고르고 항목 단추를 보인다", async () => { await key("V"); await click(200, 190); }, async () => { const s = await state(); assert.equal(s.propertyTool, "Rectangle"); assert.equal(await ev(`document.querySelector(".ie-object").hidden`), false); });
  const first = await box();
  await step("끄는 동안에는 항목 단추를 감추고 놓은 만큼만 옮긴다", async () => { const end = await drag([200, 200], [240, 220], { hold: true }); assert.equal(await ev(`document.querySelector(".ie-object").hidden`), true); await page.mouse("mouseReleased", end); }, async () => { const now = await box(); near(now.x - first.x, 40, 8); near(now.w, first.w, .01); });
  await step("실행 취소로 되돌린다", () => key("Ctrl+Z"), async calls => { assert.deepEqual(calls, ["undo"]); near((await box()).x, first.x, .01); });
  await step("가장자리와 손잡이 근처를 누르기만 하면 크기가 바뀌지 않는다", async () => { for (const [x, y] of [[4, 5], [first.w - 4, first.h - 3], [first.w / 2, 3], [5, first.h / 2]]) { await click(first.x + x, first.y + y); await delay(120); } }, async () => assert.deepEqual(await box(), first));
  await step("손잡이로 크기를 바꾼다", () => drag([first.x + first.w, first.y + first.h], [first.x + first.w + 50, first.y + first.h + 30]), async () => { const now = await box(); near(now.w - first.w, 50, 3); near(now.h - first.h, 30, 3); });
  await step("Alt를 누르고 끌면 복제해 옮긴다", async () => { const now = await box(); await drag([now.x, now.y + now.h / 2 + 14], [now.x + 120, now.y + now.h / 2 + 34], { modifiers: 1 }); }, async () => { const s = await state(); assert.equal(s.selection, true); near((await box()).x - first.x, 120, 8); });
  await step("누르고 있던 방향키 이동은 실행 취소 한 번으로 돌아간다", async () => { const before = await box(); await key("ArrowRight", { repeat: 6 }); await delay(400); assert.ok((await box()).x > before.x + 1); await key("Ctrl+Z"); await delay(200); near((await box()).x, before.x, .01); });
  for (const [chord, action] of [["Ctrl+J", "duplicate"], ["Ctrl+Shift+[", "back"], ["Ctrl+]", "forward"], ["Ctrl+[", "backward"], ["Ctrl+Shift+]", "front"], ["Delete", "delete"], ["Ctrl+Z", "undo"], ["Ctrl+Y", "redo"], ["Ctrl+Shift+Z", "redo"], ["Ctrl+A", "selectAll"], ["Ctrl+D", "pixelCancel"]])
    await step(`${chord} 키는 ${action} 하나만 실행한다`, () => key(chord), calls => assert.deepEqual(calls, [action]));

  await step("한글 상태에서도 도구 키가 듣고 누르고 있어도 한 번만 바뀐다", async () => { await key("M", { korean: true }); await delay(120); assert.equal((await state()).toolId, "MarqueeSelection"); await key("Shift+U", { repeat: 5 }); }, async calls => { assert.deepEqual(calls, ["tool:MarqueeSelection", "tool:Ellipse"]); });
  await step("없는 키 조합은 아무 일도 하지 않는다", async () => { for (const chord of ["Ctrl+M", "D", "X", "H", "Z", "Shift+V", "Alt+V"]) await key(chord); }, calls => assert.deepEqual(calls, []));

  await step("텍스트를 그 자리에 적고 Enter로 확정한다", async () => { await use("Text"); await click(60, 40); await delay(200); await type("환불 4건"); await press("v"); await press("Enter"); }, async calls => { assert.ok(!calls.includes("tool:Select")); assert.equal((await state()).inline, null); assert.equal(await ev(`document.querySelector(".ie-inline").hidden`), true); });
  await step("두 번 눌러 고치면 원래 글을 덮는 상자가 열린다", async () => { await key("V"); await double(80, 52); }, async () => { const b = await box(), field = await ev(`(()=>{const t=document.querySelector(".ie-inline"),r=t.getBoundingClientRect();return{hidden:t.hidden,text:t.value,w:r.width,h:r.height,over:t.scrollWidth-t.clientWidth}})()`), z = (await corner())[2]; assert.equal(field.hidden, false); assert.equal(field.text, "환불 4건v"); assert.ok(field.over <= 0 && (!b || field.w >= b.w * z)); });
  await step("글을 모두 지우고 확정하면 빈 항목이 남지 않는다", async () => { await press("Ctrl+A"); await press("Delete"); await press("Enter"); await delay(250); await click(80, 52); }, async () => assert.notEqual((await state()).propertyTool, "Text"));
  await step("한글을 조합하는 중의 Enter와 Shift+Enter는 확정하지 않는다", async () => {
    await use("Text"); await click(300, 340); await delay(200); await page.send("Input.imeSetComposition", { text: "가", selectionStart: 1, selectionEnd: 1 });
    // 입력기가 가져간 Enter는 글자 없이 전달됩니다.
    for (const kind of ["rawKeyDown", "keyUp"]) await page.send("Input.dispatchKeyEvent", { type: kind, key: "Enter", code: "Enter", windowsVirtualKeyCode: 13 }); assert.equal(await ev(`document.querySelector(".ie-inline").hidden`), false);
    await type("가나다"); await delay(80); await press("Shift+Enter"); assert.equal(await ev(`document.querySelector(".ie-inline").hidden`), false); await type("줄"); await press("Enter");
  }, async calls => { assert.ok(calls.some(call => call.startsWith("image.text") && call.includes('"text":"가나다\\n줄"')), calls.join(" | ")); assert.equal((await state()).selection, false); });
  await step("말풍선은 적은 글이 모두 들어가게 커진다", async () => { await use("SpeechBalloon"); await click(430, 40); await delay(200); await type("오른쪽 끝에 닿을 만큼 길게 적으면 말풍선 안에서 줄이 바뀌고 높이도 함께 늘어나야 합니다"); await press("Enter"); await delay(250); await key("V"); await click(450, 60); }, async () => { const b = await box(); assert.equal((await state()).propertyTool, "SpeechBalloon"); assert.ok(b.h > 60 && b.x + b.w <= 701, JSON.stringify(b)); });

  await step("자르기 영역은 Esc로 지우고 도구는 남긴다", async () => { await use("Crop"); await drag([100, 60], [500, 300]); await delay(200); assert.ok((await state()).region); await key("Esc"); }, async () => { const s = await state(); assert.equal(s.region, null); assert.equal(s.toolId, "Crop"); });
  await step("Enter로 자르고 되돌린다", async () => { await drag([100, 60], [500, 300]); await delay(200); await key("Enter"); await delay(300); const s = await state(); near(s.width, 400, 2); near(s.height, 240, 2); assert.equal(await ev(`document.querySelector('[data-action="fit"]').getAttribute("aria-pressed")`), "true"); await key("Ctrl+Z"); }, async () => assert.deepEqual([(await state()).width, (await state()).height], [700, 400]));
  await step("캔버스 손잡이로 넓혀도 보던 자리가 움직이지 않는다", async () => { await key("Ctrl+Alt+C"); await delay(200); assert.equal(await ev(`document.activeElement.closest("[data-option]")?.dataset.option`), "CanvasSize.width"); const before = await corner(), grip = await page.center(`[data-axis="top-left"]`); await page.drag(grip, { x: grip.x - 30, y: grip.y - 24 }); await delay(400); await held(before); }, async () => { const s = await state(); assert.ok(s.width > 710 && s.origin.x > 10, JSON.stringify(s.origin)); });
  await key("Ctrl+Z"); await key("Ctrl+0"); await key("V"); await delay(250);

  await step("캡처를 이미지 위로 끌면 미리보기가 나오고 화면이 밀리지 않는다", async () => { const before = await corner(); await carry(1, await at(40, 30)); assert.equal(await ev(`!!document.querySelector(".ie-drop-ghost")`), true); await held(before); await page.mouse("mouseReleased", await at(40, 30)); await delay(500); await held(before); }, async calls => { assert.equal(calls.filter(call => call.startsWith("image.insert")).length, 1); const s = await state(); assert.ok(s.width > 700 && s.origin.x > 0); assert.equal(s.propertyTool, "Image"); });
  await step("사진을 캔버스 밖으로 끌어도 놓는 순간 그림이 튀지 않는다", async () => {
    const b = await box(), end = await drag([b.x + b.w * .4, b.y + b.h * .4], [b.x + b.w * .4 - 90, b.y + b.h * .4 - 60], { hold: true, steps: 12 }); await delay(250);
    // 화면이 다시 그려질 때마다 옮기던 사진이 보이는 자리를 적습니다.
    await ev(`(()=>{const seen=window.__seen=[];const look=()=>{const all=[...document.querySelectorAll(".ie-layer")],moving=all[4],s=document.querySelector(".ie-surface").getBoundingClientRect();if(!moving.hidden&&moving.width){const r=moving.getBoundingClientRect();seen.push([Math.round(r.left),Math.round(r.top)])}else seen.push([Math.round(s.left),Math.round(s.top)]);if(seen.length<60)requestAnimationFrame(look)};look()})()`);
    const start = await corner(); await delay(60); await page.mouse("mouseReleased", end); await delay(900); await held(start);
  }, async () => { const seen = await ev("window.__seen"); for (const [x, y] of seen) { near(x, seen[0][0], 1); near(y, seen[0][1], 1); } });
  await key("Ctrl+Z"); await key("Ctrl+Z"); await delay(200); await key("Ctrl+0"); await delay(200);

  await step("휠은 포인터가 가리키는 자리를 지키며 확대한다", async () => { await key("Ctrl+1"); await delay(150); const spot = { x: 300, y: 300 }, look = () => ev(`(()=>{const r=document.querySelector(".ie-surface").getBoundingClientRect(),z=r.width/700;return[(300-r.left)/z,(300-r.top)/z,z]})()`); for (let i = 0; i < 6; i++) await press("Ctrl+="); await delay(200); const before = await look(); await page.send("Input.dispatchMouseEvent", { type: "mouseWheel", ...spot, deltaX: 0, deltaY: -120 }); await delay(200); const after = await look(); assert.ok(after[2] > before[2]); near(after[0], before[0]); near(after[1], before[1]); });
  await step("Space를 누른 채 끌면 그리지 않고 화면만 옮긴다", async () => { await key("U"); await delay(120); await lab.clear(); const scroll = () => ev(`(()=>{const e=document.querySelector(".ie-scroll");return[e.scrollLeft,e.scrollTop]})()`), before = await scroll(); await page.mouse("mouseMoved", { x: 400, y: 400 }); await page.send("Input.dispatchKeyEvent", { type: "keyDown", key: " ", code: "Space", windowsVirtualKeyCode: 32, text: " " }); await page.drag({ x: 400, y: 400 }, { x: 350, y: 370 }); await page.send("Input.dispatchKeyEvent", { type: "keyUp", key: " ", code: "Space", windowsVirtualKeyCode: 32 }); const after = await scroll(); near(after[0] - before[0], 50, 2); near(after[1] - before[1], 30, 2); }, calls => assert.deepEqual(calls, []));
  await step("직접 고른 배율은 창 크기를 바꿔도 그대로이고 화면 맞춤은 다시 맞춘다", async () => { await key("V"); await key("Ctrl+1"); await page.resize(1000, 700); await delay(350); assert.equal(await text(".ie-zoom output"), "100%"); await key("Ctrl+0"); const zoom = await text(".ie-zoom output"); await page.resize(1150, 760); await delay(350); assert.notEqual(await text(".ie-zoom output"), zoom); });
  await step("원본 보기 중에는 편집하지 않고 Esc로 끝낸다", async () => { await page.click(`[data-action="original"]`); await delay(250); assert.equal((await state()).showOriginal, true); await key("U"); await key("Ctrl+Z"); await key("Esc"); }, async calls => { assert.deepEqual(calls, ['image.original{"show":true}', 'image.original{"show":false}']); assert.equal((await state()).showOriginal, false); });

  await step("효과 탭에서 찾고 미리 본 뒤 적용하고 되돌린다", async () => {
    await page.click(`[data-tab="effects"]`); await delay(250); assert.equal(await ev(`document.querySelectorAll(".ie-effect").length`), 230);
    await page.click(".ie-search input"); await type("반전"); await delay(120); await press("v"); assert.equal((await state()).toolId, "Effects"); await press("Backspace"); await press("Enter"); await delay(500);
    const before = await color(650, 380); assert.ok((await lab.calls("image.effect.preview")).length > 0); await page.click(`[data-action="effect.apply"]`); await delay(600);
    assert.notEqual(await color(650, 380), before); assert.equal((await state()).toolId, "Select"); await key("Ctrl+Z"); await delay(250); assert.equal(await color(650, 380), before);
  });
  await step("여백은 미리보기 크기로 보이고 취소하면 돌아온다", async () => { await page.click(`[data-tab="effects"]`); await delay(200); await page.click(`[data-kind="Padding"]`); await delay(600); assert.notEqual(await text(".ie-info"), "700 × 400 px"); await key("Esc"); }, async () => { assert.equal(await text(".ie-info"), "700 × 400 px"); assert.equal((await state()).toolId, "Select"); }, 500);
  await step("효과 단축키는 효과를 골라 적용 단추에 초점을 둔다", () => key("Ctrl+Shift+U"), async () => { assert.equal(await text(".ie-effect-settings strong"), "회색조"); assert.equal(await ev(`document.activeElement.dataset.action`), "effect.apply"); }, 500);
  await key("Esc"); await delay(200);
  await step("숫자를 끌면 실행 취소 묶음 하나로 바뀌고, 누르면 바로 새 값을 적는다", async () => { await key("U"); await delay(150); await lab.clear(); const c = await page.center(`[data-option="thickness"] input`); await page.drag(c, { x: c.x + 36, y: c.y }); await delay(200); assert.equal((await sent()).filter(call => call.startsWith("image.option.interaction")).length, 2); await page.click(`[data-option="thickness"] input`); await type("7"); await press("Enter"); }, async () => assert.equal((await state()).options.thickness, 7));
  await step("Alt+우클릭으로 끌면 그리지 않고 펜 굵기만 바뀌며 원으로 보인다", async () => {
    await use("Pen"); await ev(`void window.addEventListener("contextmenu",event=>{window.__menu=event.defaultPrevented})`); const from = await at(300, 200), zoom = (await corner())[2]; await lab.clear();
    await page.mouse("mouseMoved", from); await delay(60); let now = await brush(); near(now.x, from.x); near(now.size, 7 * zoom, .1); assert.equal(now.text, "");
    await stretch(from, 40, null); now = await brush(); near(now.x, from.x); near(now.y, from.y); near(now.size, 27 * zoom, .1); assert.equal(now.text, "선 굵기 27 px"); assert.equal(await ev(`document.querySelector('[data-option="thickness"] input').value`), "27");
    // 오른쪽 패널 위에서 놓아도 브라우저 메뉴가 뜨지 않아야 합니다.
    await page.mouse("mouseReleased", { x: 1040, y: 600 }, 1, "right"); await delay(80); assert.equal(await ev("window.__menu"), true);
    await page.mouse("mouseMoved", from); await delay(60); now = await brush(); near(now.size, 27 * zoom, .1); assert.equal(now.text, "");
  }, async calls => { assert.ok(calls.every(call => call.startsWith("image.option")), calls.join(" | ")); assert.equal((await state()).options.thickness, 27); });
  await step("왼쪽으로 끌면 가늘어지고 지우개도 같은 방법으로 바꾼다", async () => { await stretch(await at(300, 200), -200); await delay(200); assert.equal((await state()).options.thickness, 1); await use("Eraser"); await stretch(await at(300, 200), 20); }, async () => assert.equal((await state()).options["Eraser.size"], 34));
  await step("굵기가 없는 도구에서는 아무 일도 하지 않는다", async () => { await use("Crop"); await lab.clear(); await stretch(await at(300, 200), 40, null); assert.equal(await brush(), null); await page.mouse("mouseReleased", await at(330, 200), 1, "right"); }, calls => assert.deepEqual(calls, []));
  await step("고른 사각형은 끄는 동안 함께 굵어지고 실행 취소 한 번으로 돌아간다", async () => {
    await use("Rectangle"); await drag([420, 280], [600, 370]); await delay(150); await key("V"); await click(420, 325); await delay(200); const before = (await state()).options.thickness;
    await stretch(await at(200, 350), 30, null); assert.equal((await state()).options.thickness, before + 15); await page.mouse("mouseReleased", await at(230, 350), 1, "right"); await delay(200);
    await key("Ctrl+Z"); await delay(200); assert.equal((await state()).options.thickness, before); assert.equal((await state()).propertyTool, "Rectangle"); await key("Ctrl+Y"); await delay(200); assert.equal((await state()).options.thickness, before + 15);
  });
  await step("굵기를 끌다가 Esc를 누르면 굵기와 편집 기록이 그대로다", async () => {
    await key("Ctrl+Z"); await delay(200); const before = await state(); assert.equal(before.canRedo, true);
    await stretch(await at(200, 350), 60, null); assert.notEqual((await state()).options.thickness, before.options.thickness); await press("Esc"); await delay(150); assert.equal(await brush(), null); await page.mouse("mouseReleased", await at(260, 350), 1, "right"); await delay(200);
    const after = await state(); assert.deepEqual([after.options, after.canRedo, after.selection, after.toolId], [before.options, true, true, "Select"]);
    await key("Delete"); await delay(150);
  });
  await use("Rectangle"); await stretch(await at(300, 200), 12); await delay(200);
  await step("색 견본과 이미지에서 찍은 색을 쓴다", async () => { await page.click(`[data-option="color"] .eu-swatches button:nth-child(4)`); await delay(150); const chosen = (await state()).options.color; await key("I"); await delay(80); await click(20, 380); await delay(200); assert.notEqual((await state()).options.color, chosen); }, async () => { const c = await color(20, 380); assert.equal((await state()).options.color.toUpperCase(), c.toUpperCase()); });
  await key("V"); await delay(150);

  await step("캡처를 누르면 열고 Ctrl+클릭은 열린 캡처와 함께 고른다", async () => { await page.click(row(1)); await delay(500); assert.equal((await state()).id, ids[1]); await page.click(row(3), 2); }, async calls => { assert.deepEqual(calls, [`image.open{"id":"${ids[1]}"}`]); assert.deepEqual(await picked(), [1, 3]); });
  await step("고른 뒤에는 열린 캡처도 Ctrl+클릭으로 뺀다", () => page.click(row(1), 2), async () => { assert.deepEqual(await picked(), [3]); await page.click(row(1), 2); await delay(80); assert.deepEqual(await picked(), [1, 3]); });
  await step("확인란은 그 캡처만, Shift는 기준부터 고른다", async () => { await page.click(`[data-action="list.clear"]`); await delay(80); await page.click(mark(0)); await delay(80); assert.deepEqual(await picked(), [0]); await page.click(mark(2), 8); }, async () => { assert.deepEqual(await picked(), [0, 1, 2]); assert.equal((await state()).id, ids[1]); });
  await step("고른 캡처를 복사하고 폴더에 저장한다", async () => { await key("Ctrl+C", {}, row(0)); await delay(150); assert.equal(await text(".ie-status"), "3개 캡처를 복사했습니다."); await key("Ctrl+S", {}, row(0)); await delay(900); }, async calls => { assert.ok(calls.includes("pick_folder") && !calls.some(call => call.startsWith("save_file"))); assert.equal((await fs.readdir(saved)).length, 3); });
  await step("삭제는 먼저 묻고 기본 단추는 취소다", async () => { await key("Delete", {}, row(0)); await delay(150); assert.equal(await text(".ie-dialog p"), "3개 캡처 기록을 삭제할까요? 되돌릴 수 없습니다."); await press("Enter"); }, async () => { assert.equal(await ev(`document.querySelector(".ie-dialog").open`), false); assert.equal((await host.call("image.history")).length, 4); });
  await step("고른 캡처만 지우고 열린 그림은 이어서 편집한다", async () => { await page.click(`[data-action="list.clear"]`); await delay(80); await page.click(row(0)); await delay(400); await page.click(mark(3)); await key("Delete", {}, mark(3)); await delay(150); await page.click(".ie-dialog .eu-delete"); }, async () => { assert.deepEqual((await host.call("image.history")).map(item => item.id), ids.slice(0, 3)); assert.equal((await state()).id, ids[0]); }, 600);
  await step("창 밖으로 끌면 파일 전송을 요청하고 끌기를 끝낸다", async () => { const p = await page.center(row(1) + " img"); await page.mouse("mouseMoved", p); await page.mouse("mousePressed", p); for (const x of [p.x - 30, p.x + 40, 1170]) { await page.mouse("mouseMoved", { x, y: p.y }); await delay(120); } await page.mouse("mouseReleased", { x: 1170, y: p.y }); }, async calls => { assert.ok(calls.some(call => call.startsWith("image.history.transfer")) && !calls.some(call => call.startsWith("image.insert"))); assert.equal(await ev(`document.querySelectorAll(".ie-drop-ghost,.ie-dropping").length`), 0); });

  await step("좁은 창에서는 서랍으로 열고 캡처를 끄는 동안 비켜난다", async () => { await page.resize(720, 470); await delay(350); assert.equal(await ev(`getComputedStyle(document.querySelector(".ie-side")).display`), "none"); await page.click(`[data-action="drawer"]`); await delay(150); await carry(1, await at(350, 200)); assert.equal(await ev(`getComputedStyle(document.querySelector(".ie-side")).opacity`), "0"); await page.mouse("mouseReleased", await at(350, 200)); await delay(400); assert.equal((await state()).hasChanges, true); await key("Esc"); await delay(200); assert.equal((await state()).selection, false); await key("Esc"); }, async () => assert.equal(await ev(`document.querySelector(".ie-root").classList.contains("ie-drawer")`), false));
  await page.resize(1150, 760); await delay(300);
  const pictures = await ev(`[...document.querySelectorAll(".ie-capture img")].map(image=>image.src)`);
  await step("모두 삭제하면 이미지와 목록, 화면 메모리를 비우고 안내를 보인다", async () => { await page.click(`[data-action="captures"]`); await delay(100); await ev(`[...document.querySelectorAll(".eu-menu button")].at(-1).click()`); await delay(150); await page.click(".ie-dialog .eu-delete"); }, async () => { assert.deepEqual(await host.call("image.history"), []); assert.equal((await state()).width, 0); assert.equal(await ev(`document.querySelector(".ie-placeholder").hidden`), false); assert.equal(await ev(`[...document.querySelectorAll(".ie-bitmap canvas")].every(canvas=>!canvas.width)`), true); assert.deepEqual(await ev(`Promise.all(${JSON.stringify(pictures)}.map(url=>fetch(url).then(reply=>reply.ok,()=>false)))`), pictures.map(() => false)); }, 600);
  await step("단축키 목록을 열고 닫은 뒤 Esc로 창을 닫는다", async () => { await key("F1"); await delay(100); assert.equal(await text("dialog[open] h2"), "단축키"); await press("V"); await press("Esc"); await delay(100); assert.equal(await ev(`!!document.querySelector("dialog[open]")`), false); await key("Esc"); }, calls => assert.deepEqual(calls, ["close_editor"]));
  await step("화면 오류 없음", async () => {}, () => assert.deepEqual(page.logs, []));
  assert.ok(id);
} finally {
  await lab.close();
  await fs.rm(saved, { recursive: true, force: true });
}
