import { copyFile, mkdir, mkdtemp, rm, writeFile } from "node:fs/promises";
import { join, resolve } from "node:path";
import { crc32, deflateSync } from "node:zlib";
import { parseImageFrame } from "../../src/EzShot.Desktop/src/image-editor-frame.ts";
import { openHost } from "./image-test-host.mjs";

// 픽셀마다 색을 정하는 함수로 투명도를 포함한 PNG를 만듭니다.
export function painted(width, height, color) {
  const chunk = (type, bytes) => {
    const entry = Buffer.concat([Buffer.from(type), bytes]), size = Buffer.alloc(4), sum = Buffer.alloc(4);
    size.writeUInt32BE(bytes.length); sum.writeUInt32BE(crc32(entry));
    return Buffer.concat([size, entry, sum]);
  };
  const header = Buffer.alloc(13), stride = width * 4 + 1, raw = Buffer.alloc(stride * height);
  header.writeUInt32BE(width); header.writeUInt32BE(height, 4); header[8] = 8; header[9] = 6;
  for (let y = 0; y < height; y++) for (let x = 0; x < width; x++) raw.set(color(x, y), y * stride + 1 + x * 4);
  return Buffer.concat([Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]), chunk("IHDR", header), chunk("IDAT", deflateSync(raw)), chunk("IEND", Buffer.alloc(0))]);
}

// 이웃 픽셀이 모두 다른 선명한 무늬라서 모자이크·흐림이 적용되면 반드시 값이 바뀝니다.
export const pattern = (x, y) => [(x * 37 + y * 11) % 256, (x * 91 + y * 53) % 256, (x * 17 + y * 151) % 256, 255];

// 화면의 캔버스 다섯 장과 같은 규칙으로 조각을 쌓아 끄는 도중 보이는 그림을 계산합니다.
class Screen {
  layers = Array(5).fill(null);
  mode = 0;
  // 화면 코드와 같이 새 동작이면 모두 비우고 같은 동작이면 조각만 교체합니다.
  apply(frame) {
    if (frame.mode === 0) return;
    if (frame.mode !== 3) {
      this.layers = Array(5).fill(null); this.mode = frame.mode; this.scale = frame.scale; this.width = frame.width; this.height = frame.height;
      if (frame.mode === 2 || frame.mode === 6) {
        const sample = frame.parts.find(part => part.layer === 1);
        const width = sample?.width ?? Math.ceil(frame.width * frame.scale), height = sample?.height ?? Math.ceil(frame.height * frame.scale);
        this.layers[2] = { x: 0, y: 0, width, height, pixels: new Uint8ClampedArray(width * height * 4) };
      }
    }
    for (const part of frame.parts) {
      if (part.layer !== 2 || !this.layers[2]) { this.layers[part.layer] = { ...part, x: part.layer === 4 ? part.x : 0, y: part.layer === 4 ? part.y : 0 }; continue; }
      const target = this.layers[2];
      for (let y = 0; y < part.height; y++) {
        const from = y * part.width * 4, width = Math.min(part.width, target.width - part.x) * 4;
        if (y + part.y < target.height) target.pixels.set(part.pixels.subarray(from, from + width), ((y + part.y) * target.width + part.x) * 4);
      }
    }
  }
  // 보이는 겹침 순서대로 합성하고 이동 중인 사진은 캔버스 안쪽만 비교합니다.
  // 합성 결과로 교체하는 이동(6)에서는 사진 조각이 캔버스 밖에만 보입니다.
  picture(offset = { x: 0, y: 0 }) {
    const width = Math.ceil(this.width * this.scale), height = Math.ceil(this.height * this.scale), output = new Float64Array(width * height * 4);
    for (const index of this.mode === 6 ? [2] : this.mode === 5 ? [0, 1, 4, 2, 3] : [0, 1, 2, 3, 4]) {
      const layer = this.layers[index];
      if (!layer) continue;
      const left = index === 4 ? Math.round(layer.x + offset.x * this.scale) : 0, top = index === 4 ? Math.round(layer.y + offset.y * this.scale) : 0;
      for (let y = Math.max(0, top); y < Math.min(height, top + layer.height); y++) for (let x = Math.max(0, left); x < Math.min(width, left + layer.width); x++) {
        const from = ((y - top) * layer.width + x - left) * 4, to = (y * width + x) * 4, alpha = layer.pixels[from + 3] / 255;
        for (let channel = 0; channel < 3; channel++) output[to + channel] = layer.pixels[from + channel] * alpha + output[to + channel] * (1 - alpha);
        output[to + 3] = 255 * alpha + output[to + 3] * (1 - alpha);
      }
    }
    // 쌓는 동안에는 투명도를 곱한 색이므로 문서 픽셀과 같은 형식으로 되돌립니다.
    for (let index = 0; index < output.length; index += 4) if (output[index + 3]) for (let channel = 0; channel < 3; channel++) output[index + channel] /= output[index + 3] / 255;
    return { width, height, pixels: output };
  }
}

