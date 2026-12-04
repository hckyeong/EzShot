import assert from "node:assert/strict";
import { spawnSync, execFileSync } from "node:child_process";
import { mkdtemp, writeFile } from "node:fs/promises";
import { createRequire } from "node:module";
import path from "node:path";
import { pathToFileURL } from "node:url";
const repo = path.resolve(import.meta.dirname, "../..");
const require = createRequire(path.join(repo, "src/EzShot.Desktop/package.json"));
const baseline = process.argv.includes("--baseline");
const work = await mkdtemp(path.join(repo, "artifacts", "recording-escape-"));
const build = await require("esbuild").build({ entryPoints: [path.join(import.meta.dirname, "recording-escape-fixture.mjs")], bundle: true, format: "esm", write: false, plugins:[{name:"격리된-녹화-입력",setup(build){
 if(baseline) build.onLoad({filter:/[\\/]src[\\/]shell\.ts$/},()=>({contents:execFileSync("git",["show","HEAD:src/EzShot.Desktop/src/shell.ts"],{cwd:repo,encoding:"utf8"}),loader:"ts",resolveDir:path.join(repo,"src/EzShot.Desktop/src")}));
 build.onResolve({filter:/^(@tauri-apps\/api\/(core|event)|\.\/(api|updates|settings))$/},args=>({path:args.path,namespace:"isolated"}));
 build.onLoad({filter:/.*/,namespace:"isolated"},()=>({contents:`
 const listeners=window.__escapeListeners??=new Map();
 window.escapeHarness={enabled:false,emit:(name,payload)=>listeners.get(name)?.({payload}),escape(){if(this.enabled)this.emit("ezshot:recording-stopped",{session:1,result:{state:"idle",message:"취소"}});}};
 // 제품 코드가 실제로 Esc 감지를 켠 이후에만 취소 이벤트를 전달합니다.
 export async function invoke(name,args){if(name==="recording_escape"){window.escapeHarness.enabled=args.enabled;return args.enabled?(window.escapeHarness.arm?.()??1):0;}return window.escapeHarness.invoke?.(name,args)??null;}
 export async function listen(name,callback){listeners.set(name,callback);return()=>listeners.delete(name);}
 export const api={};export async function startUpdates(){return()=>{};}
 export async function applyShortcuts(){}export function errorText(error){return String(error);}export function renderSettings(){}
 `,loader:"js"}));
 }}] });
const file = path.join(work, "test.html");
await writeFile(file, `<!doctype html><meta charset="utf-8"><style>body{margin:0}.v-track{position:relative;height:40px}.v-ruler{height:20px}.v-span{position:absolute;top:2px;height:34px}.v-trim{position:absolute;width:3px;height:100%}.v-trim-end{right:0}</style><script type="module">${build.outputFiles[0].text}</script>`);
const chrome = process.env.EZSHOT_HEADLESS_CHROMIUM ?? "C:/Users/gksru/AppData/Local/ms-playwright/chromium_headless_shell-1217/chrome-headless-shell-win64/chrome-headless-shell.exe";
const run = spawnSync(chrome, ["--headless", "--disable-gpu", "--disable-background-networking", "--no-first-run", `--user-data-dir=${path.join(work, "profile")}`, "--dump-dom", "--virtual-time-budget=3000", pathToFileURL(file).href], { encoding: "utf8", windowsHide: true, timeout: 20000, maxBuffer: 8*1024*1024 });
assert.equal(run.status, 0, String(run.error ?? run.stderr));
const match = run.stdout.match(/<pre id="results">([^<]+)<\/pre>/);
assert.ok(match, "녹화 Esc 검사 결과가 생성되지 않았습니다.");
const results = JSON.parse(match[1].replaceAll("&quot;", '"').replaceAll("&amp;", "&"));
for (const result of results) console.log(`${result.passed ? "통과" : "실패"}: ${result.name}${result.error ? " · " + result.error : ""}`);
assert.ok(results.every(result => result.passed), "녹화 Esc 회귀 검사 실패");
