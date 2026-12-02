using EzShot.App.Views;
using EzShot.ImageEditing.ShareX;
using ShareX.ImageEditor.Core.Annotations;

internal sealed partial class SmokeApplication
{
    // 숨김 사진 편집창에서 직선 확정·연속 입력·선택 해제·출력·이력을 검사합니다.
    private static async Task RasterizedLineDrawing(ImageEditorWindow window, ShareXEditorSession session)
    {
        byte[] first = [], both = [];
        await Step(window, session, "직선 확정", () =>
        {
            Invoke(window, "SelectEditorUiTool", "Line");
            session.PointerPressed(new(20, 40));
            session.PointerReleased(new(100, 40));
            Check(session.Core.SelectedAnnotation == null && session.Core.GetSelectionHandles().Count == 0,
                "직선 확정 후 선택 손잡이가 남았습니다.");
            Check(session.Core.Annotations.All(annotation => annotation is not LineAnnotation),
                "직선이 편집 가능한 객체로 남았습니다.");
            first = session.RenderPng();
        });
        await Step(window, session, "끝점에서 연속 그리기", () =>
        {
            session.PointerPressed(new(100, 40));
            session.PointerReleased(new(100, 85));
            Check(session.Core.Annotations.Count == 2 && session.ToolId == "Line", "직선 연속 입력이 기존 선을 수정했습니다.");
            Check((string?)Field(window, "_selectedUiToolId") == "Line", "직선 도구가 해제되었습니다.");
            both = session.RenderPng();
        });
        await Step(window, session, "실행 취소와 복원", () =>
        {
            session.Undo();
            Check(first.SequenceEqual(session.RenderPng()), "첫 번째 선으로 복원되지 않았습니다.");
            session.Redo();
            Check(both.SequenceEqual(session.RenderPng()), "두 번째 선이 복원되지 않았습니다.");
        });
        await Step(window, session, "선택 모드에서 픽셀 유지", () =>
        {
            Invoke(window, "SelectEditorUiTool", "Select");
            session.PointerPressed(new(60, 40));
            session.PointerReleased(new(80, 70));
            Check(session.Core.SelectedAnnotation == null && both.SequenceEqual(session.RenderPng()),
                "확정된 직선이 선택되거나 이동했습니다.");
        });
    }
}