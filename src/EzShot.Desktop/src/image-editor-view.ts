// 기존 이미지 편집창의 제목·명령·캔버스·최근 캡처·출력 순서를 유지합니다.
export const imageEditorView = `
<div class="ie-root" tabindex="0">
  <div class="ie-tools" aria-label="이미지 편집 도구">
    <div class="ie-command">
      <div class="ie-row">
        <button type="button" data-action="blank" title="2000 × 1500 빈 캔버스 · 편집 전 첫 붙여넣기는 이미지 크기에 맞추고 편집 후에는 이미지를 추가합니다">빈 캔버스</button>
        <button type="button" data-action="reset">초기화</button>
        <button type="button" data-action="undo">실행 취소</button>
        <button type="button" data-action="redo">다시 실행</button>
      </div>
      <button type="button" data-action="original" aria-pressed="false" title="원본과 편집 결과를 번갈아 확인합니다">원본 보기</button>
    </div>
    <div class="ie-groups ie-row" aria-label="도구 그룹"></div>
    <div class="ie-options ie-row" aria-label="도구 속성"></div>
  </div>
  <div class="ie-workspace">
    <section class="ie-work" aria-label="이미지">
      <div class="ie-info">선택된 이미지 없음</div>
      <div class="ie-preview">
        <div class="ie-preview-body">
          <div class="ie-scroll">
            <div class="ie-scroll-content">
              <div class="ie-surface" aria-label="이미지 캔버스">
                <div class="ie-bitmap"></div>
                <div class="ie-expansion"></div>
                <textarea class="ie-inline" aria-label="주석 텍스트 편집" rows="1" wrap="off" hidden></textarea>
              </div>
            </div>
            <span class="ie-placeholder">Ctrl+V로 이미지를 붙여넣거나 캡처를 선택하세요.</span>
          </div>
          <canvas class="ie-overlay" aria-hidden="true"></canvas>
        </div>
        <aside class="ie-effects" aria-label="효과 설정" hidden>
          <div class="ie-panel-title"><strong>효과</strong><button type="button" data-action="effect-close" aria-label="효과 설정 닫기">&#xE711;</button></div>
          <input class="ie-effect-search" type="search" placeholder="효과 검색" aria-label="효과 검색">
          <div class="ie-effect-list" role="listbox" aria-label="효과 목록"></div>
          <div class="ie-effect-properties"></div>
          <div class="ie-effect-actions"><button type="button" data-action="effect-close">취소</button><button type="button" data-action="effect-apply">적용</button></div>
        </aside>
      </div>
      <div class="ie-zoom ie-row">
        <button type="button" data-action="zoom-out" aria-label="이미지 축소" title="이미지 축소">&#xE71F;</button>
        <output aria-label="이미지 배율">—</output>
        <button type="button" data-action="zoom-in" aria-label="이미지 확대" title="이미지 확대">&#xE71E;</button>
        <button type="button" data-action="fit" aria-label="이미지를 화면에 맞추기">화면 맞춤</button>
      </div>
    </section>
    <aside class="ie-history" aria-label="최근 캡처">
      <strong>최근 캡처</strong>
      <div class="ie-history-list" role="listbox" aria-label="최근 캡처 목록" aria-multiselectable="true" tabindex="0"></div>
      <div class="ie-history-actions">
        <div class="ie-history-count">0개 선택 · Ctrl 클릭 / Shift 범위 선택</div>
        <div class="ie-history-note">캔버스로 드래그해 합성 · 창 밖으로 드래그해 저장 · Ctrl+C 복사 · Delete 삭제</div>
        <div class="ie-row"><button type="button" data-action="history-delete" disabled>선택 삭제</button><button type="button" data-action="history-save">모두 저장</button><button type="button" data-action="history-clear">모두 삭제</button></div>
      </div>
    </aside>
  </div>
  <footer class="ie-output">
    <div class="ie-status" role="status" aria-live="polite"></div>
    <button type="button" data-action="copy-all">복사</button>
    <button type="button" data-action="save">파일 저장</button>
    <button type="button" data-action="close">닫기</button>
  </footer>
  <dialog class="ie-dialog">
    <form method="dialog">
      <strong></strong>
      <p></p>
      <div class="ie-row"><button value="cancel">취소</button><button value="confirm">확인</button></div>
    </form>
  </dialog>
  <dialog class="ie-color-dialog" aria-label="색상 선택">
    <div class="ie-panel-title"><strong>색상</strong><button type="button" aria-label="색상 설정 닫기" data-action="color-close">&#xE711;</button></div>
    <label>색상 <input type="color"></label>
    <label>불투명도 (%) <input type="range" min="0" max="100" step="1"></label>
    <div class="ie-row"><button type="button" data-action="color-sample">스포이드</button><button type="button" data-action="color-apply">확인</button></div>
  </dialog>
</div>`;
