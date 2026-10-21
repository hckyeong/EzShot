using EzShot.App.Views;

namespace EzShot.Core.Tests.App;

public sealed class ImageEditorUiCatalogTests
{
    // 모든 화면 도구의 식별자와 그룹 참조가 유효하고 고유한지 검증합니다.
    [Fact]
    public void Catalog_Has_Unique_Tools_And_Valid_Groups()
    {
        Assert.Equal(33, ImageEditorUiCatalog.Tools.Count);
        Assert.Equal(33, ImageEditorUiCatalog.Tools.Select(tool => tool.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(new[] { "PixelSelection", "Drawing", "Annotation", "Emphasis", "Transform", "Effects" },
            ImageEditorUiCatalog.Groups.Select(group => group.Id));
        Assert.All(ImageEditorUiCatalog.Tools, tool =>
        {
            Assert.Contains(ImageEditorUiCatalog.Groups, group => group.Id == tool.GroupId);
            Assert.False(string.IsNullOrWhiteSpace(tool.Title));
            Assert.False(string.IsNullOrWhiteSpace(tool.Description));
        });
    }

    // 선택만 고정하고 나머지 도구를 각 분류의 한 위치에서 요청한 순서로 제공하는지 검증합니다.
    [Fact]
    public void Pinned_Tools_And_Group_Menus_Preserve_Expected_Entries()
    {
        Assert.Equal(new[] { "Select" },
            ImageEditorUiCatalog.Tools.Where(tool => tool.IsPinned).Select(tool => tool.Id));
        Assert.Equal(new[] { "Pen", "Rectangle", "Ellipse", "Line", "Arrow" },
            ImageEditorUiCatalog.GetToolsForGroup("Drawing").Select(tool => tool.Id));
        Assert.Equal("Text", ImageEditorUiCatalog.GetToolsForGroup("Annotation")[0].Id);
        var groupedTools = ImageEditorUiCatalog.Groups
            .SelectMany(group => ImageEditorUiCatalog.GetToolsForGroup(group.Id)).ToArray();
        Assert.Equal(32, groupedTools.Length);
        Assert.DoesNotContain(groupedTools, tool => tool.Id == "Select");
        Assert.Equal(ImageEditorUiCatalog.Tools.Where(tool => tool.Id != "Select"), groupedTools);
    }

    // 기존 시안의 스무 도구를 누락하지 않고 과거 편집기 이름을 배제하는지 검증합니다.
    [Fact]
    public void Original_Design_Tools_Are_Present_Without_Legacy_Names()
    {
        string[] originalIds =
        {
            "Select", "Rectangle", "Ellipse", "Line", "Arrow", "Pen", "Text", "SpeechBalloon",
            "Step", "Image", "Emoji", "Cursor", "Highlight", "SmartEraser", "Blur", "Pixelate",
            "Magnify", "Spotlight", "Crop", "CutOut"
        };
        Assert.All(originalIds, id => Assert.NotNull(ImageEditorUiCatalog.FindTool(id)));
        Assert.Null(ImageEditorUiCatalog.FindTool("Highlighter"));
        Assert.Null(ImageEditorUiCatalog.FindTool("StrokeEraser"));
        Assert.Null(ImageEditorUiCatalog.FindTool("PixelEraser"));
    }

    // 유효하지 않거나 대소문자가 다른 식별자를 도구나 그룹으로 해석하지 않는지 검증합니다.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("unknown")]
    [InlineData("rectangle")]
    [InlineData("effects")]
    [InlineData(" Effects ")]
    public void Invalid_Identifiers_Do_Not_Resolve(string? id)
    {
        Assert.Null(ImageEditorUiCatalog.FindTool(id));
        Assert.False(ImageEditorUiCatalog.IsEffectTool(id));
        Assert.Empty(ImageEditorUiCatalog.GetToolsForGroup(id!));
    }

    // 배경·효과 도구 다섯 개만 효과 속성 대상으로 분류하는지 검증합니다.
    [Fact]
    public void Effect_Classification_Contains_Only_The_Five_Effect_Tools()
    {
        Assert.Equal(new[] { "Background", "Padding", "RoundedCorners", "Shadow", "Effects" },
            ImageEditorUiCatalog.Tools.Where(tool => ImageEditorUiCatalog.IsEffectTool(tool.Id))
                .Select(tool => tool.Id));
    }

    // 공통 속성이 필요한 도구에만 색상과 두께 및 글자 크기를 표시하는지 검증합니다.
    [Fact]
    public void Common_Properties_Are_Offered_For_The_Appropriate_Tools()
    {
        Assert.Equal(new[] { "Pen", "Rectangle", "Ellipse", "Line", "Arrow", "Text", "SpeechBalloon", "Step", "Highlight" },
            ImageEditorUiCatalog.Tools.Where(tool => tool.ShowColor).Select(tool => tool.Id));
        Assert.Equal(new[] { "Pen", "Rectangle", "Ellipse", "Line", "Arrow" },
            ImageEditorUiCatalog.Tools.Where(tool => tool.ShowThickness).Select(tool => tool.Id));
        Assert.Equal(new[] { "Text", "SpeechBalloon", "Step" },
            ImageEditorUiCatalog.Tools.Where(tool => tool.ShowFontSize).Select(tool => tool.Id));
    }

    // 목록을 변경 가능한 인터페이스로 변환해도 원본과 그룹 결과를 수정할 수 없는지 검증합니다.
    [Fact]
    public void Exposed_Collections_Reject_Mutation()
    {
        var tools = Assert.IsAssignableFrom<IList<ImageEditorUiToolDefinition>>(ImageEditorUiCatalog.Tools);
        var groups = Assert.IsAssignableFrom<IList<ImageEditorUiGroupDefinition>>(ImageEditorUiCatalog.Groups);
        var drawing = Assert.IsAssignableFrom<IList<ImageEditorUiToolDefinition>>(
            ImageEditorUiCatalog.GetToolsForGroup("Drawing"));
        Assert.True(tools.IsReadOnly);
        Assert.True(groups.IsReadOnly);
        Assert.True(drawing.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => tools.Add(tools[0]));
        Assert.Throws<NotSupportedException>(() => groups[0] = groups[1]);
        Assert.Throws<NotSupportedException>(() => drawing.Clear());
        Assert.Equal(33, ImageEditorUiCatalog.Tools.Count);
        Assert.Equal(5, ImageEditorUiCatalog.GetToolsForGroup("Drawing").Count);
    }

    // 페인트통은 배경·효과 메뉴에 있지만 오른쪽 일괄 효과 패널을 열지 않습니다.
    [Fact]
    public void BucketFillIsAnInteractiveToolInEffectsMenu()
    {
        Assert.Contains(ImageEditorUiCatalog.GetToolsForGroup("Effects"), tool => tool.Id == "BucketFill");
        Assert.False(ImageEditorUiCatalog.IsEffectTool("BucketFill"));
    }
}
