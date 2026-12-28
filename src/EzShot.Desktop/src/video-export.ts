import { segmented } from "./editor-ui";
import { node } from "./video-types";
import type { VideoState } from "./video-types";

export type VideoExport = { format: "mp4" | "gif" | "proxy"; scale: number; fps: number; mbps: number; colors: number };
const scales = [1, .75, .5], palettes = [256, 128, 64, 32];

// 지난번에 쓴 설정을 이번 내보내기의 시작값으로 되돌립니다.
export function savedVideoExport(state: VideoState): VideoExport {
  const saved = state.exportPreferences ?? {};
  const fps = saved.exportFps ?? 0;
  return {
    format: saved.exportPreset === 1 ? "proxy" : saved.exportFormat === 1 ? "gif" : "mp4",
    scale: scales[saved.exportScale ?? 0] ?? 1,
    fps: Number.isInteger(fps) && fps > 0 ? fps : 0,
    mbps: saved.exportMbps && saved.exportMbps > 0 ? saved.exportMbps : 8,
    colors: palettes[saved.exportPalette ?? 0] ?? 256,
  };
}

// 다음에도 같은 값으로 시작하도록 기존 설정 이름으로 바꿉니다.
export function videoExportPreferences(value: VideoExport, path: string): Record<string, unknown> {
  return {
    exportPreset: value.format === "proxy" ? 1 : 0, exportFormat: value.format === "gif" ? 1 : 0, exportScale: scales.indexOf(value.scale),
    exportFps: value.fps, exportMbps: value.mbps, exportPalette: palettes.indexOf(value.colors),
    exportDirectory: path.slice(0, Math.max(path.lastIndexOf("/"), path.lastIndexOf("\\")) + 1),
  };
}

// 실제 출력과 같은 규칙으로 크기를 내림해 결과 크기·프레임률·예상 용량을 한 줄로 만듭니다.
export function videoExportSummary(state: VideoState, value: VideoExport): string {
  const proxy = value.format === "proxy", scale = proxy ? 1 / state.divisor : value.scale;
  const even = (size: number): number => Math.max(2, Math.floor(size * scale / 2) * 2);
  const original = state.settings.frameRateNumerator / state.settings.frameRateDenominator;
  const fps = proxy ? Math.min(original, state.fps || original) : value.fps || original;
  const total = Math.round(state.duration * 10) / 10, minutes = Math.floor(total / 60), seconds = Math.round((total - minutes * 60) * 10) / 10;
  const parts = [`${even(state.canvas.width)} × ${even(state.canvas.height)}`, `${Math.round(fps * 100) / 100}fps`, `${minutes ? `${minutes}분 ` : ""}${seconds}초`];
  if (value.format !== "gif") {
    const sound = state.clips.some(clip => state.assets.find(asset => asset.id === clip.assetId)?.hasAudio &&
      !state.tracks.find(track => track.id === clip.trackId)?.isMuted);
    const size = (value.mbps + (sound ? .192 : 0)) * state.duration / 8;
    parts.push(`약 ${size < 10 ? Math.max(.1, Math.round(size * 10) / 10) : Math.round(size)}MB`);
  }
  return parts.join(" · ");
}

// 형식에 맞는 항목만 보이고 고른 값을 그대로 고쳐 다른 형식으로 바꿔도 앞서 적은 값을 잃지 않습니다.
export function videoExportForm(panel: HTMLElement, state: VideoState, value: VideoExport): void {
  const summary = node("p", "v-export-summary"), note = node("p", "v-hint", "지금 미리보기와 같은 화질과 프레임률로 저장하며 이미 렌더된 프레임을 다시 씁니다.");
  const rows: [HTMLElement, VideoExport["format"][]][] = [];
  // 이름과 입력을 한 줄에 놓고 그 항목을 쓰는 형식을 함께 적어 둡니다.
  const row = (label: string, control: HTMLElement, ...formats: VideoExport["format"][]): HTMLElement => {
    const line = node("div", "v-property");
    line.append(node("span", "", label), control);
    rows.push([line, formats]);
    return line;
  };
  // 숫자 칸은 단위를 안에 보이고 적을 때마다 예상 결과를 고칩니다.
  const number = (name: string, label: string, unit: string, initial: number, min: number, max: number, step: number, change: (next: number) => void): HTMLElement => {
    const box = node("label", "eu-number"), input = node("input");
    input.type = "number"; input.name = name; input.min = String(min); input.max = String(max); input.step = String(step);
    input.value = initial ? String(initial) : ""; input.setAttribute("aria-label", label);
    input.addEventListener("input", () => { change(input.valueAsNumber || 0); refresh(); });
    box.append(input, node("i", "", unit));
    return box;
  };
  const fps = number("fps", "프레임률", "fps", value.fps, 1, 240, 1, next => { value.fps = next; });
  fps.querySelector("input")!.placeholder = "원본";
  const mbps = number("bitrate", "영상 비트레이트", "Mbps", value.mbps, .1, 1000, .1, next => { value.mbps = next; });
  mbps.querySelector("input")!.required = true;
  // 숨긴 칸은 끄고 결과 줄을 지금 값으로 다시 적습니다.
  const refresh = (): void => {
    for (const [line, formats] of rows) {
      line.hidden = !formats.includes(value.format);
      for (const field of line.querySelectorAll("input")) field.disabled = line.hidden;
    }
    note.hidden = value.format !== "proxy";
    summary.textContent = videoExportSummary(state, value);
  };
  panel.append(
    row("형식", segmented("형식", [{ value: "mp4", label: "MP4" }, { value: "gif", label: "GIF" }, { value: "proxy", label: "프록시" }], value.format,
      next => { value.format = next as VideoExport["format"]; refresh(); }), "mp4", "gif", "proxy"),
    row("크기", segmented("크기", scales.map(item => ({ value: String(item), label: `${item * 100}%` })), String(value.scale),
      next => { value.scale = Number(next); refresh(); }), "mp4", "gif"),
    row("프레임률", fps, "mp4", "gif"), row("비트레이트", mbps, "mp4", "proxy"),
    row("색상 수", segmented("색상 수", palettes.map(item => ({ value: String(item), label: String(item) })), String(value.colors),
      next => { value.colors = Number(next); refresh(); }), "gif"), note, summary);
  refresh();
}
