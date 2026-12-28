import type { ImageBox, ImagePoint } from "./image-editor-controls";

type FramePart = { layer: number; x: number; y: number; width: number; height: number; pixels: Uint8ClampedArray<ArrayBuffer> };
export type ImagePacket = { width: number; height: number; mode: number; scale: number; parts: FramePart[] };
export type FloatingImage = { bounds: ImageBox; rotation: number };

const magic = 0x4d495a45;
const maxPixels = 64_000_000;

// 호스트의 픽셀 패킷은 JSON을 통하지 않고 경계가 검증된 RGBA 뷰로 읽습니다.
export function parseImageFrame(buffer: ArrayBuffer): ImagePacket {
  if (buffer.byteLength < 24) throw new Error("이미지 프레임 헤더가 잘렸습니다.");
  const bytes = new DataView(buffer);
  if (bytes.getUint32(0, true) !== magic) throw new Error("이미지 프레임 형식이 올바르지 않습니다.");
  const width = bytes.getInt32(4, true);
  const height = bytes.getInt32(8, true);
  const mode = bytes.getInt32(12, true);
  const count = bytes.getInt32(16, true);
  const scale = bytes.getFloat32(20, true);
  if (width < 0 || width > 32768 || height < 0 || height > 32768 || width * height > maxPixels ||
      mode < 0 || mode > 6 || count < 0 || count > 65536 || !Number.isFinite(scale) || scale <= 0 || scale > 1)
    throw new Error("이미지 표시 크기가 올바르지 않습니다.");
  let offset = 24;
  const parts: FramePart[] = [];
  for (let index = 0; index < count; ++index) {
    if (offset + 20 > bytes.byteLength) throw new Error("이미지 픽셀 레이어가 잘렸습니다.");
    const layer = bytes.getInt32(offset, true);
    const x = bytes.getInt32(offset + 4, true);
    const y = bytes.getInt32(offset + 8, true);
    const w = bytes.getInt32(offset + 12, true);
    const h = bytes.getInt32(offset + 16, true);
    offset += 20;
    const length = w * h * 4;
    if (layer < 0 || layer > 4 || w < 1 || w > 32768 || h < 1 || h > 32768 ||
        w * h > maxPixels || offset + length > bytes.byteLength || Math.abs(x) > 65536 || Math.abs(y) > 65536)
      throw new Error("이미지 픽셀 레이어의 범위가 올바르지 않습니다.");
    parts.push({ layer, x, y, width: w, height: h, pixels: new Uint8ClampedArray(buffer, offset, length) });
    offset += length;
  }
  if (offset !== bytes.byteLength) throw new Error("이미지 프레임 끝에 알 수 없는 데이터가 있습니다.");
  return { width, height, mode, scale, parts };
}

export class ImageCanvasLayers {
  private readonly canvases: HTMLCanvasElement[];
  private readonly root: HTMLElement;
  private mode = 0;
  private scale = 1;
  private position: ImagePoint = { x: 0, y: 0 };
  private size: ImagePoint = { x: 0, y: 0 };
  private width = 0;
  private height = 0;
  private shift: ImagePoint = { x: 0, y: 0 };
  private held: { floating?: FloatingImage | null; move?: ImagePoint } = {};

  // 정지 결과와 변경 타일 및 분리 픽셀을 실제 합성 순서로 겹칩니다.
  constructor(root: HTMLElement) {
    this.root = root;
    this.canvases = Array.from({ length: 5 }, (_, index) => {
      const canvas = document.createElement("canvas");
      canvas.className = "ie-layer ie-layer-" + index;
      canvas.width = canvas.height = 0;
      canvas.hidden = true;
      root.append(canvas);
      return canvas;
    });
  }

