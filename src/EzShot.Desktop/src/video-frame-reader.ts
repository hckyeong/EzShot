import type { DesktopApi } from "./api";

export type PreviewFrame = { bytes: ArrayBuffer; release(): void };
type SharedEvent = { getBuffer(): ArrayBuffer; additionalData?: { kind?: string; request?: number } };
type SharedView = {
  addEventListener(name: "sharedbufferreceived", listener: (event: SharedEvent) => void): void;
  removeEventListener(name: "sharedbufferreceived", listener: (event: SharedEvent) => void): void;
  releaseBuffer(buffer: ArrayBuffer): void;
};
type Pending = { resolve(frame: PreviewFrame): void; reject(error: Error): void; timer: number; frame?: PreviewFrame };
let sequence = 0;

// 일반 ArrayBuffer와 빈 프레임은 별도로 해제할 네이티브 매핑이 없습니다.
function releaseCopiedFrame(): void {}

// 공유 프레임은 현재 편집기 요청에만 연결하고 화면 제출·취소·닫기에서 즉시 해제합니다.
export class VideoFrameReader {
  private readonly view?: SharedView;
  private readonly pending = new Map<number, Pending>();
  private readonly active = new Set<ArrayBuffer>();
  private disposed = false;
  private supported = true;

  // 지원되는 Windows WebView에서만 읽기 전용 프레임 이벤트를 연결합니다.
  constructor(private readonly api: DesktopApi) {
    this.view = (window as Window & { chrome?: { webview?: SharedView } }).chrome?.webview;
    this.view?.addEventListener("sharedbufferreceived", this.receive);
  }

  // 알 수 없거나 취소된 요청의 늦은 공유 메모리도 남기지 않습니다.
  private receive = (event: SharedEvent): void => {
    if (event.additionalData?.kind !== "ezshot-preview-frame") return;
    const bytes = event.getBuffer(), entry = this.pending.get(event.additionalData.request ?? 0);
    if (!entry || this.disposed || entry.frame) { this.view?.releaseBuffer(bytes); return; }
    this.active.add(bytes);
    // 같은 프레임의 중복 해제와 닫기 이후 반환은 멱등적으로 처리합니다.
    const release = () => { if (this.active.delete(bytes)) this.view?.releaseBuffer(bytes); };
    entry.frame = { bytes, release };
    entry.resolve(entry.frame);
  };

  // 명령 완료와 공유 이벤트의 도착 순서에 관계없이 하나의 프레임 수명을 반환합니다.
  async read(at: number, playing: boolean): Promise<PreviewFrame> {
    if (this.disposed) throw new Error("미리보기 창이 닫혔습니다.");
    if (!this.view || !this.api.sharedVideoFrame || !this.supported) return this.fallback(at, playing);
    const id = ++sequence;
    let entry!: Pending;
    const incoming = new Promise<PreviewFrame>((resolve, reject) => {
      entry = { resolve, reject, timer: window.setTimeout(() => reject(new Error("공유 미리보기 프레임 응답 시간이 초과됐습니다.")), 30000) };
      this.pending.set(id, entry);
    });
    // 명령보다 먼저 창이 닫혀도 대기 프레임의 거절이 처리되지 않은 오류로 남지 않습니다.
    void incoming.catch(() => undefined);
    try {
      const command = this.api.sharedVideoFrame(id, at, playing);
      const result = await Promise.race([command, incoming.then(() => command)]);
      if (this.disposed) throw new Error("미리보기 창이 닫혔습니다.");
      if (result === "fallback") { this.supported = false; return await this.fallback(at, playing); }
      if (result === "empty") return { bytes: new ArrayBuffer(0), release: releaseCopiedFrame };
      return await incoming;
    } catch (error) {
      entry.frame?.release();
      throw error;
    } finally {
      clearTimeout(entry.timer);
      this.pending.delete(id);
    }
  }

  // 공유 버퍼 API가 없는 런타임은 기존 이진 프레임 계약을 유지합니다.
  private async fallback(at: number, playing: boolean): Promise<PreviewFrame> {
    const bytes = await this.api.bytes("video.frame", { at, playing });
    if (this.disposed) throw new Error("미리보기 창이 닫혔습니다.");
    return { bytes, release: releaseCopiedFrame };
  }

  // 편집기 종료 시 모든 매핑과 이벤트 구독 및 대기 요청을 정리합니다.
  dispose(): void {
    if (this.disposed) return;
    this.disposed = true;
    for (const entry of this.pending.values()) { clearTimeout(entry.timer); entry.reject(new Error("미리보기 창이 닫혔습니다.")); }
    this.pending.clear();
    for (const bytes of this.active) this.view?.releaseBuffer(bytes);
    this.active.clear();
    this.view?.removeEventListener("sharedbufferreceived", this.receive);
  }
}
