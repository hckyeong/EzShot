import type { Rect, VideoState, View } from "./video-types";
import type { Stage } from "./video-inspection";
export type VideoDropItem = { id: string; width: number; height: number };
export type VideoDropReady = { projectId: string; at: number; items: VideoDropItem[] };

// 네이티브 캔버스와 동일하게 왼쪽·위는 내림하고 전체 치수는 바깥쪽 짝수로 맞춥니다.
export function videoCanvasBounds(rects: Rect[]): Rect | null {
  if (!rects.length) return null;
  const x = Math.floor(Math.min(...rects.map(r => r.x))), y = Math.floor(Math.min(...rects.map(r => r.y)));
  const right = Math.ceil(Math.max(...rects.map(r => r.x + r.width))), bottom = Math.ceil(Math.max(...rects.map(r => r.y + r.height)));
  return { x, y, width: Math.max(2, Math.ceil((right - x) / 2) * 2), height: Math.max(2, Math.ceil((bottom - y) / 2) * 2) };
}

// 시간에 관계없이 프로젝트에서 참조하는 영상 배치만 자동 캔버스에 포함합니다.
export function referencedVideoRects(state: VideoState): Rect[] {
  const ids = new Set(state.clips.map(clip => clip.placementId));
  return state.placements.filter(item => ids.has(item.id));
}

// 원본 영상 크기와 현재 배율의 24픽셀 간격으로 복수 드롭의 최종 경계를 미리 구합니다.
export function videoDropLayout(state: VideoState, items: VideoDropItem[], point: { x: number; y: number }, spacing: number) {
  const origin = state.clips.length || state.effects.length ? point : { x: 0, y: 0 };
  const placements = items.map((item, index) => ({ x: origin.x + index * spacing, y: origin.y + index * spacing, width: item.width, height: item.height }));
  return { placements, canvas: videoCanvasBounds([...referencedVideoRects(state), ...placements])! };
}

// 캔버스가 바뀌어도 기존 영상의 표시 배율과 화면 위치를 유지할 보기값을 계산합니다. 여백은 맞춤 배율에만 반영합니다.
export function preserveVideoDropView(oldCanvas: Rect, nextCanvas: Rect, stage: Stage, width: number, height: number,
  gap = { width: 0, height: 0 }): View {
  const fit = Math.min((width - gap.width) / nextCanvas.width, (height - gap.height) / nextCanvas.height);
  return { zoom: stage.scale / fit,
    offsetX: stage.left + (nextCanvas.x - oldCanvas.x) * stage.scale - (width - nextCanvas.width * stage.scale) / 2,
    offsetY: stage.top + (nextCanvas.y - oldCanvas.y) * stage.scale - (height - nextCanvas.height * stage.scale) / 2 };
}