  // 동작이 바뀔 때만 레이어를 재구성하며 같은 동작의 타일은 기존 픽셀 위에 교체합니다.
  apply(frame: ImagePacket): void {
    if (frame.mode === 0) return;
    if (frame.mode !== 3) {
      this.scale = frame.scale;
      this.width = frame.width;
      this.height = frame.height;
      this.mode = frame.mode;
      this.release();
      for (const canvas of this.canvases) {
        canvas.width = canvas.height = 0;
        canvas.hidden = true;
      }
      if (frame.mode === 2 || frame.mode === 6) {
        const sample = frame.parts.find(part => part.layer === 1);
        const active = this.canvases[2];
        active.width = sample?.width ?? Math.ceil(frame.width * frame.scale);
        active.height = sample?.height ?? Math.ceil(frame.height * frame.scale);
        active.hidden = false;
      }
    }
    for (const part of frame.parts) {
      const canvas = this.canvases[part.layer];
      if (part.layer !== 2 || canvas.width === 0) {
        canvas.width = part.width;
        canvas.height = part.height;
      }
      if (part.layer === 4) {
        this.position = { x: part.x / this.scale, y: part.y / this.scale };
        this.size = { x: part.width / this.scale, y: part.height / this.scale };
      }
      const context = canvas.getContext("2d");
      if (!context) throw new Error("이미지 표시 캔버스를 만들 수 없습니다.");
      context.putImageData(new ImageData(part.pixels, part.width, part.height), part.layer === 2 ? part.x : 0, part.layer === 2 ? part.y : 0);
      canvas.hidden = false;
    }
    this.root.classList.toggle("ie-pixel-clip", this.mode === 4);
    this.root.classList.toggle("ie-image-moving", this.mode === 5 || this.mode === 6);
  }

  // 캔버스의 원점이 옮겨지면 새 그림을 받을 때까지 지금 그림을 보이던 자리에 둡니다.
  slide(by: ImagePoint): void { this.shift = { x: this.shift.x + by.x, y: this.shift.y + by.y }; }

  // 새 그림에는 옮겨진 원점과 놓은 자리가 이미 들어 있으므로 임시로 맞춘 자리를 지웁니다.
  private release(): void { this.shift = { x: 0, y: 0 }; this.held = {}; }

  // 줌·자유 변형·이미지 이동은 받은 픽셀을 다시 변환하지 않고 배치 기하만 바꿉니다.
  resize(zoom: number, floating?: FloatingImage | null, move?: ImagePoint): void {
    // 끌던 그림은 놓은 뒤에도 새 그림을 받을 때까지 놓은 자리에 둡니다.
    if (floating || move) this.held = { floating, move }; else ({ floating, move } = this.held);
    this.root.style.translate = this.shift.x || this.shift.y ? this.shift.x * zoom + "px " + this.shift.y * zoom + "px" : "";
    for (let index = 0; index < 4; ++index) {
      const canvas = this.canvases[index];
      if (canvas.hidden) continue;
      canvas.style.width = this.width * zoom + "px";
      canvas.style.height = this.height * zoom + "px";
    }
    const canvas = this.canvases[4];
    if (canvas.hidden) return;
    const bounds = floating?.bounds ?? {
      x: this.position.x + (move?.x ?? 0), y: this.position.y + (move?.y ?? 0), width: this.size.x, height: this.size.y
    };
    canvas.style.left = bounds.x * zoom + "px";
    canvas.style.top = bounds.y * zoom + "px";
    canvas.style.width = bounds.width * zoom + "px";
    canvas.style.height = bounds.height * zoom + "px";
    canvas.style.transform = "rotate(" + (floating?.rotation ?? 0) + "deg)";
    canvas.style.clipPath = this.mode === 6 ? this.outside(bounds, zoom) : "";
  }

  // 가리기 도구 아래의 사진은 합성 결과에 이미 들어 있으므로 캔버스 밖으로 나간 부분만 보입니다.
  private outside(bounds: ImageBox, zoom: number): string {
    const left = -bounds.x * zoom, top = -bounds.y * zoom, right = left + this.width * zoom, bottom = top + this.height * zoom;
    const hole = [[left, top], [left, bottom], [right, bottom], [right, top], [left, top]].map(([x, y]) => x + "px " + y + "px");
    return "polygon(evenodd, 0 0, 100% 0, 100% 100%, 0 100%, 0 0, " + hole.join(", ") + ")";
  }

  // 창 종료 시 WebView가 소유한 픽셀 버퍼를 즉시 놓습니다.
  clear(): void {
    this.release();
    for (const canvas of this.canvases) { canvas.width = canvas.height = 0; canvas.hidden = true; }
  }
}
