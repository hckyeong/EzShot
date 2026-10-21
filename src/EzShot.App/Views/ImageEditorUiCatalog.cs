namespace EzShot.App.Views;

// 화면에 표시할 도구 이름과 공통 속성 표시 여부를 정의합니다.
public sealed record ImageEditorUiToolDefinition(
    string Id, string Title, string GroupId, bool IsPinned, string Description,
    bool ShowColor, bool ShowThickness, bool ShowFontSize);

// 도구 메뉴에 표시할 그룹 이름을 정의합니다.
public sealed record ImageEditorUiGroupDefinition(string Id, string Title);

// 편집 구현이나 지원 능력과 별개로 화면에 표시할 도구 목록만 정의합니다.
public static class ImageEditorUiCatalog
{
    public static IReadOnlyList<ImageEditorUiGroupDefinition> Groups { get; } =
        Array.AsReadOnly(new ImageEditorUiGroupDefinition[]
        {
            new("PixelSelection", "영역 선택"),
            new("Drawing", "그리기"),
            new("Annotation", "주석·삽입"),
            new("Emphasis", "강조·가리기"),
            new("Transform", "변형"),
            new("Effects", "배경·효과")
        });

    public static IReadOnlyList<ImageEditorUiToolDefinition> Tools { get; } =
        Array.AsReadOnly(new ImageEditorUiToolDefinition[]
        {
            new("Select", "선택", "Drawing", true, "편집할 항목을 선택합니다.", false, false, false),
            new("MarqueeSelection", "사각형 선택", "PixelSelection", false, "영역 선택 → Delete 삭제 · Ctrl+C 복사 · Ctrl+V 붙여넣기 · Ctrl+T 변형 · Esc 취소", false, false, false),
            new("LassoSelection", "올가미 선택", "PixelSelection", false, "자유롭게 영역 선택 → Delete 삭제 · Ctrl+C 복사 · Ctrl+V 붙여넣기 · Ctrl+T 변형 · Esc 취소", false, false, false),
            new("Pen", "펜", "Drawing", false, "자유롭게 선을 그립니다.", true, true, false),
            new("Rectangle", "사각형", "Drawing", false, "사각형을 그립니다.", true, true, false),
            new("Ellipse", "원형", "Drawing", false, "원이나 타원을 그립니다.", true, true, false),
            new("Line", "직선", "Drawing", false, "두 지점을 잇는 직선을 그립니다.", true, true, false),
            new("Arrow", "화살표", "Drawing", false, "화살표로 위치나 방향을 표시합니다.", true, true, false),
            new("Text", "텍스트", "Annotation", false, "글자를 추가합니다.", true, false, true),
            new("SpeechBalloon", "말풍선", "Annotation", false, "말풍선에 설명을 넣습니다.", true, false, true),
            new("Step", "번호", "Annotation", false, "번호로 순서를 표시합니다.", true, false, true),
            new("Image", "이미지", "Annotation", false, "다른 이미지를 삽입합니다.", false, false, false),
            new("Emoji", "이모지", "Annotation", false, "이모지를 추가합니다.", false, false, false),
            new("Cursor", "커서", "Annotation", false, "마우스 커서 모양을 추가합니다.", false, false, false),
            new("Highlight", "영역 강조", "Emphasis", false, "색으로 중요한 영역을 강조합니다.", true, false, false),
            new("SmartEraser", "스마트 지우개", "Emphasis", false, "주변 배경에 맞춰 불필요한 부분을 지웁니다.", false, false, false),
            new("Blur", "흐림", "Emphasis", false, "선택한 부분을 흐리게 만듭니다.", false, false, false),
            new("Pixelate", "모자이크", "Emphasis", false, "선택한 부분을 모자이크로 가립니다.", false, false, false),
            new("Magnify", "확대", "Emphasis", false, "선택한 부분을 크게 보여 줍니다.", false, false, false),
            new("Spotlight", "주변 어둡게", "Emphasis", false, "주변을 어둡게 해 선택한 영역을 강조합니다.", false, false, false),
            new("Crop", "자르기", "Transform", false, "필요한 영역만 남깁니다.", false, false, false),
            new("CutOut", "중간 구간 제거", "Transform", false, "중간 구간을 제거하고 남은 부분을 이어 붙입니다.", false, false, false),
            new("Rotate", "회전", "Transform", false, "이미지를 회전합니다.", false, false, false),
            new("Flip", "뒤집기", "Transform", false, "이미지의 좌우나 상하를 뒤집습니다.", false, false, false),
            new("Resize", "크기 조절", "Transform", false, "이미지의 너비와 높이를 바꿉니다.", false, false, false),
            new("CanvasSize", "캔버스 크기", "Transform", false, "이미지가 놓이는 캔버스 크기를 바꿉니다.", false, false, false),
            new("AutoCrop", "자동 자르기", "Transform", false, "이미지 가장자리의 불필요한 여백을 자릅니다.", false, false, false),
            new("Background", "배경", "Effects", false, "이미지 뒤에 배경을 추가합니다.", false, false, false),
            new("BucketFill", "채우기", "Effects", false, "클릭한 곳의 비슷한 색 채우기 · Alt+클릭 색상 추출 · G 채우기 도구 · Esc 선택 모드", false, false, false),
            new("Padding", "여백", "Effects", false, "이미지 둘레에 여백을 더합니다.", false, false, false),
            new("RoundedCorners", "둥근 모서리", "Effects", false, "이미지 모서리를 둥글게 만듭니다.", false, false, false),
            new("Shadow", "그림자", "Effects", false, "이미지에 그림자를 더합니다.", false, false, false),
            new("Effects", "효과 목록", "Effects", false, "이미지에 적용할 효과를 살펴봅니다.", false, false, false)
        });

    // 대소문자를 구분하는 식별자로 화면 도구를 찾습니다.
    public static ImageEditorUiToolDefinition? FindTool(string? id) =>
        Tools.FirstOrDefault(tool => string.Equals(tool.Id, id, StringComparison.Ordinal));

    // 오른쪽 패널에서 적용하는 효과만 분류하고 캔버스를 클릭하는 페인트통은 제외합니다.
    public static bool IsEffectTool(string? id) =>
        id != "BucketFill" && string.Equals(FindTool(id)?.GroupId, "Effects", StringComparison.Ordinal);

    // 선택 도구의 중복 표시를 제외한 그룹 메뉴 목록을 반환합니다.
    public static IReadOnlyList<ImageEditorUiToolDefinition> GetToolsForGroup(string groupId) =>
        Array.AsReadOnly(Tools.Where(tool =>
            string.Equals(tool.GroupId, groupId, StringComparison.Ordinal) &&
            !string.Equals(tool.Id, "Select", StringComparison.Ordinal)).ToArray());
}
