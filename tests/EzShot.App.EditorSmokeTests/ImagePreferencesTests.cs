using EzShot.App.Views;
using EzShot.Core.Settings;
using EzShot.ImageEditing.ShareX;
using Microsoft.UI.Xaml.Controls;

internal sealed partial class SmokeApplication
{
    // 설정 저장기와 별개로 실제 숫자·폰트·색상 컨트롤 및 엔진 기본값 연결을 검사한다.
    private static async Task ImagePreferencesRestore(ImageEditorWindow window, ShareXEditorSession session)
    {
        await Step(window, session, "저장 기본값 적용", () =>
        {
            var p = EditorPreferences.Normalize(new()
            {
                ImageNumbers = new() { ["fontSize"] = 37, ["thickness"] = 8, ["Blur.strength"] = 23 },
                ImageChoices = new() { ["Text.fontFamily"] = "Noto Sans KR", ["Text.alignment"] = "가운데", ["Text.text"] = "저장 제외" },
                ImageColors = new() { ["color"] = "#FF123456" }
            });
            Invoke(window, "ApplyImagePreferences", p);
            Invoke(window, "ApplyCommonOptions");
            Check(((NumberBox)Field(window, "TextSizeNumberBox")!).Value == 37 &&
                ((NumberBox)Field(window, "ThicknessNumberBox")!).Value == 8, "공통 숫자 기본값이 복원되지 않았습니다.");
            Invoke(window, "SelectEditorUiTool", "Text");
            Check(Convert.ToDouble(session.GetOption("fontSize")) == 37 && Convert.ToString(session.GetOption("Text.alignment")) == "가운데",
                "텍스트 도구에 저장 기본값이 전달되지 않았습니다.");
            Check(string.IsNullOrEmpty(Convert.ToString(session.GetOption("Text.text"))), "텍스트 내용이 사용자 기본값으로 복원됐습니다.");
        });
    }
}
