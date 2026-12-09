import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { createServer } from "node:http";
import fs from "node:fs/promises";
import path from "node:path";
import { openHost, picture, repo } from "./image-test-host.mjs";

const out = path.join(repo, "artifacts", "tauri-rust", "image-ui-smoke");
const deletionBuild = process.argv[2] === "--history-delete" ? await fs.realpath(process.argv[3]) : null;
const web = process.env.EZSHOT_UI_DIST ?? (deletionBuild ? path.join(repo, "src", "EzShot.Desktop", "dist") : path.join(out, "web"));
const chromium = process.env.EZSHOT_HEADLESS_CHROMIUM ??
  "C:/Users/gksru/AppData/Local/ms-playwright/chromium_headless_shell-1217/chrome-headless-shell-win64/chrome-headless-shell.exe";
const artifacts = await fs.realpath(path.join(repo, "artifacts"));
const scratch = await fs.mkdtemp(path.join(artifacts, "B-"));
const host = openHost(scratch, deletionBuild && path.join(deletionBuild, "host", "EzShot.DesktopHost.exe"));
const passed = [];
let browser, socket, server;

// 검사에 필요한 서로 다른 크기의 합성 이미지를 같은 호스트 기록에 추가합니다.
async function fixtures() {
  const sides = [
    ["모니터 화면.png", 720, 400, [35, 85, 113, 240]],
    ["영역 캡처.png", 630, 350, [81, 51, 117, 255]],
    ["전체 화면 캡처.png", 700, 400, [40, 88, 72, 255]]
  ];
  if (deletionBuild) sides.push(["선택 삭제.png", 610, 320, [12, 32, 54, 255]]);
  let active;
  for (const [name, width, height, color] of sides) {
    const file = path.join(scratch, name);
    await fs.writeFile(file, picture(width, height, color));
    active = await host.call("image.open", { path: file });
  }
  return active.id;
}

// 실제 이미지 백엔드는 HTTP의 작은 메타데이터와 바이너리 응답으로만 연결합니다.
function serve(initial) {
  const bridge = [
    "window.__imageCalls=[]; let counter=0;",
    "window.__TAURI_EVENT_PLUGIN_INTERNALS__={unregisterListener(){}};",
    "window.__TAURI_INTERNALS__={metadata:{currentWindow:{label:'image'},currentWebview:{label:'image'}},",
    " transformCallback(){return ++counter;}, async invoke(command,args={}){",
    " window.__imageCalls.push([command,args]);",
    " if(command==='window_initialization') return {kind:'image',payload:{id:" + JSON.stringify(initial) + "}};",
    " if(command==='plugin:event|listen') return ++counter;",
    " if(command==='window_ready'||command==='window_action'||command==='close_editor') return null;",
    " if(command!=='backend'&&command!=='backend_binary') return null;",
    " if(['image.history.drag','image.copy','image.history.copy'].includes(args.method))return {transferred:false};",
    " const result=await fetch('/__image_ipc',{method:'POST',body:JSON.stringify(args)});",
    " if(!result.ok) throw new Error(await result.text());",
    " return command==='backend_binary'?result.arrayBuffer():result.json();",
    " }};"
  ].join("\n");
  return createServer(async (request, response) => {
    const url = new URL(request.url, "http://127.0.0.1");
    try {
      if (url.pathname === "/__image_ipc" && request.method === "POST") {
        const chunks = [];
        for await (const chunk of request) chunks.push(chunk);
        const input = JSON.parse(Buffer.concat(chunks).toString("utf8"));
        if (!input.method.startsWith("image.")) return response.writeHead(404).end();
        const result = await host.call(input.method, input.args);
        if (result instanceof ArrayBuffer)
          return response.writeHead(200, { "Content-Type": "application/octet-stream" }).end(Buffer.from(result));
        return response.writeHead(200, { "Content-Type": "application/json" }).end(JSON.stringify(result ?? null));
      }
      const file = path.resolve(web, "." + (url.pathname === "/" ? "/index.html" : url.pathname));
      if (!file.startsWith(web + path.sep)) return response.writeHead(404).end();
      let bytes = await fs.readFile(file);
      const extension = path.extname(file);
      if (extension === ".html") bytes = bytes.toString().replace("</head>", "<script>" + bridge + "</script></head>");
      const mime = { ".html": "text/html; charset=utf-8", ".js": "text/javascript", ".css": "text/css", ".ico": "image/x-icon" };
      response.writeHead(200, { "Content-Type": mime[extension] ?? "application/octet-stream" }).end(bytes);
    } catch (error) {
      response.writeHead(400, { "Content-Type": "text/plain; charset=utf-8" }).end(error.message);
    }
  });
}

