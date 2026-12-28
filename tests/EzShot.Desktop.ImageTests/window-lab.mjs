// 빌드한 편집 화면을 헤드리스 브라우저에 열고 실제 호스트에 연결하는 확인 도구입니다. 앱 창·클립보드·저장 창은 쓰지 않습니다.
// 영상 창은 video-window-rust.mjs, 이미지 창은 image-window-rust.mjs가 사용합니다.
import { spawn } from "node:child_process";
import { rmSync } from "node:fs";
import fs from "node:fs/promises";
import { createServer } from "node:http";
import { createRequire } from "node:module";
import path from "node:path";
import { pathToFileURL } from "node:url";
import { openHost, picture, repo } from "./image-test-host.mjs";

// 환경 변수로 지정하지 않으면 현재 사용자의 Playwright 브라우저를 씁니다.
const chromium = process.env.EZSHOT_HEADLESS_CHROMIUM ??
  path.join(process.env.LOCALAPPDATA ?? "", "ms-playwright/chromium_headless_shell-1217/chrome-headless-shell-win64/chrome-headless-shell.exe");
const release = path.join(repo, "artifacts/dev/EzShot-tauri-rust-preview");
const media = path.join(repo, "artifacts/migration/media-samples");
let builtWeb;

// 같은 프로세스에서는 화면 빌드를 한 번만 수행합니다.
async function buildWeb(work) {
  const directory = await fs.mkdtemp(path.join(work, "web-"));
  const require = createRequire(path.join(repo, "src/EzShot.Desktop/package.json"));
  const { build } = await import(pathToFileURL(require.resolve("vite")));
  await build({ root: path.join(repo, "src/EzShot.Desktop"), logLevel: "error", build: { outDir: directory, emptyOutDir: true } });
  process.once("exit", () => rmSync(directory, { recursive: true, force: true }));
  return directory;
}
const types = { ".html": "text/html; charset=utf-8", ".js": "text/javascript", ".css": "text/css", ".ico": "image/x-icon", ".svg": "image/svg+xml", ".png": "image/png" };
// 사용자의 클립보드·마우스 드래그에 닿는 명령은 호스트에 보내지 않고 화면이 받을 기본 응답만 돌려줍니다.
const blocked = /(^|\.)(copy|drag)$/;

// 키 이름을 브라우저 입력 이벤트의 code·가상 키 값으로 바꿉니다.
const keys = { Enter: ["Enter", 13], Escape: ["Escape", 27], Esc: ["Escape", 27], Delete: ["Delete", 46], Backspace: ["Backspace", 8], Tab: ["Tab", 9], Space: ["Space", 32], " ": ["Space", 32],
  ArrowLeft: ["ArrowLeft", 37], ArrowUp: ["ArrowUp", 38], ArrowRight: ["ArrowRight", 39], ArrowDown: ["ArrowDown", 40], Home: ["Home", 36], End: ["End", 35], PageUp: ["PageUp", 33], PageDown: ["PageDown", 34],
  "[": ["BracketLeft", 219], "]": ["BracketRight", 221], "=": ["Equal", 187], "-": ["Minus", 189], "\\": ["Backslash", 220], ",": ["Comma", 188], ".": ["Period", 190], "/": ["Slash", 191], ";": ["Semicolon", 186], "'": ["Quote", 222], "`": ["Backquote", 192] };
const shifted = { "[": "{", "]": "}", "=": "+", "-": "_", "\\": "|", ",": "<", ".": ">", "/": "?", "1": "!", "0": ")" };
const hangul = { q: "ㅂ", w: "ㅈ", e: "ㄷ", r: "ㄱ", t: "ㅅ", y: "ㅛ", u: "ㅕ", i: "ㅑ", o: "ㅐ", p: "ㅔ", a: "ㅁ", s: "ㄴ", d: "ㅇ", f: "ㄹ", g: "ㅎ", h: "ㅗ", j: "ㅓ", k: "ㅏ", l: "ㅣ", z: "ㅋ", x: "ㅌ", c: "ㅊ", v: "ㅍ", b: "ㅠ", n: "ㅜ", m: "ㅡ" };

