export type Rect = { x: number; y: number; width: number; height: number };
export type Display = { deviceName: string; bounds: Rect; isPrimary: boolean; label: string };
export type Gesture = { ctrl: boolean; shift: boolean; alt: boolean; win: boolean; key: string };
export type HotkeyAction =
  | "showMainWindowHotkey" | "directCaptureHotkey" | "regionCaptureHotkey" | "fullscreenCaptureHotkey"
  | "monitorCaptureHotkey" | "unitRegionCaptureHotkey" | "areaRecordingHotkey" | "unitRegionRecordingHotkey"
  | "monitorRecordingHotkey" | "captureHistoryHotkey";
export type Settings = Record<HotkeyAction, Gesture> & {
  recordingFrameRate: number; recordingQualityProfile: number;
  includeSystemAudio: boolean; startWithWindows: boolean;
};
export type SavedCapture = { id: string; path: string; captureMode: string; capturedAt: string; width: number; height: number };
export type RecordingStatus = { state: string; message: string; assetId?: string; path?: string };
export type ViewKind = "main" | "image" | "video" | "selection" | "recording";
export type WindowInitialization = {
  kind: ViewKind;
  payload: unknown;
};
