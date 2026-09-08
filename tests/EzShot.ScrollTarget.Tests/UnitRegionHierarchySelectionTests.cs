using EzShot.App.Services;
using EzShot.Core.Capture;
using Windows.Graphics;

namespace EzShot.ScrollTarget.Tests;

public sealed class UnitRegionHierarchySelectionTests
{
    // 패널 내부의 작은 버튼으로 이동해도 루트 대신 같은 패널과 입력 좌표를 선택합니다.
    [Fact]
    public void Moving_From_Panel_To_Small_Button_Preserves_Panel_Bounds()
    {
        var hierarchy = new Hierarchy();
        var panelPoint = new PointInt32(200, 300);
        var buttonPoint = new PointInt32(75, 125);
        var panel = hierarchy.Select(2, panelPoint)!;
        var button = hierarchy.Select(3, buttonPoint)!;
        Assert.Equal((nint)2, panel.WindowHandle);
        Assert.Equal(panel.WindowHandle, button.WindowHandle);
        Assert.Equal(panel.Candidate.Bounds, button.Candidate.Bounds);
        Assert.Equal(buttonPoint, button.InputPoint);
        Assert.Equal((nint)1, button.RootWindowHandle);
        Assert.Equal(UnitRegionSource.Fallback, button.Candidate.Source);
    }

    // 작은 컨트롤이 여러 단계 중첩돼도 가장 가까운 큰 패널에서 탐색을 끝냅니다.
    [Fact]
    public void Nested_Small_Controls_Choose_The_Nearest_Eligible_Parent()
    {
        var hierarchy = new Hierarchy();
        hierarchy.Bounds[4] = new ScreenRect(72, 122, 10, 10);
        hierarchy.Parents[4] = 3;
        Assert.Equal((nint)2, hierarchy.Select(4, new PointInt32(75, 125))!.WindowHandle);
        Assert.DoesNotContain((nint)1, hierarchy.Lookups);
    }

    // 서로 다른 큰 패널로 이동하면 이전 후보에 고정되지 않고 새 패널을 선택합니다.
    [Fact]
    public void Moving_To_A_Sibling_Panel_Selects_That_Panel()
    {
        var hierarchy = new Hierarchy();
        hierarchy.Bounds[5] = new ScreenRect(700, 100, 500, 700);
        hierarchy.Bounds[6] = new ScreenRect(720, 120, 30, 20);
        hierarchy.Parents[5] = 1;
        hierarchy.Parents[6] = 5;
        Assert.Equal((nint)2, hierarchy.Select(3, new PointInt32(75, 125))!.WindowHandle);
        Assert.Equal((nint)5, hierarchy.Select(6, new PointInt32(725, 125))!.WindowHandle);
    }

    // 기존 최소 크기 경계를 유지하고 작은 직접 후보만 부모 패널로 올립니다.
    [Theory]
    [InlineData(95, 48, 2)]
    [InlineData(96, 47, 2)]
    [InlineData(96, 48, 3)]
    public void Minimum_Size_Thresholds_Are_Preserved(int width, int height, int selected)
    {
        var hierarchy = new Hierarchy();
        hierarchy.Bounds[3] = new ScreenRect(70, 120, width, height);
        Assert.Equal((nint)selected, hierarchy.Select(3, new PointInt32(75, 125))!.WindowHandle);
    }

    // 숨김·무효·영역 밖 등 후보 생성이 거부된 부모는 건너뛰고 유효한 루트를 사용합니다.
    [Fact]
    public void Rejected_Parent_Falls_Back_To_Valid_Root()
    {
        var hierarchy = new Hierarchy();
        hierarchy.Rejected.Add(2);
        Assert.Equal((nint)1, hierarchy.Select(3, new PointInt32(75, 125))!.WindowHandle);
    }

    // 탐색 중 부모가 사라져도 기존 루트 대체와 결과 신원을 유지합니다.
    [Fact]
    public void Disappearing_Parent_Uses_The_Original_Root()
    {
        var hierarchy = new Hierarchy();
        hierarchy.Parents[3] = 0;
        Assert.Equal((nint)1, hierarchy.Select(3, new PointInt32(75, 125))!.WindowHandle);
    }

    // 잘못된 부모 순환에도 무한 반복하지 않고 유효한 루트로 종료합니다.
    [Fact]
    public void Cyclic_Parent_Data_Terminates_Without_Repeated_Lookups()
    {
        var hierarchy = new Hierarchy();
        hierarchy.Bounds[4] = new ScreenRect(72, 122, 10, 10);
        hierarchy.Parents[3] = 4;
        hierarchy.Parents[4] = 3;
        Assert.Equal((nint)1, hierarchy.Select(3, new PointInt32(75, 125))!.WindowHandle);
        Assert.Equal(new nint[] { 3, 4, 1 }, hierarchy.Lookups);
    }

    // 자체 창 등 전체 계층의 후보 생성이 거부되면 선택 결과를 만들지 않습니다.
    [Fact]
    public void Entirely_Rejected_Hierarchy_Returns_No_Target()
    {
        var hierarchy = new Hierarchy();
        hierarchy.Rejected.UnionWith([1, 2, 3]);
        Assert.Null(hierarchy.Select(3, new PointInt32(75, 125)));
    }

    // 작은 최상위 창의 기존 호환 동작은 부모 탐색을 추가해도 유지합니다.
    [Fact]
    public void Small_Root_Remains_Selectable()
    {
        var hierarchy = new Hierarchy();
        hierarchy.Bounds[1] = new ScreenRect(0, 0, 80, 40);
        Assert.Equal((nint)1, hierarchy.Select(1, new PointInt32(10, 10))!.WindowHandle);
        Assert.Single(hierarchy.Lookups);
    }

    private sealed class Hierarchy
    {
        public readonly Dictionary<nint, ScreenRect> Bounds = new()
        {
            [1] = new(0, 0, 1280, 900),
            [2] = new(50, 100, 600, 700),
            [3] = new(70, 120, 80, 20)
        };
        public readonly Dictionary<nint, nint> Parents = new() { [3] = 2, [2] = 1 };
        public readonly HashSet<nint> Rejected = [];
        public readonly List<nint> Lookups = [];

        // 운영 알고리즘에 창 조회 결과만 공급하여 화면 없이 후보 계층 선택을 실행합니다.
        public UnitRegionSelectionResult? Select(nint window, PointInt32 point)
        {
            return UnitRegionDetectionService.SelectFromWindowHierarchy(window, 1,
                current => Parents.GetValueOrDefault(current),
                (current, source) =>
                {
                    Lookups.Add(current);
                    if (Rejected.Contains(current) || !Bounds.TryGetValue(current, out var bounds)) return null;
                    return new UnitRegionSelectionResult(new UnitRegionCandidate(bounds, source, null),
                        current, 1, 100, 100, point);
                });
        }
    }
}