// "Ctrl+Shift+K" 같은 표기를 실제 키 입력으로 보냅니다. repeat는 누르고 있는 동안의 반복 횟수, korean은 한글 상태입니다.
async function press(page, chord, { repeat = 0, korean = false } = {}) {
  const parts = chord === "+" ? ["+"] : chord.split("+").map((part, index, all) => part || (index === all.length - 1 ? "+" : part)).filter(Boolean);
  const name = parts.pop(), held = parts.map(part => part.toLowerCase());
  const modifiers = (held.includes("alt") ? 1 : 0) | (held.includes("ctrl") ? 2 : 0) | (held.includes("shift") ? 8 : 0);
  const shift = held.includes("shift"), low = name.toLowerCase();
  let key, code, windowsVirtualKeyCode;
  if (/^[a-z]$/i.test(name)) { key = korean ? hangul[low] : shift ? name.toUpperCase() : low; code = "Key" + name.toUpperCase(); windowsVirtualKeyCode = name.toUpperCase().charCodeAt(0); }
  else if (/^[0-9]$/.test(name)) { key = shift ? shifted[name] ?? name : name; code = "Digit" + name; windowsVirtualKeyCode = name.charCodeAt(0); }
  else if (/^F\d+$/.test(name)) { key = code = name; windowsVirtualKeyCode = 111 + Number(name.slice(1)); }
  else if (keys[name]) { [code, windowsVirtualKeyCode] = keys[name]; key = code === "Space" ? " " : name === "Esc" ? "Escape" : shift ? shifted[name] ?? name : name; }
  else throw new Error("알 수 없는 키: " + chord);
  // 실제 자판의 Enter는 글자 입력(\r)도 함께 보내므로 대화상자 확정과 단추 누르기가 같은 방식으로 일어납니다.
  const text = modifiers & 3 ? undefined : key === "Enter" ? "\r" : key.length > 1 || korean ? undefined : key;
  const event = { key, code, windowsVirtualKeyCode, modifiers };
  for (let index = 0; index <= repeat; index++) await page.send("Input.dispatchKeyEvent", { type: text ? "keyDown" : "rawKeyDown", ...event, text, autoRepeat: index > 0 });
  await page.send("Input.dispatchKeyEvent", { type: "keyUp", ...event });
}

// 화면 밖으로 나가거나 잘리거나 서로 겹친 요소를 찾습니다. 빈 배열이면 이상이 없습니다. ignore에는 겹침이 정상인 영역의 선택자를 줍니다.
function layout(page, ignore = "") {
  return page.evaluate(`((ignore)=>{
    const issues=[],width=innerWidth,height=innerHeight,name=e=>e.tagName.toLowerCase()+(e.className&&typeof e.className==='string'?'.'+e.className.trim().split(/\\s+/).join('.'):'')+(e.dataset?.act?'[act='+e.dataset.act+']':'')+(e.dataset?.tool?'[tool='+e.dataset.tool+']':'')+' "'+(e.getAttribute('aria-label')||e.textContent||'').trim().slice(0,24)+'"';
    const skip=e=>ignore&&e.closest(ignore);
    // 스크롤되는 조상 안에서 가려진 부분은 정상이고 스크롤되지 않는 조상에 잘린 부분만 문제로 봅니다.
    const visible=e=>{let r=e.getBoundingClientRect();if(!r.width||!r.height||!e.checkVisibility({contentVisibilityAuto:true,opacityProperty:true,visibilityProperty:true}))return null;let box={l:r.left,t:r.top,r:r.right,b:r.bottom},cut=false,scroll=false;
      for(let p=e.parentElement;p;p=p.parentElement){const c=getComputedStyle(p),q=p.getBoundingClientRect();const x=c.overflowX!=='visible',y=c.overflowY!=='visible';if(!x&&!y)continue;
        const sx=/auto|scroll/.test(c.overflowX),sy=/auto|scroll/.test(c.overflowY);
        if(x&&(box.l<q.left-1||box.r>q.right+1)){if(sx||scroll)scroll=true;else cut=true}
        if(y&&(box.t<q.top-1||box.b>q.bottom+1)){if(sy||scroll)scroll=true;else cut=true}
        box={l:Math.max(box.l,x?q.left:-1e9),t:Math.max(box.t,y?q.top:-1e9),r:Math.min(box.r,x?q.right:1e9),b:Math.min(box.b,y?q.bottom:1e9)}}
      return box.r-box.l>1&&box.b-box.t>1?{box,cut,scroll,rect:r}:scroll?null:{box,cut:true,scroll,rect:r}};
    const controls=[...document.querySelectorAll('button,input,select,textarea,summary,[role=tab],[role=radio],[role=slider],a')].filter(e=>!skip(e)&&!e.closest('[hidden]'));
    const shown=[];
    for(const e of controls){const v=visible(e);if(!v)continue;
      if(!v.scroll&&(v.rect.left<-1||v.rect.top<-1||v.rect.right>width+1||v.rect.bottom>height+1))issues.push('창 밖: '+name(e)+' '+[v.rect.left,v.rect.top,v.rect.right,v.rect.bottom].map(Math.round));
      else if(v.cut)issues.push('잘림: '+name(e)+' '+[v.rect.left,v.rect.top,v.rect.right,v.rect.bottom].map(Math.round));
      shown.push([e,v])}
    for(const e of document.querySelectorAll('button,label,[role=tab],strong,output,h2,h3,span')){if(skip(e)||e.closest('[hidden]')||!e.textContent.trim())continue;const s=getComputedStyle(e);if(s.textOverflow==='ellipsis'||s.display==='inline'||/auto|scroll/.test(s.overflowX))continue;if(e.clientWidth&&e.scrollWidth>e.clientWidth+1&&visible(e))issues.push('글자 넘침: '+name(e)+' '+e.scrollWidth+'>'+e.clientWidth)}
    for(let i=0;i<shown.length;i++)for(let j=i+1;j<shown.length;j++){const[a,x]=shown[i],[b,y]=shown[j];if(a.contains(b)||b.contains(a))continue;const la=a.closest('dialog,.eu-menu'),lb=b.closest('dialog,.eu-menu');if(la!==lb)continue;
      const w=Math.min(x.box.r,y.box.r)-Math.max(x.box.l,y.box.l),h=Math.min(x.box.b,y.box.b)-Math.max(x.box.t,y.box.t);if(w>1.5&&h>1.5)issues.push('겹침: '+name(a)+' × '+name(b))}
    const page=document.scrollingElement;if(page.scrollWidth>width+1||page.scrollHeight>height+1)issues.push('문서 스크롤: '+page.scrollWidth+'×'+page.scrollHeight);
    return issues})(${JSON.stringify(ignore)})`);
}

