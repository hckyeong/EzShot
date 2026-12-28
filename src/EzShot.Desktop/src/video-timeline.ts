import type { DesktopApi } from "./api";
import { icon } from "./editor-icons";
import type { IconName } from "./editor-icons";
import type { VideoThumbnails } from "./video-thumbnails";
import { clock, effectKind, effectNames, node } from "./video-types";
import type { Clip, Effect, VideoState, CachedRange, WaveBins } from "./video-types";

export type TrimRequest = { id: string; sourceTime: number; end: boolean };
export type TimelineTarget = { at: number; trackId?: string; layerIndex?: number };
type Commands = {
  run(operation: string, args?: Record<string, unknown>): Promise<void>;
  seek(at: number, commit: boolean): void;
  interact(active: boolean): void;
  trim(request: TrimRequest | null): void;
  insertAsset(id: string, target: TimelineTarget): void;
  textEffect(id: string): void;
  status(message: string): void;
};
type Drag = {
  pointer: number; x: number; y: number; seconds: number; item?: Clip | Effect;
  element?: HTMLElement; effect: boolean; trim: "" | "start" | "end"; moved: boolean; selecting: Promise<void>;
  projectId: string; revision: number; scale: number; released: boolean; committing: boolean;
  items: { item: Clip | Effect; effect: boolean }[];
};

// 타임라인 행, 캐시 범위, 파형과 직접 조작 영역을 표시합니다.
export class VideoTimeline {
  private state: VideoState | undefined;
  private readonly body = node("div", "v-timeline-body");
  private readonly playhead = node("div", "v-playhead");
  private readonly mark = node("i", "v-playhead-mark");
  private readonly razorLine = node("div", "v-razor-line");
  private readonly cacheLine = node("div", "v-cache-line");
  private readonly collapsed = new Set<string>();
  private readonly waveforms = new Map<string, Promise<WaveBins>>();
  private readonly observedWaves = new WeakMap<Element, { clip: Clip; width: number }>();
  private readonly observer: IntersectionObserver;
  private drag: Drag | undefined;
  private ranges: CachedRange[] = [];
  private marquee?: { x: number; y: number; additive: boolean; clips: string[]; effects: string[] };
  private readonly selectionBox = node("div", "v-selection-marquee");
  private zoom?: { scale: number; seconds: number; offset: number };
  private zooming = false;
  private readonly header = 132;
  snap = true;
  razor = false;
  position = 0;

  // 기존 행의 콘텐츠만 필요 시 파형을 준비하도록 화면 교차를 추적합니다.
  constructor(readonly root: HTMLElement, private readonly api: DesktopApi, private readonly actions: Commands,
    private readonly thumbnails?: VideoThumbnails) {
    root.classList.add("v-timeline");
    root.tabIndex = 0;
    root.append(this.body);
    this.observer = new IntersectionObserver(items => {
      for (const entry of items) {
        if (!entry.isIntersecting) continue;
        this.observer.unobserve(entry.target);
        const data = this.observedWaves.get(entry.target);
        if (data && entry.target instanceof HTMLCanvasElement) void this.drawWave(entry.target, data.clip, data.width);
      }
    }, { root });
    root.addEventListener("pointerdown", this.down);
    root.addEventListener("pointermove", this.move);
    root.addEventListener("pointerup", this.up);
    root.addEventListener("pointercancel", this.cancel);
    root.addEventListener("lostpointercapture", this.lostCapture);
    root.addEventListener("keydown", this.keys);
    root.addEventListener("pointerleave", () => this.razorLine.hidden = true);
    root.addEventListener("dblclick", this.doubleClick);
    root.addEventListener("dragover", this.dragOver);
    root.addEventListener("drop", this.drop);
    root.addEventListener("wheel", this.wheel, { passive: false });
  }

