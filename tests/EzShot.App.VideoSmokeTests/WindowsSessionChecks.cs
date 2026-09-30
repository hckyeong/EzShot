using System.Reflection;
using EzShot.App.Views;
using EzShot.Infrastructure.VideoEditing;
using EzShot.Infrastructure.VideoLibrary;
using Microsoft.UI.Xaml.Controls;

internal sealed partial class VideoSmokeApplication
{
    // 새 프로세스의 빈 보관소에서 실제 편집창 초기 배치와 빈 목록을 확인한다.
    private static async Task EmptyWorkspaceAsync()
    {
        var window = await OpenAsync();
        try
        {
            Check(Get<ListView>(window, "VideoList").Items.Count == 0 && Editor(window).Project.Clips.Count == 0, "빈 보관소의 편집 상태가 다릅니다.");
            Record("새 프로세스의 빈 편집창", new { assets = 0, clips = 0 });
        }
        finally { await CloseAsync(window); }
    }

    // 실제 부팅 기록의 안정성과 격리된 작업의 유지·만료 후 편집창 초기 상태를 확인한다.
    private static async Task WindowsSessionAsync()
    {
        Program.Stage = "Windows 부팅 기록 읽기";
        var type = typeof(EzShot.App.App).Assembly.GetType("EzShot.App.Services.WindowsBootSession", true)!;
        var method = type.GetMethod("ReadIdentity", BindingFlags.NonPublic | BindingFlags.Static)!;
        var identity = (string)method.Invoke(null, null)!;
        Check(identity.StartsWith("kernel-boot:") && identity == (string)method.Invoke(null, null)!, "부팅 기록을 안정적으로 읽지 못했습니다.");
        Record("실제 Windows 부팅 기록 확인", new { identity });

        var libraryRoot = Path.Combine(Program.Workspace, "MediaLibrary");
        var projectStore = new VideoProjectStore(Path.Combine(Program.Workspace, "current-project.json"));
        var previous = (await projectStore.LoadAsync())!;
        Check(previous.Clips.Count > 0, "세션 시험에 사용할 편집 내용이 없습니다.");
        var library = new VideoLibraryStore(libraryRoot);
        await library.LoadAsync();
        var count = library.Assets.Count;
        var originals = library.Assets.Select(asset => asset.VideoPath).ToArray();
        var recordings = Path.Combine(Program.Workspace, "TemporaryRecordings");
        await new WindowsSessionWorkspace(Program.Workspace, recordings, library).InitializeAsync(identity);
        await new WindowsSessionWorkspace(Program.Workspace, recordings, new VideoLibraryStore(libraryRoot)).InitializeAsync(identity);
        var restored = await OpenAsync();
        try
        {
            Check(Get<ListView>(restored, "VideoList").Items.Count == count && Editor(restored).Project.Clips.Count == previous.Clips.Count,
                "같은 Windows 세션에서 목록 또는 편집이 유실됐습니다.");
            Record("같은 부팅에서 목록·편집 유지", new { assets = count, clips = previous.Clips.Count });
        }
        finally { await CloseAsync(restored); }

        // 실제 Windows는 재시작하지 않고 격리된 보관소에만 새 부팅 식별자를 전달한다.
        await new WindowsSessionWorkspace(Program.Workspace, recordings, new VideoLibraryStore(libraryRoot)).InitializeAsync(identity + ":test-next-boot");
        var empty = await OpenAsync();
        try
        {
            Check(Get<ListView>(empty, "VideoList").Items.Count == 0 && Editor(empty).Project.Clips.Count == 0,
                "새 부팅 뒤 이전 목록 또는 편집 내용이 복원됐습니다.");
            Check(originals.All(path => !File.Exists(path)), "시험용 관리 원본이 남았습니다.");
            Check(File.Exists(Path.Combine(Program.Samples, "capture.mkv")), "시험 입력 원본이 삭제됐습니다.");
            Record("부팅 변경 주입 후 빈 편집창·입력 원본 보존", new { assets = 0, clips = 0 });
        }
        finally { await CloseAsync(empty); }
    }
}