// 캡처 이력에 견본 그림 네 장을 넣고 마지막 그림을 여는 초기 정보를 만듭니다.
export async function samplePictures({ host, app }) {
  let active;
  for (const [width, height, color, title] of [[720,400,[220,40,60,255],"photo"], [630,350,[40,180,80,255],"code"], [610,320,[40,80,220,255],"dialog"], [700,400,[230,180,40,255],"dashboard"]]) {
    const target = path.join(app, title + ".png");
    await fs.writeFile(target, picture(width, height, color));
    active = await host.call("image.open", { path: target });
  }
  return { id: active.id };
}

// 영상 표본 세 개를 가져와 트랙 두 줄과 효과 세 개가 있는 편집본을 만듭니다.
export async function sampleVideo({ host }) {
  let state = await host.call("video.import", { paths: ["embedded.mp4", "anamorphic.mp4", "silent.mp4"].map(name => path.join(media, name)) });
  const [first, second, third] = state.assets;
  state = await host.call("video.insert", { assetId: first.id, at: 0 });
  state = await host.call("video.insert", { assetId: second.id, at: state.duration, trackId: state.tracks[0].id });
  state = await host.call("video.insert", { assetId: third.id, at: .4, x: 40, y: 40 });
  const { width, height } = state.canvas, end = state.duration;
  const effect = (kind, box, start, stop, style) => host.call("video.command", { operation: "addEffect", kind, x: width * box[0], y: height * box[1], width: width * box[2], height: height * box[3], at: start, start, end: stop, ...style });
  return { state, end, effect };
}