  // 조작 중에는 기존 막대를 유지하고 확정 응답을 받은 뒤 행을 다시 배치합니다.
  render(state: VideoState): void {
    const drag = this.drag;
    if (drag && (drag.projectId !== state.projectId || drag.scale !== state.pixelsPerSecond ||
        !drag.committing && drag.revision !== state.revision)) this.finishDrag(drag, false);
    this.state = state;
    if (this.drag) {
      if (!this.marquee) for (const span of this.body.querySelectorAll<HTMLElement>(".v-span")) {
        span.classList.toggle("selected", (span.dataset.effect === "true" ? state.selection.effectIds : state.selection.clipIds).includes(span.dataset.id!));
      }
      return;
    }
    this.observer.disconnect();
    const focused = this.focusedToggle();
    this.body.replaceChildren();
    const width = Math.max(this.root.clientWidth - this.header - 2, (state.duration + 1) * state.pixelsPerSecond, 280);
    this.body.style.width = `${width + this.header}px`;
    this.root.style.setProperty("--video-row-header", `${this.header}px`);
    this.root.classList.toggle("v-razor-mode", this.razor);
    const ruler = this.ruler(width);
    ruler.append(this.cacheLine, this.mark);
    this.body.append(ruler);
    const tracks = new Map(state.tracks.map(track => [track.id, track]));
    const effects = new Map(state.effectTracks.map(track => [track.id, track]));
    for (const id of [...state.layerOrder].reverse()) {
      const track = tracks.get(id);
      const effect = effects.get(id);
      if (track) {
        const clips = state.clips.filter(clip => clip.trackId === id);
        const visible = track.isVisible !== false;
        const video = this.row(id, track.name, "video", width);
        this.toggle(video, visible, ["eye", "eyeOff"], `${track.name} ${visible ? "영상 끄기 (소리는 그대로)" : "영상 켜기"}`,
          () => { void this.actions.run("visibility", { id, value: !visible }); });
        for (const clip of clips) video.append(this.clip(clip, false, !visible));
        this.body.append(video);
        // 소리가 있는 클립이 하나도 없으면 빈 오디오 줄을 만들지 않습니다.
        const sounds = clips.filter(clip => state.assets.find(asset => asset.id === clip.assetId)?.hasAudio);
        if (sounds.length) {
          const audio = this.row(id, "오디오", "audio", width);
          this.toggle(audio, !track.isMuted, ["speaker", "muted"], `${track.name} ${track.isMuted ? "소리 켜기" : "소리 끄기"}`,
            () => { void this.actions.run("mute", { id, value: !track.isMuted }); });
          for (const clip of sounds) audio.append(this.clip(clip, true, track.isMuted));
          this.body.append(audio);
        }
      } else if (effect) {
        const row = this.row(id, effect.name, "effect", width);
        row.classList.toggle("v-collapsed-effect", this.collapsed.has(id));
        this.toggle(row, effect.isVisible, ["eye", "eyeOff"], `${effect.name} ${effect.isVisible ? "숨기기" : "보이기"}`,
          () => { void this.actions.run("visibility", { id, value: !effect.isVisible }); });
        for (const item of state.effects.filter(value => value.trackId === id)) {
          const bar = this.timeSpan(item, true, false);
          const kind = effectKind(item);
          bar.append(node("span", "", kind === "Text" ? item.style.text || "텍스트" : effectNames[kind]));
          bar.classList.toggle("v-mask-span", kind === "Mosaic" || kind === "Blur");
          bar.classList.toggle("v-off", !effect.isVisible || !item.isVisible);
          row.append(bar);
        }
        this.body.append(row);
      }
    }
    if (!state.layerOrder.length) this.body.append(this.row("", "영상", "video", width));
    this.body.append(this.playhead, this.razorLine);
    this.razorLine.hidden = true;
    this.setPosition(this.position);
    this.setCached(this.ranges);
    if (this.zoom) this.root.scrollLeft = this.header + this.zoom.seconds * state.pixelsPerSecond - this.zoom.offset;
    if (focused) (this.body.querySelector<HTMLElement>(focused) ?? this.root).focus({ preventScroll: true });
  }

  // 켜고 끈 뒤 줄을 다시 만들어도 같은 단추에 키보드 초점을 돌려줄 선택자를 만듭니다.
  private focusedToggle(): string {
    const active = document.activeElement;
    if (!active || !this.body.contains(active)) return "";
    const row = active.closest<HTMLElement>(".v-track");
    return `[data-track-id="${CSS.escape(row?.dataset.trackId ?? "")}"][data-track-kind="${row?.dataset.trackKind}"] .v-row-toggle`;
  }

  // 아직 응답을 받지 못한 확대까지 포함한 현재 시간 눈금 배율입니다.
  get scale(): number { return this.zoom?.scale ?? this.state?.pixelsPerSecond ?? 80; }

  // 전체 길이가 한 화면에 들어가는 시간 눈금 배율을 구합니다.
  fitScale(): number {
    const duration = this.state?.duration ?? 0;
    return duration > 0 ? this.limit((this.root.clientWidth - this.header - 14) / (duration * 1.04)) : 80;
  }

