namespace EzShot.Core.Tests;

public sealed class ScaffoldSmokeTests
{
    [Fact]
    public void TestProject_Loads_Core_Project_Reference()
    {
        var coreAssemblyPath = Path.Combine(AppContext.BaseDirectory, "EzShot.Core.dll");

        Assert.True(File.Exists(coreAssemblyPath), "EzShot.Core 프로젝트 참조 출력물이 테스트 실행 경로에 있어야 합니다.");
    }
}
