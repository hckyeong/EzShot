import type { Effect, Placement, Rect } from "./video-types";
import { node } from "./video-types";

export type Guide = { position: number; start: number; end: number };
export type Draft = { placements: Placement[]; vertical?: Guide; horizontal?: Guide; effect?: Effect };
type Tile = { x: number; y: number; width: number; height: number };
type Metadata = { canvasBounds: Rect; scaleX: number; scaleY: number; tiles: Tile[]; removed: Omit<Tile,"width"|"height">[]; draft: Draft };
export type Stage = { scale: number; left: number; top: number };

// 네이티브 합성에서 바뀐 타일만 브라우저의 같은 픽셀 객체에 덮어씁니다.
export class VideoDraftSurface {
  private readonly tiles = new Map<string, { tile: Tile; canvas: HTMLCanvasElement; context: CanvasRenderingContext2D; image: ImageData }>();
  private previous?: Metadata;

  // 조작용 타일은 영상 프레임과 독립적인 표면에 표시합니다.
  constructor(private readonly host: HTMLElement) {}

  // 변경 타일의 캔버스·픽셀 버퍼를 재사용하고 불투명 영상은 알파 나눗셈을 생략합니다.
  update(raw: ArrayBuffer, stage: Stage, basis: Rect): Draft {
    if (raw.byteLength < 4) throw new Error("조작 미리보기 헤더가 잘렸습니다.");
    const prefix = new DataView(raw).getUint32(0,true);
    if (prefix > raw.byteLength-4) throw new Error("조작 미리보기 메타데이터가 잘렸습니다.");
    const metadata = JSON.parse(new TextDecoder().decode(new Uint8Array(raw,4,prefix))) as Metadata;
    if (!(metadata.scaleX>0&&metadata.scaleY>0)) throw new Error("조작 미리보기 배율이 잘못되었습니다.");
    for (const tile of metadata.removed) {
      const key = `${tile.x},${tile.y}`;
      this.tiles.get(key)?.canvas.remove(); this.tiles.delete(key);
    }
    let offset = 4+prefix;
    for (const tile of metadata.tiles) {
      const length=tile.width*tile.height*4;
      if (!Number.isSafeInteger(length)||tile.width<1||tile.width>256||tile.height<1||tile.height>256||offset+length>raw.byteLength)
        throw new Error("조작 타일 크기가 유효하지 않습니다.");
      const key=`${tile.x},${tile.y}`;
      let saved=this.tiles.get(key);
      if (!saved || saved.tile.width!==tile.width || saved.tile.height!==tile.height) {
        const canvas=saved?.canvas??node("canvas");
        canvas.width=tile.width; canvas.height=tile.height;
        const context=canvas.getContext("2d");
        if (!context) throw new Error("조작 타일의 캔버스를 열 수 없습니다.");
        saved={tile,canvas,context,image:context.createImageData(tile.width,tile.height)};
        this.tiles.set(key,saved);
      }
      const {canvas,context,image:rgba}=saved;
      if (!canvas.isConnected) this.host.append(canvas);
      const bgra=new Uint8Array(raw,offset,length);
      for (let i=0;i<length;i+=4) {
        const alpha=bgra[i+3];
        if (alpha===255) {
          rgba.data[i]=bgra[i+2]; rgba.data[i+1]=bgra[i+1]; rgba.data[i+2]=bgra[i]; rgba.data[i+3]=255;
        } else {
          const scale=alpha?255/alpha:0;
          rgba.data[i]=bgra[i+2]*scale; rgba.data[i+1]=bgra[i+1]*scale; rgba.data[i+2]=bgra[i]*scale; rgba.data[i+3]=alpha;
        }
      }
      context.putImageData(rgba,0,0);
      saved.tile=tile;
      offset+=length;
    }
    if (offset!==raw.byteLength) throw new Error("조작 타일의 남은 데이터가 유효하지 않습니다.");
    this.previous=metadata;
    this.host.hidden=false;
    this.layout(stage,basis);
    return metadata.draft;
  }

  // 화면 배율이 바뀌면 원시 픽셀을 다시 읽지 않고 타일의 세계 좌표만 옮깁니다.
  layout(stage: Stage, basis: Rect): void {
    const metadata=this.previous;
    if (!metadata) return;
    const sx=stage.scale/metadata.scaleX, sy=stage.scale/metadata.scaleY;
    const left=stage.left-basis.x*stage.scale, top=stage.top-basis.y*stage.scale;
    for (const {tile,canvas} of this.tiles.values()) Object.assign(canvas.style,{
      left:`${left+tile.x*256*sx}px`,top:`${top+tile.y*256*sy}px`,width:`${tile.width*sx}px`,height:`${tile.height*sy}px`,
    });
    const frame=metadata.canvasBounds;
    const x=left+frame.x*stage.scale,y=top+frame.y*stage.scale;
    this.host.style.clipPath=`inset(${y}px ${this.host.clientWidth-x-frame.width*stage.scale}px ${this.host.clientHeight-y-frame.height*stage.scale}px ${x}px)`;
  }

  // 새 조작과 창 종료에서는 이전 타일을 해제합니다.
  clear(): void {
    this.previous=undefined; this.tiles.clear(); this.host.replaceChildren(); this.host.hidden=true;
  }
}