  // 단추·막대·키로 확대할 때는 재생 위치를, 보이지 않으면 화면 가운데를 고정합니다.
  zoomTo(scale: number): void {
    const state = this.state;
    if (!state || this.drag) return;
    const at = this.header + this.position * state.pixelsPerSecond - this.root.scrollLeft;
    const offset = at >= this.header && at <= this.root.clientWidth ? at : (this.header + this.root.clientWidth) / 2;
    this.zoomAt(this.limit(scale), offset);
  }

  // 클립과 효과가 시작하거나 끝나는 시각 중 재생 위치 앞이나 뒤의 가장 가까운 곳을 찾습니다.
  editPoint(direction: 1 | -1): number | undefined {
    const state = this.state;
    if (!state) return undefined;
    const points = [0, state.duration, ...[...state.clips, ...state.effects].flatMap(item => [item.start, item.end])]
      .filter(at => at <= state.duration && (at - this.position) * direction > .0005);
    return points.length ? direction > 0 ? Math.min(...points) : Math.max(...points) : undefined;
  }

  // 키로 옮긴 재생 위치가 화면 밖이면 가운데로 스크롤합니다.
  reveal(): void {
    const x = this.position * (this.state?.pixelsPerSecond ?? 80), view = this.root.clientWidth - this.header;
    if (x < this.root.scrollLeft || x > this.root.scrollLeft + view - 2) this.root.scrollLeft = x - view / 2;
  }

  // 시간 눈금의 배율을 호스트가 받는 범위로 제한합니다.
  private limit(scale: number): number { return Math.max(2, Math.min(800, scale)); }

  // Ctrl+휠은 포인터 아래 시간을 고정한 채 시간 눈금 배율만 바꿉니다.
  private wheel = (event: WheelEvent): void => {
    if (!event.ctrlKey) return;
    event.preventDefault();
    const state = this.state;
    if (!state || this.drag || !event.deltaY) return;
    const delta = Math.max(-300, Math.min(300, event.deltaY * (event.deltaMode === 1 ? 33 : 1)));
    const scale = this.limit((this.zoom?.scale ?? state.pixelsPerSecond) * Math.exp(-delta * .0015));
    this.zoomAt(scale, Math.max(this.header, event.clientX - this.root.getBoundingClientRect().left));
  };

  // 화면의 한 지점에 보이던 시각을 그 자리에 둔 채 배율을 바꿉니다.
  private zoomAt(scale: number, offset: number): void {
    if (!this.state) return;
    this.zoom = { scale, seconds: (offset - this.header + this.root.scrollLeft) / this.state.pixelsPerSecond, offset };
    void this.applyZoom();
  }

  // 연속 휠 입력은 진행 중인 요청이 끝난 뒤 마지막 배율만 다시 보냅니다.
  private async applyZoom(): Promise<void> {
    if (this.zooming) return;
    this.zooming = true;
    try {
      for (let sent = NaN; this.zoom && this.zoom.scale !== sent && this.state;) {
        sent = this.zoom.scale;
        if (sent !== this.state.pixelsPerSecond) await this.actions.run("timelineZoom", { pixelsPerSecond: sent });
      }
    } finally { this.zoom = undefined; this.zooming = false; }
  }

  // 시간눈금 폭에 맞는 1·2·5 단위 표시 간격을 선택합니다.
  private ruler(width: number): HTMLElement {
    const bar = node("div", "v-ruler");
    const title = node("div", "v-header");
    title.append(node("span", "", "시간"));
    bar.append(title);
    const scale = this.state?.pixelsPerSecond ?? 80;
    const unit = 70 / scale;
    const base = 10 ** Math.floor(Math.log10(unit));
    const step = [1, 2, 5, 10].map(value => value * base).find(value => value >= unit) ?? unit;
    const count = Math.min(12000, Math.floor(width / scale / step));
    for (let i = 0; i <= count; i++) {
      const time = clock(i * step).replace(/^00:/, "");
      const mark = node("span", "v-tick", step >= 1 ? time.replace(/\.000$/, "") : time);
      mark.style.left = `${this.header + i * step * scale}px`;
      bar.append(mark);
    }
    return bar;
  }

  // 수평 스크롤 중에도 트랙 라벨은 표시 영역의 왼쪽에 유지합니다.
  private row(id: string, label: string, kind: string, width: number): HTMLElement {
    const row = node("div", `v-track v-track-${kind}`);
    row.dataset.trackId = id; row.dataset.trackKind = kind; row.style.width = `${width + this.header}px`;
    const title = node("div", "v-header");
    title.append(node("span", "", label));
    title.title = label;
    if (id) {
      title.draggable = kind !== "audio";
      title.addEventListener("dragstart", event => {
        event.dataTransfer?.setData("application/x-ezshot-track", id);
        if (event.dataTransfer) event.dataTransfer.effectAllowed = "move";
      });
    }
    row.append(title);
    return row;
  }

