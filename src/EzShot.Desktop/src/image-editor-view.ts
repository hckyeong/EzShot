import { buttonMarkup as button, iconMarkup } from "./editor-icons";
import { shortcutLabel, shortcutTitle } from "./shortcuts";

// 창의 틀은 열 때 만들어 단추 설명이 단축키 표와 항상 같은 키를 보이게 합니다.
export function imageEditorView(): string {
  const key = (id: string, text?: string): string => shortcutTitle("image", id, text);
  return `
<div class="ie-root eu">
  <header class="ie-command">
    ${button('data-action="blank"', "빈 캔버스", { title: `${key("blank", "2000 × 1500 빈 캔버스")} · 편집 전 첫 붙여넣기는 이미지 크기에 맞춥니다` })}
    ${button('data-action="reset"', "초기화", { title: "모든 편집을 지우고 처음 이미지로 돌아갑니다. 실행 취소로 되돌릴 수 있습니다" })}
    <i class="eu-divider"></i>
    ${button('data-action="undo"', "실행 취소", { icon: "undo", iconOnly: true, title: key("undo") })}
    ${button('data-action="redo"', "다시 실행", { icon: "redo", iconOnly: true, title: key("redo") })}
    <i class="eu-space"></i>
    <button type="button" data-action="drawer" class="eu-button ie-narrow" aria-expanded="false">${iconMarkup("list")}<span>캡처 <b data-role="count">0</b></span></button>
    ${button('data-action="original" aria-pressed="false"', "원본 보기", { icon: "eye", title: "처음 이미지와 편집 결과를 번갈아 봅니다" })}
    ${button('data-action="help"', "단축키 목록", { icon: "keyboard", iconOnly: true, title: key("help") })}
    <i class="eu-divider"></i>
    ${button('data-action="copyAll"', "복사", { icon: "copy", css: "eu-filled", title: key("copyAll") })}
    ${button('data-action="save"', "저장", { icon: "save", css: "eu-primary", title: key("save") })}
  </header>
  <div class="eu-tools" role="toolbar" aria-label="이미지 편집 도구" aria-orientation="vertical"></div>
  <div class="ie-options" role="group" aria-label="도구 속성"></div>
  <section class="ie-work" aria-label="이미지">
    <div class="ie-scroll" tabindex="0" aria-label="이미지 캔버스">
      <div class="ie-scroll-content">
        <div class="ie-surface">
          <div class="ie-bitmap"></div>
          <div class="ie-expansion"></div>
          <textarea class="ie-inline" aria-label="주석 텍스트 편집" rows="1" hidden></textarea>
        </div>
      </div>
    </div>
    <span class="ie-placeholder">${shortcutLabel("image", "paste")}로 이미지를 붙여넣거나 캡처를 선택하세요.</span>
    <canvas class="ie-overlay" aria-hidden="true"></canvas>
    <div class="ie-object" role="toolbar" aria-label="선택한 항목" hidden>
      ${button('data-action="duplicate"', "복제", { icon: "copy", title: key("duplicate") })}
      ${button('data-action="delete"', "삭제", { icon: "trash", css: "eu-danger", title: key("delete", "선택한 항목 삭제") })}
      <i class="eu-divider"></i>
      ${button('data-action="forward"', "앞으로", { icon: "up", iconOnly: true, title: key("forward") })}
      ${button('data-action="backward"', "뒤로", { icon: "down", iconOnly: true, title: key("backward") })}
      ${button('data-action="order" aria-haspopup="menu" aria-expanded="false"', "순서 더 보기", { icon: "more", iconOnly: true, title: "맨 앞으로 · 맨 뒤로" })}
    </div>
  </section>
  <aside class="ie-side" aria-label="최근 캡처와 효과">
    <div class="eu-tabs" role="tablist" aria-label="오른쪽 패널">
      <button type="button" role="tab" data-tab="history" aria-controls="ie-panel-history">최근 캡처 <span data-role="count">0</span></button>
      <button type="button" role="tab" data-tab="effects" aria-controls="ie-panel-effects">효과</button>
      <i class="eu-space"></i>
      ${button('data-action="captures" aria-haspopup="menu" aria-expanded="false"', "캡처 목록 메뉴", { icon: "more", iconOnly: true })}
      ${button('data-action="drawer.close"', "오른쪽 패널 닫기", { icon: "close", iconOnly: true, css: "ie-narrow" })}
    </div>
    <div id="ie-panel-history" class="ie-history" role="tabpanel" aria-label="최근 캡처">
      <div class="ie-history-list eu-scroll" role="list" aria-label="최근 캡처 목록" tabindex="-1"></div>
      <div class="ie-picked" role="group" aria-label="고른 캡처" hidden>
        <span class="ie-picked-count" role="status"></span>
        ${button('data-action="list.clear"', "고르기 해제", { icon: "close", iconOnly: true, title: key("cancel", "고르기 해제") })}
        <div>
          ${button('data-action="list.copy"', "복사", { css: "eu-filled", title: key("list.copy") })}
          ${button('data-action="list.save"', "저장", { css: "eu-filled", title: key("list.save") })}
          ${button('data-action="list.delete"', "삭제", { css: "eu-filled eu-danger", title: key("list.delete") })}
        </div>
      </div>
    </div>
    <div id="ie-panel-effects" class="ie-effects" role="tabpanel" aria-label="효과" hidden>
      <div class="ie-effect-kinds" role="radiogroup" aria-label="효과와 배경"></div>
      <div class="ie-effect-browser">
        <label class="ie-search">${iconMarkup("search", 16)}<input type="search" placeholder="효과 검색" aria-label="효과 검색"></label>
        <div class="ie-chips" role="radiogroup" aria-label="효과 분류"></div>
        <div class="ie-effect-list eu-scroll" role="list" aria-label="효과 목록"></div>
      </div>
      <section class="ie-effect-settings" aria-label="효과 설정" hidden>
        <header>${button('data-action="effect.list"', "효과 목록으로", { icon: "caret", iconOnly: true, css: "ie-effect-back" })}<strong></strong><p></p></header>
        <div class="ie-effect-properties eu-scroll"></div>
        <div class="ie-effect-actions">
          ${button('data-action="effect.close"', "취소", { css: "eu-filled", title: key("cancel", "적용하지 않고 닫기") })}
          ${button('data-action="effect.apply"', "적용", { css: "eu-primary" })}
        </div>
      </section>
    </div>
  </aside>
  <footer class="ie-footer">
    <span class="ie-info"></span>
    <span class="ie-status eu-status" role="status"></span>
    <span class="ie-zoom" role="group" aria-label="이미지 배율">
      ${button('data-action="zoomOut"', "축소", { icon: "minus", iconOnly: true, title: key("zoomOut") })}
      <output aria-label="이미지 배율">—</output>
      ${button('data-action="zoomIn"', "확대", { icon: "plus", iconOnly: true, title: `${key("zoomIn")} · ${shortcutLabel("image", "zoom.wheel")}` })}
      ${button('data-action="fit" aria-pressed="false"', "화면 맞춤", { title: key("fit") })}
      ${button('data-action="actual" aria-pressed="false"', "100%", { title: key("actual") })}
    </span>
  </footer>
  <dialog class="eu-dialog ie-dialog">
    <form method="dialog">
      <h2></h2>
      <p></p>
      <div class="ie-dialog-buttons">${button('data-action="dialog.close"', "취소", { css: "eu-filled" })}<button value="confirm"></button></div>
    </form>
  </dialog>
  <dialog class="eu-dialog ie-color-dialog" aria-label="색상 선택">
    <form method="dialog">
      <h2>색상</h2>
      <label><span>색</span><input type="color" aria-label="색"></label>
      <label><span>불투명도</span><input type="range" min="0" max="100" step="1" aria-label="불투명도"><output></output></label>
      <div class="ie-dialog-buttons">
        ${button('data-action="color.sample"', "이미지에서 찍기", { icon: "dropper" })}<i class="eu-space"></i>
        ${button('data-action="dialog.close"', "취소", { css: "eu-filled" })}<button class="eu-button eu-primary" value="confirm">확인</button>
      </div>
    </form>
  </dialog>
</div>`;
}