// 새 Chromium 헤드리스 프로필에만 CDP를 열고 기존 브라우저 프로필은 참조하지 않습니다.
async function connect() {
  browser = spawn(chromium, ["--headless", "--disable-gpu", "--disable-background-networking",
    "--no-first-run", "--remote-debugging-port=0", "--user-data-dir=" + path.join(scratch, "profile"), "about:blank"],
  { windowsHide: true, stdio: ["ignore", "ignore", "pipe"] });
  const devtools = await new Promise((resolve, reject) => {
    const timer = setTimeout(() => reject(new Error("헤드리스 Chromium 연결 시간이 초과됐습니다.")), 15000);
    let stderr = "";
    browser.stderr.on("data", chunk => {
      stderr += chunk.toString();
      const address = stderr.match(/DevTools listening on (ws:\/\/[^\s]+)/);
      if (address) { clearTimeout(timer); resolve(new URL(address[1])); }
    });
    browser.once("error", error => { clearTimeout(timer); reject(error); });
    browser.once("exit", code => { clearTimeout(timer); reject(new Error("헤드리스 Chromium 종료 " + code + ": " + stderr)); });
  });
  const [tab] = await fetch("http://" + devtools.host + "/json/list").then(response => response.json());
  socket = new WebSocket(tab.webSocketDebuggerUrl);
  await new Promise((resolve, reject) => {
    socket.addEventListener("open", resolve, { once: true });
    socket.addEventListener("error", reject, { once: true });
  });
  let next = 0;
  const pending = new Map();
  socket.addEventListener("message", message => {
    const reply = JSON.parse(message.data), waiter = pending.get(reply.id);
    if (!waiter) return;
    clearTimeout(waiter.timer);
    pending.delete(reply.id);
    if (reply.error) waiter.reject(new Error(reply.error.message));
    else waiter.resolve(reply.result);
  });
  return (method, params = {}) => new Promise((resolve, reject) => {
    const id = ++next;
    const timer = setTimeout(() => { pending.delete(id); reject(new Error(method + " 응답 시간 초과")); }, 15000);
    pending.set(id, { resolve, reject, timer });
    socket.send(JSON.stringify({ id, method, params }));
  });
}

// 응답 처리와 DOM 반영을 제한 시간 안에서만 기다립니다.
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));