  // 줄 이름 옆의 눈·소리 단추는 지금 상태와 누르면 할 일을 모양과 이름으로 함께 알립니다.
  private toggle(row: HTMLElement, on: boolean, icons: readonly [IconName, IconName], label: string, run: () => void): void {
    const button = node("button", "v-row-toggle");
    button.type = "button"; button.title = label; button.setAttribute("aria-label", label);
    button.classList.toggle("v-off", !on);
    button.append(icon(icons[on ? 0 : 1], 16));
    button.addEventListener("click", run);
    row.firstElementChild?.append(button);
  }

  // 영상 막대에는 원본 장면과 이름을, 연결된 소리 막대에는 파형을 보이고 꺼진 줄은 흐리게 합니다.
  private clip(clip: Clip, audio: boolean, off: boolean): HTMLElement {
    const asset = this.state?.assets.find(value => value.id === clip.assetId);
    const bar = this.timeSpan(clip, false, audio);
    bar.classList.toggle("v-off", off);
    if (audio) {
      const wave = node("canvas", "v-wave");
      wave.setAttribute("aria-label", "원본 오디오 파형");
      const width = Math.min(2048, Math.max(32, Math.ceil((clip.end - clip.start) * (this.state?.pixelsPerSecond ?? 80))));
      this.observedWaves.set(wave, { clip, width });
      this.observer.observe(wave);
      bar.append(wave);
    } else {
      const speed = clip.playbackSpeed ?? 1;
      if (this.thumbnails) bar.append(this.thumbnail(this.thumbnails, clip.assetId));
      bar.append(node("span", "", (asset?.name ?? "원본 없음") + (speed === 1 ? "" : ` · ${Math.round(speed * 100) / 100}×`)));
    }
    bar.title = `${asset?.name ?? "원본 없음"} · ${clock(clip.start)} – ${clock(clip.end)}`;
    return bar;
  }

  // 받은 장면은 바로 넣고 아직 없으면 자리만 잡아 둔 뒤 도착할 때 채웁니다.
  private thumbnail(thumbnails: VideoThumbnails, id: string): HTMLElement {
    const box = node("div", "v-span-thumb");
    // 준비된 주소만 그림으로 만들어 빈 그림 표시가 나타나지 않게 합니다.
    const show = (url: string | undefined): void => {
      if (!url) return;
      const image = node("img");
      image.alt = ""; image.draggable = false; image.src = url;
      box.replaceChildren(image);
    };
    const ready = thumbnails.get(id);
    if (ready) show(ready);
    else void thumbnails.load(id).then(url => { if (box.isConnected) show(url); });
    return box;
  }

  // 표본 집계는 호스트에 맡기고 반환된 최소·최대 열만 그립니다.
  private async drawWave(canvas: HTMLCanvasElement, clip: Clip, width: number): Promise<void> {
    const key = `${clip.assetId}|${clip.sourceIn}|${clip.sourceOut}|${width}`;
    let task = this.waveforms.get(key);
    if (!task) {
      task = this.api.call<WaveBins>("video.waveform", { assetId: clip.assetId, start: clip.sourceIn, end: clip.sourceOut, columns: width, detailed: false });
      this.waveforms.set(key, task);
      if (this.waveforms.size > 128) this.waveforms.delete(this.waveforms.keys().next().value!);
    }
    try {
      const wave = await task;
      if (!canvas.isConnected || wave.failed) return;
      canvas.width = width; canvas.height = 22;
      const context = canvas.getContext("2d");
      if (!context) return;
      context.strokeStyle = "#d6efe6";
      context.beginPath();
      for (let index = 0; index < wave.bins.length; index++) {
        const x = index * width / wave.bins.length + .5;
        context.moveTo(x, 11 - wave.bins[index].maximum * 10);
        context.lineTo(x, 11 - wave.bins[index].minimum * 10);
      }
      context.stroke();
    } catch { this.waveforms.delete(key); }
  }

