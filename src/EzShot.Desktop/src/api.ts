import { invoke } from "@tauri-apps/api/core";
import { getCurrentWebview } from "@tauri-apps/api/webview";
import { listen } from "@tauri-apps/api/event";

export type FileFilter = { name: string; extensions: string[] };
export type FileDrag = { type: "enter" | "over" | "drop" | "leave"; paths?: string[]; position?: { x: number; y: number } };
export type EditorKind = "image" | "video";

export type DesktopApi = {
  call<T>(method: string, args?: unknown): Promise<T>;
  sharedVideoFrame?(request: number, at: number, playing: boolean): Promise<"shared" | "empty" | "fallback">;
  bytes(method: string, args?: unknown): Promise<ArrayBuffer>;
  openFiles(filters: FileFilter[], multiple?: boolean): Promise<string[]>;
  saveFile(filters: FileFilter[], defaultName?: string, defaultDirectory?: string): Promise<string | null>;
  pickFolder(): Promise<string | null>;
  onFileDrop(handler: (paths: string[], position?: { x: number; y: number }) => void): Promise<() => void>;
  onFileDrag(handler: (event: FileDrag) => void): Promise<() => void>;
  openEditor(kind: EditorKind, payload: unknown): Promise<void>;
  openSettings(): Promise<void>;
  closeEditor(): Promise<void>;
};

export type EditorContext = {
  api: DesktopApi;
  initial: unknown;
  onOpen(handler: (payload: unknown) => void | Promise<void>): Promise<() => void>;
};

// 문자열 메타데이터와 프레임 바이트의 경계를 구분하는 로컬 호출입니다.
export const api: DesktopApi = {
  call: <T>(method: string, args: unknown = {}) => invoke<T>("backend", { method, args }),
  sharedVideoFrame: (request, at, playing) => invoke("video_preview_frame", { request, at, playing }),
  bytes: (method, args = {}) => invoke<ArrayBuffer>("backend_binary", { method, args }),
  openFiles: (filters, multiple = false) => invoke<string[]>("open_files", { filters, multiple }),
  saveFile: (filters, defaultName, defaultDirectory) => invoke<string | null>("save_file", { filters, defaultName, defaultDirectory }),
  pickFolder: () => invoke<string | null>("pick_folder"),
  onFileDrop: (handler) => getCurrentWebview().onDragDropEvent(({ payload }) => {
    if (payload.type === "drop") handler(payload.paths, { x: payload.position.x / devicePixelRatio, y: payload.position.y / devicePixelRatio });
  }),
  // 들어오기·이동·나가기를 전달하여 내부 캡처 배치 미리보기를 유지합니다.
  onFileDrag: (handler) => getCurrentWebview().onDragDropEvent(({ payload }) => {
    handler({ type: payload.type, ...("paths" in payload ? { paths: payload.paths } : {}),
      ...("position" in payload ? { position: { x: payload.position.x / devicePixelRatio, y: payload.position.y / devicePixelRatio } } : {}) });
  }),
  openEditor: (kind, payload) => invoke<void>("open_editor", { kind, payload }),
  openSettings: () => invoke<void>("open_settings"),
  closeEditor: () => invoke<void>("close_editor"),
};

// 사진과 영상 저장 창이 같은 지역 날짜·시·분 기본 파일명을 제안합니다.
export function dateFileName(extension: string, at = new Date()): string {
  const [month, day, hour, minute] = [at.getMonth() + 1, at.getDate(), at.getHours(), at.getMinutes()]
    .map(value => String(value).padStart(2, "0"));
  return `${at.getFullYear()}-${month}-${day}_${hour}-${minute}.${extension}`;
}

// 이미 열린 편집기에서 다시 받은 파일 요청을 구독합니다.
export function createEditorContext(initial: unknown): EditorContext {
  return {
    api, initial,
    onOpen: async (handler) => listen<unknown>("ezshot:editor-open", ({ payload }) => { void handler(payload); }),
  };
}