// 실제 브라우저에서 선택 삭제 버튼·단축키와 기록 및 픽셀 자원의 수명을 확인합니다.
async function checkDeletion({ click, key, evaluate, wait }) {
  const button = "[data-action=history-delete]", confirm = ".ie-dialog [value=confirm]";
  await wait("document.querySelectorAll('.ie-capture img[src]').length===4");
  const ids = (await host.call("image.history")).map(item => item.id);
  await click(".ie-capture:nth-child(2)");
  await wait("document.querySelector('.ie-layer-0').width===700 && document.activeElement.matches('.ie-capture:nth-child(2)')");
  await key("Delete", "Delete", 46);
  await wait("document.querySelector('.ie-dialog').open");
  await click(".ie-dialog [value=cancel]");
  await wait("!document.querySelector('.ie-dialog').open");
  assert.equal((await host.call("image.history")).length, 4);

  await key("Delete", "Delete", 46);
  await wait("document.querySelector('.ie-dialog').open");
  await click(confirm);
  await wait("document.querySelectorAll('.ie-capture').length===3 && document.activeElement.matches('.ie-capture:first-child')");
  assert.deepEqual((await host.call("image.history")).map(item => item.id), [ids[0], ids[2], ids[3]]);
  const { generation } = await host.call("image.status");
  await host.call("image.expand", { generation, left: 10, top: 0, right: 0, bottom: 0 });
  const edited = await host.call("image.status");
  assert.ok(edited.canUndo);

  await click(".ie-capture:first-child", 2);
  await wait("document.querySelector('[data-action=history-delete]').disabled");
  await click(".ie-capture:nth-child(2)", 2);
  await click(".ie-capture:nth-child(3)", 8);
  await wait("document.querySelectorAll('.ie-capture[aria-selected=true] img[src]').length===2");
  const urls = await evaluate("[...document.querySelectorAll('.ie-capture img')].map(img=>img.src)");
  await click(button);
  await wait("document.querySelector('.ie-dialog').open");
  assert.match(await evaluate("document.querySelector('.ie-dialog p').textContent"), /2개/);
  await click(confirm);
  await wait("document.querySelectorAll('.ie-capture').length===1");
  assert.deepEqual((await host.call("image.history")).map(item => item.id), [ids[0]]);
  assert.deepEqual(await host.call("image.status"), edited);
  // 썸네일 주소가 계속 읽히는지 브라우저의 실제 저장소에서 검사합니다.
  const readable = urls => evaluate("Promise.all(" + JSON.stringify(urls) + ".map(u=>fetch(u).then(r=>r.ok,()=>false)))");
  assert.deepEqual(await readable(urls), [true, false, false]);
  await click(button);
  await wait("document.querySelector('.ie-dialog').open");
  await click(confirm);
  await wait("document.querySelectorAll('.ie-capture').length===0 && document.querySelector('[data-action=history-delete]').disabled && [...document.querySelectorAll('.ie-bitmap canvas')].every(c=>!c.width && !c.height)");
  assert.deepEqual(await readable([urls[0]]), [false]);
  assert.deepEqual(await host.call("image.history"), []);
  assert.equal((await host.call("image.status")).width, 0);
  const original = await fs.readFile(path.join(scratch, "선택 삭제.png"));
  assert.deepEqual(original, picture(610, 320, [12, 32, 54, 255]));
  console.log("선택 삭제 단축키·취소·복수 선택·편집 이력 보존·썸네일과 캔버스 해제·원본 보존 통과");
}

