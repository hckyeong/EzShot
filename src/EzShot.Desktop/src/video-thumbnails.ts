import type { DesktopApi } from "./api";

const limit = 128;

// 원본마다 장면 한 장을 받아 영상 목록과 타임라인이 함께 씁니다.
export class VideoThumbnails {
  private readonly api: DesktopApi;
  private readonly urls = new Map<string, string>();
  private readonly waiting = new Map<string, Promise<string | undefined>>();
  private disposed = false;

  // 같은 창의 호스트 연결만 사용합니다.
  constructor(api: DesktopApi) { this.api = api; }

  // 이미 받은 장면만 바로 돌려줍니다.
  get(id: string): string | undefined { return this.urls.get(id); }

  // 같은 원본을 동시에 요청해도 호스트에는 한 번만 보냅니다. 장면을 만들 수 없으면 비워 둡니다.
  load(id: string): Promise<string | undefined> {
    const ready = this.urls.get(id);
    if (ready) return Promise.resolve(ready);
    let task = this.waiting.get(id);
    if (!task) {
      task = this.read(id).catch(() => undefined).finally(() => this.waiting.delete(id));
      this.waiting.set(id, task);
    }
    return task;
  }

  // 장면을 화면에서 쓸 주소로 바꾸고 오래된 것부터 놓아 줍니다.
  private async read(id: string): Promise<string | undefined> {
    const data = await this.api.bytes("video.thumbnail", { assetId: id });
    if (this.disposed || !data.byteLength) return undefined;
    const url = URL.createObjectURL(new Blob([data]));
    this.urls.set(id, url);
    if (this.urls.size > limit) {
      const [first, old] = this.urls.entries().next().value!;
      URL.revokeObjectURL(old); this.urls.delete(first);
    }
    return url;
  }

  // 창이 닫히면 만든 주소를 모두 놓아 줍니다.
  dispose(): void {
    this.disposed = true;
    for (const url of this.urls.values()) URL.revokeObjectURL(url);
    this.urls.clear();
  }
}