  // 편집 요소의 시간 영역과 앞뒤 트림 손잡이를 맞춥니다.
  private timeSpan(item: Clip | Effect, effect: boolean, audio: boolean): HTMLElement {
    const scale = this.state?.pixelsPerSecond ?? 80;
    const element = node("div", `v-span ${audio ? "v-audio-span" : ""}`);
    element.dataset.id = item.id; element.dataset.effect = String(effect);
    element.style.left = `${this.header + item.start * scale}px`;
    element.style.width = `${Math.max(2, (item.end - item.start) * scale)}px`;
    element.classList.toggle("selected", !!(effect ? this.state?.selection.effectIds : this.state?.selection.clipIds)?.includes(item.id));
    for (const side of ["start", "end"]) {
      const grip = node("div", `v-trim v-trim-${side}`);
      grip.dataset.trim = side;
      element.append(grip);
    }
    return element;
  }

  // 재생 위치와 프레임 표시를 독립적으로 갱신합니다.
  setPosition(position: number): void {
    this.position = position;
    this.playhead.style.left = this.mark.style.left = `${this.header + position * (this.state?.pixelsPerSecond ?? 80)}px`;
  }

  // 시간 눈금 아래 띠에 편집본 전체 길이를 회색으로 깔고 가렌더가 끝난 구간만 녹색으로 덮습니다.
  setCached(ranges: CachedRange[]): void {
    this.ranges = ranges;
    const scale = this.state?.pixelsPerSecond ?? 80;
    this.cacheLine.style.width = `${(this.state?.duration ?? 0) * scale}px`;
    this.cacheLine.replaceChildren(...ranges.map(range => {
      const span = node("i");
      span.style.left = `${range.start * scale}px`;
      span.style.width = `${Math.max(1, (range.end - range.start) * scale)}px`;
      return span;
    }));
  }

  // 포인터 위치를 스크롤을 포함한 시간 좌표로 바꿉니다.
  private timeAt(x: number): number {
    return Math.max(0, (x - this.root.getBoundingClientRect().left - this.header + this.root.scrollLeft) / (this.state?.pixelsPerSecond ?? 80));
  }

  // 그룹 이동은 선택 묶음 자체를 제외한 시간선과 다른 요소의 경계에 붙습니다.
  private snapAt(seconds: number, exclude?: string, includePlayhead = true, group = false): number {
    if (!this.snap || !this.state) return Math.max(0, seconds);
    const selected = exclude && (group || this.drag?.item && !this.drag.trim)
      ? [...this.state.selection.clipIds, ...this.state.selection.effectIds] : [];
    const markers = [
      0, ...(includePlayhead ? [this.position] : []),
      ...[...this.state.clips, ...this.state.effects].filter(item => item.id !== exclude && !selected.includes(item.id)).flatMap(item => [item.start, item.end]),
    ];
    let nearest = seconds, distance = 8 / this.state.pixelsPerSecond;
    for (const marker of markers) {
      const gap = Math.abs(seconds - marker);
      if (gap <= distance) { distance = gap; nearest = marker; }
    }
    return Math.max(0, nearest);
  }

  // 클릭한 행과 위아래 경계에서 기존 행 또는 새 레이어의 목적지를 구분합니다.
  targetAt(x: number, y: number): TimelineTarget {
    const target = document.elementFromPoint(x, y)?.closest<HTMLElement>(".v-track");
    const at = this.snapAt(this.timeAt(x));
    const id = target?.dataset.trackId;
    if (!target || !this.state || !id) return { at };
    const rect = target.getBoundingClientRect();
    const index = this.state.layerOrder.indexOf(id);
    if (y - rect.top < 5 || rect.bottom - y <= 5) return { at, layerIndex: y - rect.top < 5 ? index + 1 : index };
    return target.dataset.trackKind === "effect" ? { at, layerIndex: index } : { at, trackId: id };
  }