// 배포 호스트를 격리 폴더에서 열고 그림·포인터·화면 조각을 다루는 검사 도구를 제공합니다.
export async function openLab(portable) {
  const build = resolve(portable), parent = resolve("artifacts/validation/image-host");
  await mkdir(parent, { recursive: true });
  const root = await mkdtemp(join(parent, "isolated-"));
  for (const name of ["libSkiaSharp.dll", "libHarfBuzzSharp.dll"]) await copyFile(join(build, name), join(root, name));
  const host = openHost(root, join(build, "host/EzShot.DesktopHost.exe"));
  let generation, serial = 0;
  const lab = {
    root, screen: new Screen(),
    // 현재 문서 세대를 붙여 편집 명령을 보냅니다.
    async call(method, args = {}) { return host.call(method, { generation, ...args }); },
    async command(action) { return lab.call("image.command", { action }); },
    // 그림 파일을 새 문서로 열어 앞선 검사의 이력과 분리합니다.
    async open(png) {
      const path = join(root, "sample-" + ++serial + ".png");
      await writeFile(path, png);
      return lab.adopt(await host.call("image.open", { path }));
    },
    async blank() { return lab.adopt(await host.call("image.open", { blank: true })); },
    adopt(state) { generation = state.generation; lab.screen = new Screen(); return state; },
    // 도구의 저장된 기본값을 바꿉니다.
    async option(key, value) { return lab.call("image.option", { key, value }); },
    async tool(tool) { return lab.call("image.tool", { tool }); },
    // 확정된 문서를 원본 해상도의 RGBA 픽셀로 읽습니다.
    async pixels() {
      const frame = parseImageFrame(await lab.call("image.frame", { force: true }));
      return { width: frame.width, height: frame.height, pixels: frame.parts[0].pixels };
    },
    // 포인터 표본을 하나씩 보내고 화면이 받는 조각을 그때마다 반영합니다.
    async drag(points, { alt = false, release = true } = {}) {
      let state;
      for (const [index, [x, y]] of points.entries()) {
        state = await lab.call("image.pointer", { events: [{ kind: index ? "move" : "down", x, y, alt }] });
        lab.screen.apply(parseImageFrame(await lab.call("image.frame")));
      }
      const dragged = lab.screen.mode ? lab.screen.picture(state.move?.offset) : null;
      if (release) state = await lab.call("image.pointer", { events: [{ kind: "up", x: points.at(-1)[0], y: points.at(-1)[1], alt }] });
      return { state, dragged };
    },
    // 도구를 고르고 두 점 사이를 끌어 도형 하나를 확정합니다.
    async draw(tool, from, to) {
      await lab.tool(tool);
      return lab.drag([from, [(from[0] + to[0]) / 2, (from[1] + to[1]) / 2], to]);
    },
    async close() { await host.close(); await rm(root, { recursive: true, force: true }); }
  };
  return lab;
}

// 한 항목이 실패해도 나머지 독립 검사를 계속하고 종료 코드로 알립니다.
export async function check(name, test) {
  try { await test(); console.log("통과: " + name); }
  catch (error) { console.log("실패: " + name + " (" + error.message.split("\n")[0] + ")"); process.exitCode = 1; }
}

// 한 점의 RGBA 값을 읽습니다.
export function at(image, x, y) { return [...image.pixels.subarray((y * image.width + x) * 4, (y * image.width + x) * 4 + 4)].map(Math.round); }

// 두 그림에서 다른 픽셀의 수와 범위, 가장 큰 차이를 구합니다. 투명한 픽셀의 색은 비교하지 않습니다.
export function compare(first, second, tolerance = 0) {
  if (first.width !== second.width || first.height !== second.height) return { count: Infinity, reason: "크기 다름" };
  const result = { count: 0, most: 0, left: Infinity, top: Infinity, right: -1, bottom: -1 };
  for (let y = 0; y < first.height; y++) for (let x = 0; x < first.width; x++) {
    const index = (y * first.width + x) * 4;
    let gap = Math.abs(first.pixels[index + 3] - second.pixels[index + 3]);
    for (let channel = 0; channel < 3; channel++) gap = Math.max(gap, Math.abs(first.pixels[index + channel] * first.pixels[index + 3] - second.pixels[index + channel] * second.pixels[index + 3]) / 255);
    if (gap <= tolerance) continue;
    result.count++; result.most = Math.max(result.most, gap);
    result.left = Math.min(result.left, x); result.top = Math.min(result.top, y); result.right = Math.max(result.right, x + 1); result.bottom = Math.max(result.bottom, y + 1);
  }
  return result;
}
