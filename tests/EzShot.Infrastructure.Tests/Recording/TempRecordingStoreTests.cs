using EzShot.Infrastructure.Recording;

namespace EzShot.Infrastructure.Tests.Recording;

public sealed class TempRecordingStoreTests : IDisposable
{
    private readonly string _testDirectory;

    public TempRecordingStoreTests()
    {
        _testDirectory = Path.Combine(Path.GetTempPath(), "EzShot.Tests", Guid.NewGuid().ToString("N"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Constructor_Throws_When_Directory_Is_Blank(string? directory)
    {
        Assert.Throws<ArgumentException>(() => new TempRecordingStore(directory!));
    }

    [Fact]
    public void CreateRawVideoPath_Creates_Directory_And_Returns_Unique_Raw_Paths()
    {
        var directory = Path.Combine(_testDirectory, "recordings");
        var store = new TempRecordingStore(directory);

        var firstPath = store.CreateRawVideoPath();
        var secondPath = store.CreateRawVideoPath();

        Assert.True(Directory.Exists(directory));
        Assert.NotEqual(firstPath, secondPath);
        Assert.Equal(".raw", Path.GetExtension(firstPath));
        Assert.Equal(".raw", Path.GetExtension(secondPath));
        Assert.StartsWith(Path.GetFullPath(directory), firstPath, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(Path.GetFullPath(directory), secondPath, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CreatePreviewVideoPath_Creates_Directory_And_Returns_Unique_Preview_Paths()
    {
        var directory = Path.Combine(_testDirectory, "recordings");
        var store = new TempRecordingStore(directory);

        var firstPath = store.CreatePreviewVideoPath();
        var secondPath = store.CreatePreviewVideoPath();

        Assert.True(Directory.Exists(directory));
        Assert.NotEqual(firstPath, secondPath);
        Assert.Equal(".mp4", Path.GetExtension(firstPath));
        Assert.EndsWith(".preview.mp4", firstPath, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(".preview.mp4", secondPath, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(Path.GetFullPath(directory), firstPath, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(Path.GetFullPath(directory), secondPath, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CreateEncodedVideoPath_Creates_Directory_And_Returns_Unique_Mkv_Paths()
    {
        var directory = Path.Combine(_testDirectory, "recordings");
        var store = new TempRecordingStore(directory);

        var firstPath = store.CreateEncodedVideoPath();
        var secondPath = store.CreateEncodedVideoPath();

        Assert.True(Directory.Exists(directory));
        Assert.NotEqual(firstPath, secondPath);
        Assert.Equal(".mkv", Path.GetExtension(firstPath));
        Assert.EndsWith(".capture.mkv", firstPath, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(".capture.mkv", secondPath, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(Path.GetFullPath(directory), firstPath, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(Path.GetFullPath(directory), secondPath, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DeleteIfExists_Deletes_Existing_File_And_Ignores_Missing_File()
    {
        var store = new TempRecordingStore(_testDirectory);
        var path = store.CreateRawVideoPath();
        File.WriteAllText(path, "temporary raw video");

        store.DeleteIfExists(path);
        store.DeleteIfExists(path);

        Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void DeleteIfExists_Throws_When_Path_Is_Blank(string? path)
    {
        var store = new TempRecordingStore(_testDirectory);

        Assert.Throws<ArgumentException>(() => store.DeleteIfExists(path!));
    }

    [Fact]
    public void DeleteIfExists_Throws_When_Path_Is_Outside_Temp_Directory()
    {
        var store = new TempRecordingStore(_testDirectory);
        var outsidePath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.raw");

        Assert.Throws<ArgumentException>(() => store.DeleteIfExists(outsidePath));
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, recursive: true);
        }
    }
}