// 격리한 화면과 호스트에 일반 편집 검사 또는 선택 삭제 회귀 검사를 실행합니다.
async function run() {
  if (deletionBuild) {
    for (const name of ["libSkiaSharp.dll", "libHarfBuzzSharp.dll"])
      await fs.copyFile(path.join(deletionBuild, name), path.join(scratch, name));
  }
  await fs.mkdir(out, { recursive: true });
  const active = await fixtures();
  server = serve(active);
  await new Promise(resolve => server.listen(0, "127.0.0.1", resolve));
  const send = await connect();
  const pageUrl = "http://127.0.0.1:" + server.address().port;

  // 현재 화면의 스크립트는 값을 넘기며 실제 엔진 호출과 포인터 입력은 CDP를 통해 처리합니다.
  const evaluate = async expression => {
    const result = await send("Runtime.evaluate", { expression, awaitPromise: true, returnByValue: true });
    if (result.exceptionDetails) throw new Error(JSON.stringify(result.exceptionDetails));
    return result.result.value;
  };

  // 기준 크기와 최소치의 실제 브라우저 배치를 바꿉니다.
  const resize = (width, height) => send("Emulation.setDeviceMetricsOverride", { width, height, deviceScaleFactor: 1, mobile: false });

  // 상태가 맞지 않으면 기다린 조건을 바로 보고합니다.
  const wait = async condition => {
    for (let count = 0; count < 150; count++) {
      if (await evaluate(condition)) return;
      await delay(30);
    }
    throw new Error("이미지 화면 상태 대기 실패: " + condition + " · " + await evaluate("document.querySelector('.ie-status')?.textContent"));
  };

  // 요소의 실제 화면 중심을 구해 스크롤·CSS·레이아웃의 영향을 그대로 받습니다.
  const center = selector => evaluate("(()=>{const r=document.querySelector(" + JSON.stringify(selector) + ").getBoundingClientRect();return {x:r.left+r.width/2,y:r.top+r.height/2};})()");

  // 브라우저 밖의 Windows 포인터는 조작하지 않고 탭 내부에만 입력을 보냅니다.
  const mouse = (type, p, modifiers = 0) => send("Input.dispatchMouseEvent",
    { type, ...p, button: type === "mouseMoved" ? "none" : "left", modifiers, buttons: type === "mouseReleased" ? 0 : 1, clickCount: 1 });

  // 하나의 버튼을 실제 포인터 시퀀스로 클릭합니다.
  const click = async (selector, modifiers = 0) => {
    const point = await center(selector);
    await mouse("mousePressed", point, modifiers);
    await mouse("mouseReleased", point, modifiers);
  };

  // CDP로 키 입력을 보내고 브라우저의 기본 Escape 처리도 유지합니다.
  const key = async (name, code, windowsVirtualKeyCode, modifiers = 0, text) => {
    await send("Input.dispatchKeyEvent", { type: "keyDown", key: name, code, windowsVirtualKeyCode, modifiers, text });
    await send("Input.dispatchKeyEvent", { type: "keyUp", key: name, code, windowsVirtualKeyCode, modifiers });
  };

  // 증거는 CDP 결과를 로컬 PNG로 저장하며 이미지 편집 프레임은 HTTP 바이너리를 그대로 사용합니다.
  const shot = async name => {
    const result = await send("Page.captureScreenshot", { format: "png", fromSurface: true });
    await fs.writeFile(path.join(out, name), Buffer.from(result.data, "base64"));
  };

  await resize(1150, 760);
  await send("Page.navigate", { url: pageUrl });
  if (deletionBuild) return checkDeletion({ click, key, evaluate, wait });
  await wait("document.querySelectorAll('.ie-capture').length===3 && document.querySelector('.ie-layer-0').width===700");
  assert.equal(await evaluate("document.querySelector('.ez-titlebar').innerText.includes('EzShot · 이미지 편집')"), true);
  assert.equal(await evaluate("document.querySelector('.ie-history').getBoundingClientRect().width"), 260);
  await shot("image-editor-1150x760.png");
  const zoom = await evaluate("document.querySelector('.ie-zoom output').textContent");
  await click("[data-group=Annotation] > button");
  await wait("!document.querySelector('[data-tool=Text]').closest('.ie-menu').hidden");
  await click("[data-tool=Text]");
  await wait("document.querySelector('.ie-options strong')?.textContent==='텍스트'");
  assert.equal(await evaluate("document.querySelector('.ie-zoom output').textContent"), zoom);
  await click(".ie-surface");
  await wait("!document.querySelector('.ie-inline').hidden");
  assert.equal(await evaluate("document.querySelector('.ie-inline').value"), "");
  await send("Input.imeSetComposition", { text: "가", selectionStart: 1, selectionEnd: 1 });
  await key("Enter", "Enter", 13);
  assert.equal(await evaluate("document.querySelector('.ie-inline').hidden"), false);
  await send("Input.insertText", { text: "가나다" });
  await delay(80);
  await key("Enter", "Enter", 13, 8, "\r");
  assert.equal(await evaluate("document.querySelector('.ie-inline').hidden"), false);
  await send("Input.insertText", { text: "줄" });
  await key("Enter", "Enter", 13);
  await wait("document.querySelector('.ie-inline').hidden && window.__imageCalls.some(([,a])=>a.method==='image.text' && a.args.text.includes('가나다'))");
  const textStatus = await host.call("image.status");
  assert.equal(textStatus.selection, false);
  assert.equal(textStatus.inline, null);
  passed.push("실제 텍스트 도구·IME 조합 Enter·Shift+Enter·확정 선택 해제·도구 전환 줌 유지");

  await click(".ie-capture:nth-child(2)", 2);
  await wait("document.querySelectorAll('.ie-capture[aria-selected=true]').length===2");
  await click(".ie-capture:nth-child(3)", 8);
  await wait("document.querySelector('.ie-capture:nth-child(3)').getAttribute('aria-selected')==='true' && document.querySelector('.ie-capture:nth-child(1)').getAttribute('aria-selected')==='false'");
  const drag = await center(".ie-capture:nth-child(2)");
  await mouse("mousePressed", drag);
  await mouse("mouseMoved", { x: drag.x - 19, y: drag.y });
  await wait("window.__imageCalls.some(([,a])=>a.method==='image.history.drag'&&a.args.ids.length===2)");
  await mouse("mouseReleased", { x: drag.x - 19, y: drag.y });
  await click("[data-action=history-clear]");
  await wait("document.querySelector('.ie-dialog').open");
  await key("Escape", "Escape", 27);
  await wait("!document.querySelector('.ie-dialog').open");
  assert.equal(await evaluate("window.__imageCalls.some(([cmd])=>cmd==='close_editor')"), false);
  passed.push("Ctrl·Shift 복수 선택·2개 파일 드래그 요청·삭제 대화상자 Escape");

  await click("[data-group=Effects] > button");
  await wait("!document.querySelector('[data-tool=Effects]').closest('.ie-menu').hidden");
  await click("[data-tool=Effects]");
  await wait("!document.querySelector('.ie-effects').hidden && document.querySelectorAll('.ie-effect-list button').length>20");
  await click(".ie-effect-list button");
  await wait("window.__imageCalls.some(([cmd,a])=>cmd==='backend_binary'&&a.method==='image.effect.preview'&&a.args.id)");
  await resize(720, 470);
  await delay(240);
  assert.notEqual(await evaluate("document.querySelector('.ie-zoom output').textContent"), zoom);
  assert.ok(await evaluate("document.querySelector('.ie-output').getBoundingClientRect().bottom<=470"));
  assert.ok(await evaluate("document.querySelector('.ie-effects').getBoundingClientRect().right<=720"));
  assert.ok(await evaluate("document.querySelector('.ie-effects').scrollHeight>document.querySelector('.ie-effects').clientHeight"));
  await click("[data-group=Effects] > button");
  await wait("!document.querySelector('[data-tool=Background]').closest('.ie-menu').hidden");
  await click("[data-tool=Background]");
  await wait("document.querySelector('.ie-panel-title strong').textContent==='배경'");
  assert.ok(await evaluate("document.querySelector('.ie-effect-properties .ie-field').getBoundingClientRect().height>0"));
  await shot("image-editor-720x470.png");
  passed.push("ShareX 실제 효과 목록·효과 프레임·720×470 최소 크기·출력 버튼 가시성");

  const report = { scope: "Chromium 헤드리스, 실제 이미지 호스트, Windows 클립보드·OLE 동작은 요청만 검증", passed,
    screenshots: ["image-editor-1150x760.png", "image-editor-720x470.png"] };
  await fs.writeFile(path.join(out, "results.json"), JSON.stringify(report, null, 2) + "\n");
  console.log(JSON.stringify(report));
}

try { await run(); } finally {
  socket?.close();
  if (browser && browser.exitCode === null) {
    const exit = new Promise(resolve => browser.once("exit", resolve));
    browser.kill();
    await exit;
  }
  if (server) await new Promise(resolve => server.close(resolve));
  await host.close();
  if (path.dirname(scratch) === artifacts && path.basename(scratch).startsWith("B-"))
    await fs.rm(scratch, { recursive: true, force: true });
}