  // 선택 도구 이동과 컷 도구 클릭을 분리하고 편집 위치는 선택만으로 바꾸지 않습니다.
  private down = (event: PointerEvent): void => {
    if (this.drag || event.button !== 0 || !(event.target instanceof HTMLElement) || !this.state || event.target.closest("button,.v-header")) return;
    this.root.focus({ preventScroll: true });
    const element = event.target.closest<HTMLElement>(".v-span");
    const effect = element?.dataset.effect === "true";
    const item = (effect ? this.state.effects : this.state.clips).find(clip => clip.id === element?.dataset.id);
    const seconds = this.timeAt(event.clientX);
    if (this.razor) {
      if (item) {
        const atPlayhead = this.snap && this.position > item.start && this.position < item.end && Math.abs(seconds - this.position) * this.state.pixelsPerSecond <= 8;
        void this.actions.run("split", { id: item.id, effect, at: atPlayhead ? this.position : seconds, preserveTime: atPlayhead });
      }
      return;
    }
    const trim = event.target.dataset.trim as "" | "start" | "end" | undefined;
    const selecting = item && (!element?.classList.contains("selected") || event.ctrlKey || event.shiftKey)
      ? this.actions.run("select", { id: item.id, effect, toggle: event.ctrlKey, extend: event.shiftKey }) : Promise.resolve();
    if (item && (event.ctrlKey || event.shiftKey)) return;
    if (!item && !event.target.closest(".v-ruler,.v-playhead")) {
      const rect = this.body.getBoundingClientRect();
      this.marquee = { x: event.clientX - rect.left, y: event.clientY - rect.top, additive: event.ctrlKey,
        clips: [...this.state.selection.clipIds], effects: [...this.state.selection.effectIds] };
    }
    const grouped = item && !trim && element?.classList.contains("selected");
    const items = grouped ? [
      ...this.state.clips.filter(value => this.state!.selection.clipIds.includes(value.id)).map(item => ({ item, effect: false })),
      ...this.state.effects.filter(value => this.state!.selection.effectIds.includes(value.id)).map(item => ({ item, effect: true })),
    ] : item ? [{ item, effect }] : [];
    this.drag = { pointer: event.pointerId, x: event.clientX, y: event.clientY, seconds, item, element: element ?? undefined,
      effect, trim: trim ?? "", moved: false, selecting, items, released: false, committing: false,
      projectId: this.state.projectId, revision: this.state.revision, scale: this.state.pixelsPerSecond };
    this.root.setPointerCapture(event.pointerId);
    this.actions.interact(true);
    if (!item && !this.marquee) this.actions.seek(Math.min(this.state.duration, this.snapAt(seconds, undefined, false)), false);
  };

  // 이동 중 시간선은 즉시 표시하고 실제 편집은 포인터를 놓을 때 확정합니다.
  private move = (event: PointerEvent): void => {
    const state = this.state;
    if (!state) return;
    const at = this.timeAt(event.clientX);
    this.razorLine.hidden = !this.razor;
    if (this.razor) this.razorLine.style.left = `${this.header + this.snapAt(at) * state.pixelsPerSecond}px`;
    const drag = this.drag;
    if (!drag || drag.released || drag.pointer !== event.pointerId) return;
    const delta = at - drag.seconds;
    drag.moved ||= Math.abs(event.clientX - drag.x) > 3 || Math.abs(event.clientY - drag.y) > 3;
    if (this.marquee) this.updateMarquee(event.clientX, event.clientY);
    else if (!drag.item) this.actions.seek(Math.min(state.duration, this.snapAt(at, undefined, false)), false);
    else if (drag.moved && drag.element) {
      if (drag.trim) {
        drag.element.classList.add("v-trimming");
        if (!drag.effect) {
          const clip = drag.item as Clip;
          const end = drag.trim === "end";
          const sourceTime = (end ? clip.sourceOut : clip.sourceIn) +
            (this.snapAt((end ? clip.end : clip.start) + delta, clip.id) - (end ? clip.end : clip.start)) * clip.speed;
          this.actions.trim({ id: clip.id, sourceTime: Math.max(0, sourceTime), end });
        }
      }
      else this.showMove(drag, this.moveDelta(drag, at));
    }
  };

  // 미리보기와 확정에 같은 스냅·0초 경계 보정을 적용합니다.
  private moveDelta(drag: Drag, at: number): number {
    const item = drag.item!;
    const delta = this.snapAt(item.start + at - drag.seconds, item.id, true, true) - item.start;
    return Math.max(-Math.min(...drag.items.map(value => value.item.start)), delta);
  }

  // 선택 묶음과 연결 오디오를 동일한 시간 간격으로 옮겨 표시합니다.
  private showMove(drag: Drag, delta: number): void {
    for (const span of this.body.querySelectorAll<HTMLElement>(".v-span")) {
      if (drag.items.some(value => value.item.id === span.dataset.id && value.effect === (span.dataset.effect === "true"))) {
        span.style.transform = `translateX(${delta * drag.scale}px)`;
      }
    }
  }

