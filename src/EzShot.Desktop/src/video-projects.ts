import { icon } from "./editor-icons";
import { rovingFocus } from "./editor-ui";
import { node, shortClock, whenText } from "./video-types";
import type { VideoThumbnails } from "./video-thumbnails";

export type VideoProject = {
  id: string; savedAt: string; duration: number; clipCount: number; effectCount: number; width: number; height: number; thumbnailAssetId: string | null;
};

// 보관된 편집본을 장면과 저장 시각으로 보이고 지금 고른 편집본을 돌려줍니다.
export function videoProjectList(panel: HTMLElement, projects: readonly VideoProject[], thumbnails: VideoThumbnails, open: () => void): () => string | undefined {
  let chosen: string | undefined = projects[0]?.id;
  if (!projects.length) {
    panel.append(node("p", "v-hint", "열 수 있는 이전 편집본이 없습니다. 새 편집을 시작하면 지금 편집본이 여기에 남습니다."));
    return () => undefined;
  }
  const list = node("div", "v-projects eu-scroll");
  list.role = "listbox"; list.setAttribute("aria-label", "이전 편집본");
  // 고른 줄만 선택 상태와 탭 순서를 갖습니다.
  const pick = (id: string | undefined): void => {
    chosen = id;
    for (const row of list.children as HTMLCollectionOf<HTMLElement>) {
      row.setAttribute("aria-selected", String(row.dataset.id === id));
      row.tabIndex = row.dataset.id === id ? 0 : -1;
    }
  };
  for (const project of projects) {
    const row = node("button", "v-asset"), thumb = node("span", "v-thumb"), text = node("span", "v-asset-text");
    row.type = "button"; row.role = "option"; row.dataset.id = project.id;
    thumb.append(icon("film", 22), node("em", "", shortClock(project.duration, 0)));
    if (project.thumbnailAssetId) void thumbnails.load(project.thumbnailAssetId).then(url => {
      if (!url || !thumb.isConnected) return;
      const image = node("img");
      image.alt = ""; image.src = url;
      thumb.firstElementChild!.replaceWith(image);
    });
    text.append(node("strong", "", whenText(project.savedAt)),
      node("span", "", `영상 ${project.clipCount}개${project.effectCount ? ` · 효과 ${project.effectCount}개` : ""}`),
      node("span", "", `${project.width} × ${project.height}`));
    row.append(thumb, text);
    row.addEventListener("click", () => pick(project.id));
    row.addEventListener("dblclick", open);
    row.addEventListener("keydown", event => { if (event.key === "Enter") { event.preventDefault(); pick(project.id); open(); } });
    list.append(row);
  }
  pick(chosen);
  rovingFocus(list, "[role=option]", row => pick(row.dataset.id));
  panel.append(list, node("p", "v-hint", "Windows를 다시 시작하면 이전 편집본은 지워집니다."));
  return () => chosen;
}