// 화면과 호스트를 연결해 엽니다. web은 vite 출력 폴더, answer(method, args, next)는 호스트 대신 답할 때 씁니다(undefined면 호스트로 넘어감).
export async function openLab({ kind, web, portable = release, size = [1150, 760], prepare, answer, native = {}, work = path.join(repo, "artifacts", "lab") }) {
  await fs.mkdir(work, { recursive: true });
  web = path.resolve(web ?? process.env.EZSHOT_UI_DIST ?? await (builtWeb ??= buildWeb(work)));
  const app = await fs.mkdtemp(path.join(work, "lab-"));
  for (const name of ["libSkiaSharp.dll", "libHarfBuzzSharp.dll"]) await fs.copyFile(path.join(portable, name), path.join(app, name));
  const host = openHost(app, path.join(portable, "host", "EzShot.DesktopHost.exe"));
  let page, server;
  // 브라우저·서버·호스트를 차례로 닫고 격리 폴더를 지웁니다.
  const close = async () => {
    await page?.close();
    if (server) await new Promise(done => { server.closeAllConnections?.(); server.close(done); });
    await host.close();
    await fs.rm(app, { recursive: true, force: true, maxRetries: 5, retryDelay: 100 }).catch(error => console.log("임시 폴더 정리 실패:", error.message));
  };
  try {
    const payload = await prepare?.({ host, app }) ?? {};
    const initial = kind === "image" ? { id: payload.id } : payload.payload ?? {};
    const bridge = `window.__calls=[];let counter=0;window.__TAURI_EVENT_PLUGIN_INTERNALS__={unregisterListener(){}};
window.__TAURI_INTERNALS__={metadata:{currentWindow:{label:${JSON.stringify(kind)}},currentWebview:{label:${JSON.stringify(kind)}}},transformCallback(){return ++counter;},async invoke(command,args={}){
 window.__calls.push({command,method:args.method,args:args.method?args.args:args});
 if(command==='window_initialization')return{kind:${JSON.stringify(kind)},payload:${JSON.stringify(initial)}};
 if(command==='plugin:event|listen')return ++counter;if(command==='video_preview_frame')return 'fallback';
 if(command!=='backend'&&command!=='backend_binary')return (${JSON.stringify(native)})[command]??null;
 const reply=await fetch('/__ipc',{method:'POST',body:JSON.stringify({...args,binary:command==='backend_binary'})});if(!reply.ok)throw await reply.text();
 return command==='backend_binary'?reply.arrayBuffer():reply.json();}};`;
    server = createServer(async (request, response) => {
      try {
        const url = new URL(request.url, "http://127.0.0.1");
        if (url.pathname === "/__ipc") {
          const chunks = []; for await (const chunk of request) chunks.push(chunk);
          const { method, args, binary } = JSON.parse(Buffer.concat(chunks));
          const next = (name = method, value = args) => host.call(name, value);
          let result = await answer?.(method, args ?? {}, next);
          if (result === undefined) result = blocked.test(method) ? { transferred: false } : await next();
          // 내용이 없는 프레임은 실제 앱처럼 길이가 0인 이진 응답으로 돌려줍니다.
          if (binary && result == null) result = new ArrayBuffer(0);
          if (result instanceof ArrayBuffer) return response.writeHead(200, { "Content-Type": "application/octet-stream" }).end(Buffer.from(result));
          return response.writeHead(200, { "Content-Type": "application/json" }).end(JSON.stringify(result ?? null));
        }
        const file = path.resolve(web, "." + (url.pathname === "/" ? "/index.html" : url.pathname));
        if (!file.startsWith(web)) return response.writeHead(404).end();
        let bytes = await fs.readFile(file);
        if (file.endsWith(".html")) bytes = bytes.toString().replace("</head>", "<script>" + bridge + "</script></head>");
        response.writeHead(200, { "Content-Type": types[path.extname(file)] ?? "application/octet-stream" }).end(bytes);
      } catch (error) { response.writeHead(400, { "Content-Type": "text/plain; charset=utf-8" }).end(String(error.message ?? error)); }
    });
    await new Promise(done => server.listen(0, "127.0.0.1", done));
    page = await open(work);
    await page.resize(...size);
    await page.send("Page.navigate", { url: "http://127.0.0.1:" + server.address().port });
    await page.wait("window.__calls?.some(call=>call.command==='editor_ready')", "편집기 준비");
    return {
      page, host, app, payload, close,
      // 화면이 보낸 명령을 순서대로 돌려줍니다. clear로 비운 뒤 다음 조작만 볼 수 있습니다.
      calls: filter => page.evaluate(`window.__calls.filter(call=>!${JSON.stringify(filter ?? "")}||(call.method??call.command).startsWith(${JSON.stringify(filter ?? "")}))`),
      clear: () => page.evaluate("void(window.__calls.length=0)"),
      press: (chord, options) => press(page, chord, options),
      layout: ignore => layout(page, ignore),
    };
  } catch (error) { await close(); throw error; }
}

// 화면이 다시 그려질 시간을 줍니다.
export const delay = ms => new Promise(r => setTimeout(r, ms));

