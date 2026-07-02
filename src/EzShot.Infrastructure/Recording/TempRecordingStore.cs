namespace EzShot.Infrastructure.Recording;

public sealed class TempRecordingStore
{
    private readonly string _directory;
    private readonly string _directoryPrefix;

    public TempRecordingStore(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new ArgumentException("임시 녹화 파일 폴더 경로는 비어 있을 수 없습니다.", nameof(directory));
        }

        _directory = Path.GetFullPath(directory);
        _directoryPrefix = EnsureTrailingSeparator(_directory);

        Directory.CreateDirectory(_directory);
    }

    public string CreateRawVideoPath()
    {
        var path = Path.Combine(_directory, $"{Guid.NewGuid():N}.raw");
        DeleteIfExists(path);

        return path;
    }

    public string CreateEncodedVideoPath()
    {
        var path = Path.Combine(_directory, $"{Guid.NewGuid():N}.capture.mkv");
        DeleteIfExists(path);

        return path;
    }

    public string CreatePreviewVideoPath()
    {
        var path = Path.Combine(_directory, $"{Guid.NewGuid():N}.preview.mp4");
        DeleteIfExists(path);

        return path;
    }

    public void DeleteIfExists(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("삭제할 임시 녹화 파일 경로는 비어 있을 수 없습니다.", nameof(path));
        }

        var fullPath = Path.GetFullPath(path);
        if (!fullPath.StartsWith(_directoryPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("임시 녹화 파일 폴더 밖의 파일은 삭제할 수 없습니다.", nameof(path));
        }

        if (File.Exists(fullPath))
        {
            File.Delete(fullPath);
        }
    }

    private static string EnsureTrailingSeparator(string path)
    {
        if (path.EndsWith(Path.DirectorySeparatorChar) || path.EndsWith(Path.AltDirectorySeparatorChar))
        {
            return path;
        }

        return path + Path.DirectorySeparatorChar;
    }
}