  // 호스트 응답 전까지 이동 표시를 유지하고 조작이 유효할 때만 확정합니다.
  private up = (event: PointerEvent): void => {
    const drag = this.drag;
    if (!drag || drag.released || drag.pointer !== event.pointerId) return;
    const marquee = this.marquee;
    const chosen = marquee ? this.updateMarquee(event.clientX, event.clientY) : undefined;
    drag.released = true;
    this.marquee = undefined;
    this.selectionBox.remove();
    if (this.root.hasPointerCapture(event.pointerId)) this.root.releasePointerCapture(event.pointerId);
    this.actions.trim(null);
    if (chosen) {
      void this.actions.run("selectItems", chosen).catch(error => this.actions.status(String(error))).finally(() => this.finishDrag(drag));
      return;
    }
    const item = drag.item;
    const delta = this.timeAt(event.clientX) - drag.seconds;
    if (!item) {
      this.actions.seek(this.position, true);
      this.finishDrag(drag);
      return;
    }
    if (!drag.moved) {
      void drag.selecting.then(() => {
        if (this.drag === drag) return this.actions.run("select", { id: item.id, effect: drag.effect });
      }).catch(error => this.actions.status(String(error))).finally(() => this.finishDrag(drag));
      return;
    }
    const destination = this.targetAt(event.clientX, event.clientY);
    const effectTrack = document.elementFromPoint(event.clientX, event.clientY)?.closest<HTMLElement>(".v-track-effect")?.dataset.trackId;
    if (drag.effect && effectTrack) { destination.trackId = effectTrack; delete destination.layerIndex; }
    const moveDelta = drag.trim ? 0 : this.moveDelta(drag, this.timeAt(event.clientX));
    if (!drag.trim) this.showMove(drag, moveDelta);
    void drag.selecting.then(async () => {
      if (this.drag !== drag) return;
      drag.committing = true;
      if (drag.trim) {
        const editStart = drag.trim === "start" ? this.snapAt(item.start + delta, item.id) : item.start;
        const editEnd = drag.trim === "end" ? this.snapAt(item.end + delta, item.id) : item.end;
        if (editEnd <= editStart) return;
        const clip = drag.effect ? null : item as Clip;
        const start = clip ? Math.max(0, clip.sourceIn + (editStart - clip.start) * clip.speed) : editStart;
        const asset = clip ? this.state?.assets.find(value => value.id === clip.assetId) : undefined;
        const unboundedEnd = clip ? clip.sourceOut + (editEnd - clip.end) * clip.speed : editEnd;
        const end = asset ? Math.min(asset.duration, unboundedEnd) : unboundedEnd;
        await this.actions.run("trim", { id: item.id, effect: drag.effect, start, end, preserveTime: drag.effect });
      } else {
        const at = item.start + moveDelta;
        const group = drag.items.length > 1;
        const sameType = drag.effect ? this.state?.effectTracks : this.state?.tracks;
        const offset = destination.trackId && sameType ? sameType.findIndex(track => track.id === destination.trackId) - sameType.findIndex(track => track.id === item.trackId) : 0;
        await this.actions.run("move", { ...destination, at, effect: drag.effect, id: item.id, group, delta: at - item.start, trackOffset: offset, preserveTime: true });
      }
    }).catch(error => this.actions.status(String(error))).finally(() => this.finishDrag(drag));
  };

  // 끝난 조작만 정리하여 뒤늦은 응답이 새 조작을 해제하지 않게 합니다.
  private finishDrag(drag: Drag, redraw = true): void {
    if (this.drag !== drag) return;
    this.drag = undefined;
    this.marquee = undefined;
    this.selectionBox.remove();
    if (this.root.hasPointerCapture(drag.pointer)) this.root.releasePointerCapture(drag.pointer);
    this.actions.trim(null);
    if (redraw && this.state) this.render(this.state);
    this.actions.interact(false);
  }

  // 취소된 포인터에서는 모델을 바꾸지 않고 이동 초안만 되돌립니다.
  private cancel = (): void => {
    if (this.drag) this.finishDrag(this.drag);
  };

  // 포인터를 잃었을 때만 초안을 취소하고 이미 놓은 확정 작업은 유지합니다.
  private lostCapture = (event: PointerEvent): void => {
    if (this.drag?.pointer === event.pointerId && !this.drag.released) this.cancel();
  };