// 새 프로필의 헤드리스 브라우저에 연결하고 입력·평가·캡처 도우미를 돌려줍니다.
async function open(work) {
  const profile = await fs.mkdtemp(path.join(work, "profile-"));
  const browser = spawn(chromium, ["--headless", "--disable-gpu", "--disable-background-networking", "--no-first-run",
    "--allow-file-access-from-files", "--remote-debugging-port=0", "--user-data-dir=" + profile, "about:blank"], { windowsHide: true, stdio: ["ignore", "ignore", "pipe"] });
  const address = await new Promise((resolve, reject) => {
    const timer = setTimeout(() => reject(new Error("브라우저 연결 시간 초과")), 15000);
    let text = "";
    browser.stderr.on("data", c => { text += c; const m = text.match(/DevTools listening on (ws:\/\/[^\s]+)/); if (m) { clearTimeout(timer); resolve(new URL(m[1])); } });
  });
  const [tab] = await fetch("http://" + address.host + "/json/list").then(r => r.json());
  const socket = new WebSocket(tab.webSocketDebuggerUrl);
  await new Promise((resolve, reject) => { socket.addEventListener("open", resolve, { once: true }); socket.addEventListener("error", reject, { once: true }); });
  let next = 0; const pending = new Map(); const logs = [];
  socket.addEventListener("message", m => {
    const reply = JSON.parse(m.data);
    if (reply.method === "Runtime.exceptionThrown") logs.push(reply.params.exceptionDetails.exception?.description ?? reply.params.exceptionDetails.text);
    if (reply.method === "Runtime.consoleAPICalled" && ["error", "warning"].includes(reply.params.type)) logs.push(reply.params.args.map(a => a.value ?? a.description).join(" "));
    const w = pending.get(reply.id); if (!w) return;
    pending.delete(reply.id); reply.error ? w.reject(new Error(reply.error.message)) : w.resolve(reply.result);
  });
  // 응답 번호로 요청과 결과를 짝짓습니다.
  const send = (method, params = {}) => new Promise((resolve, reject) => { const id = ++next; pending.set(id, { resolve, reject }); socket.send(JSON.stringify({ id, method, params })); });
  await send("Runtime.enable"); await send("Page.enable");
  // 화면에서 식을 계산하고 화면 쪽 예외를 그대로 알립니다.
  const evaluate = async expression => {
    const r = await send("Runtime.evaluate", { expression, awaitPromise: true, returnByValue: true });
    if (r.exceptionDetails) throw new Error(r.exceptionDetails.exception?.description ?? r.exceptionDetails.text);
    return r.result.value;
  };
  const resize = (width, height, scale = 1) => send("Emulation.setDeviceMetricsOverride", { width, height, deviceScaleFactor: scale, mobile: false });
  // 조건이 참이 될 때까지 최대 8초 기다립니다.
  const wait = async (condition, label = condition) => {
    for (let i = 0; i < 200; i++) { try { if (await evaluate(condition)) return; } catch {} await delay(40); }
    throw new Error("대기 실패: " + label + " / " + logs.slice(-3).join(" | "));
  };
  // 요소의 화면 중심을 구합니다.
  const center = s => evaluate(`(()=>{const r=document.querySelector(${JSON.stringify(s)}).getBoundingClientRect();return{x:r.left+r.width/2,y:r.top+r.height/2}})()`);
  // 실제 마우스처럼 누르고 있는 동안의 이동에는 누른 단추를 함께 보내야 포인터 고정이 유지됩니다.
  let held = "none";
  const mouse = (type, p, modifiers = 0, button = "left") => {
    if (type === "mousePressed") held = button;
    const current = type === "mouseMoved" ? held : button, buttons = type === "mouseReleased" || held === "none" ? 0 : { left: 1, right: 2, middle: 4 }[held];
    if (type === "mouseReleased") held = "none";
    return send("Input.dispatchMouseEvent", { type, x: p.x, y: p.y, button: current, modifiers, buttons, clickCount: type === "mouseMoved" ? 0 : 1 });
  };
  const click = async (s, modifiers = 0) => { const p = typeof s === "string" ? await center(s) : s; await mouse("mouseMoved", p); await mouse("mousePressed", p, modifiers); await mouse("mouseReleased", p, modifiers); };
  // 여덟 번 나눠 움직이며 끕니다.
  const drag = async (a, b) => { await mouse("mousePressed", a); for (let i = 1; i <= 8; i++) { await mouse("mouseMoved", { x: a.x + (b.x - a.x) * i / 8, y: a.y + (b.y - a.y) * i / 8 }); await delay(12); } await mouse("mouseReleased", b); };
  // 지금 화면을 PNG로 저장합니다.
  const shot = async (file, clip) => { const r = await send("Page.captureScreenshot", { format: "png", fromSurface: true, ...(clip ? { clip: { scale: 1, ...clip } } : {}) }); await fs.writeFile(file, Buffer.from(r.data, "base64")); };
  // 브라우저가 끝난 뒤 자기 프로필만 지웁니다.
  const close = async () => { socket.close(); const done = new Promise(r => browser.once("exit", r)); browser.kill(); await done; await delay(200); await fs.rm(profile, { recursive: true, force: true }).catch(() => {}); };
  return { send, evaluate, resize, wait, center, mouse, click, drag, shot, close, logs };
}