  // 사각 선택은 화면에서만 미리 표시하고 놓을 때 한 번 확정하여 취소 시 기존 선택을 보존합니다.
  private updateMarquee(x: number, y: number): { clipIds: string[]; effectIds: string[] } {
    const marquee = this.marquee!;
    const rect = this.body.getBoundingClientRect();
    const left = Math.min(marquee.x, x - rect.left), right = Math.max(marquee.x, x - rect.left);
    const top = Math.min(marquee.y, y - rect.top), bottom = Math.max(marquee.y, y - rect.top);
    const clips = new Set(marquee.additive ? marquee.clips : []);
    const effects = new Set(marquee.additive ? marquee.effects : []);
    for (const span of this.body.querySelectorAll<HTMLElement>(".v-span")) {
      const box = span.getBoundingClientRect();
      const row = span.closest<HTMLElement>(".v-track")!.getBoundingClientRect();
      if (box.right - rect.left >= left && box.left - rect.left <= right &&
          row.bottom - rect.top >= top && row.top - rect.top <= bottom && span.dataset.id) {
        (span.dataset.effect === "true" ? effects : clips).add(span.dataset.id);
      }
    }
    for (const span of this.body.querySelectorAll<HTMLElement>(".v-span")) {
      span.classList.toggle("selected", (span.dataset.effect === "true" ? effects : clips).has(span.dataset.id!));
    }
    Object.assign(this.selectionBox.style, { left: `${left}px`, top: `${top}px`, width: `${right-left}px`, height: `${bottom-top}px`, zIndex: "6" });
    this.body.append(this.selectionBox);
    return { clipIds: [...clips], effectIds: [...effects] };
  }

  // 조작 중 전체 선택은 막고 Escape는 사각 선택과 이동 초안만 취소합니다.
  private keys = (event: KeyboardEvent): void => {
    if (!this.drag) return;
    if (event.key === "Escape" || ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === "a")) {
      event.preventDefault(); event.stopPropagation();
      if (event.key === "Escape") this.cancel();
    }
  };

  // 텍스트 막대와 효과 라벨에 서로 다른 더블 클릭 동작을 연결합니다.
  private doubleClick = (event: MouseEvent): void => {
    // 누르는 동안 포인터를 고정한 막대의 입력은 타임라인 전체로 전달되므로 실제로 눌린 요소를 다시 찾습니다.
    const target = event.target === this.root ? document.elementFromPoint(event.clientX, event.clientY) : event.target;
    if (!(target instanceof Element) || !this.state) return;
    const span = target.closest<HTMLElement>(".v-span[data-effect='true']");
    const effect = this.state.effects.find(item => item.id === span?.dataset.id);
    if (effect && effectKind(effect) === "Text") this.actions.textEffect(effect.id);
    const row = target.closest<HTMLElement>(".v-header")?.closest<HTMLElement>(".v-track-effect");
    const id = row?.dataset.trackId;
    if (id) {
      if (this.collapsed.has(id)) this.collapsed.delete(id); else this.collapsed.add(id);
      row.classList.toggle("v-collapsed-effect", this.collapsed.has(id));
    }
  };

  // 앱 내부 영상·트랙 드래그만 브라우저 MIME으로 받습니다.
  private dragOver = (event: DragEvent): void => {
    if (event.dataTransfer?.types.some(type => type === "application/x-ezshot-video" || type === "application/x-ezshot-track")) event.preventDefault();
  };

  // 드롭한 영상의 시간·트랙과 라벨 이동 순서를 기존 편집 명령에 전달합니다.
  private drop = (event: DragEvent): void => {
    const asset = event.dataTransfer?.getData("application/x-ezshot-video");
    const track = event.dataTransfer?.getData("application/x-ezshot-track");
    if (!asset && !track) return;
    event.preventDefault();
    const target = this.targetAt(event.clientX, event.clientY);
    if (asset) this.actions.insertAsset(asset, target);
    else if (track && this.state) {
      const index = target.layerIndex ?? this.state.layerOrder.indexOf(target.trackId ?? "");
      if (index >= 0) void this.actions.run("reorder", { id: track, index: Math.min(index, this.state.layerOrder.length - 1) });
    }
  };

  // 타임라인에 묶인 관찰과 입력을 해제합니다.
  dispose(): void {
    if (this.drag) this.finishDrag(this.drag, false);
    this.observer.disconnect();
    this.root.removeEventListener("pointerdown", this.down);
    this.root.removeEventListener("pointermove", this.move);
    this.root.removeEventListener("pointerup", this.up);
    this.root.removeEventListener("pointercancel", this.cancel);
    this.root.removeEventListener("lostpointercapture", this.lostCapture);
    this.root.removeEventListener("keydown", this.keys);
    this.root.removeEventListener("dblclick", this.doubleClick);
    this.root.removeEventListener("dragover", this.dragOver);
    this.root.removeEventListener("drop", this.drop);
    this.root.removeEventListener("wheel", this.wheel);
    this.zoom = undefined;
    this.waveforms.clear();
  }
}
