using System.Text;
using System.Text.Json;

namespace EzShot.Infrastructure.Recording;

public sealed class FfmpegRecordingDiagnosticsStore
{
    private const int MaximumEntries = 10;
    private const int MaximumStderrTailLength = 2000;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _path;

    public FfmpegRecordingDiagnosticsStore(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("진단 기록 경로는 비어 있을 수 없습니다.", nameof(path));
        }

        _path = path;
    }

    public async Task<IReadOnlyList<FfmpegRecordingDiagnostics>> ReadAsync(
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_path))
        {
            return [];
        }

        await using var stream = File.OpenRead(_path);
        var entries = await JsonSerializer.DeserializeAsync<List<FfmpegRecordingDiagnostics>>(
            stream,
            JsonOptions,
            cancellationToken).ConfigureAwait(false);

        return entries ?? [];
    }

    public async Task AddAsync(
        FfmpegRecordingDiagnostics diagnostics,
        CancellationToken cancellationToken = default)
    {
        var parent = Path.GetDirectoryName(_path);
        if (!string.IsNullOrWhiteSpace(parent))
        {
            Directory.CreateDirectory(parent);
        }

        var entries = (await ReadAsync(cancellationToken).ConfigureAwait(false)).ToList();
        entries.Add(diagnostics with
        {
            StderrTail = TruncateTail(MaskSensitivePaths(diagnostics.StderrTail))
        });

        entries = entries
            .OrderBy(entry => entry.CreatedAtUtc)
            .TakeLast(MaximumEntries)
            .ToList();

        await using var stream = File.Create(_path);
        await JsonSerializer.SerializeAsync(stream, entries, JsonOptions, cancellationToken)
            .ConfigureAwait(false);
    }

    private static string TruncateTail(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return value.Length <= MaximumStderrTailLength
            ? value
            : value[^MaximumStderrTailLength..];
    }

    private static string MaskSensitivePaths(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var masked = value;
        foreach (var replacement in GetSensitivePathReplacements())
        {
            masked = ReplaceOrdinalIgnoreCase(masked, replacement.Path, replacement.Token);
        }

        return masked;
    }

    private static IEnumerable<(string Path, string Token)> GetSensitivePathReplacements()
    {
        var roots = new (string Path, string Token)[]
        {
            (Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "<LOCALAPPDATA>"),
            (Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "<APPDATA>"),
            (Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), "<TEMP>"),
            (Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "<USERPROFILE>")
        };

        return roots
            .Where(root => !string.IsNullOrWhiteSpace(root.Path))
            .SelectMany(root => GetPathVariants(root.Path).Select(path => (path, root.Token)))
            .DistinctBy(root => root.path, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(root => root.path.Length)
            .Select(root => (root.path, root.Token));
    }

    private static IEnumerable<string> GetPathVariants(string path)
    {
        yield return path;

        var slashPath = path.Replace(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!string.Equals(slashPath, path, StringComparison.Ordinal))
        {
            yield return slashPath;
        }

        var backslashPath = path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
        if (!string.Equals(backslashPath, path, StringComparison.Ordinal))
        {
            yield return backslashPath;
        }
    }

    private static string ReplaceOrdinalIgnoreCase(string value, string search, string replacement)
    {
        if (string.IsNullOrEmpty(search))
        {
            return value;
        }

        var builder = new StringBuilder(value.Length);
        var startIndex = 0;

        while (true)
        {
            var index = value.IndexOf(search, startIndex, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
            {
                builder.Append(value, startIndex, value.Length - startIndex);
                return builder.ToString();
            }

            builder.Append(value, startIndex, index - startIndex);
            builder.Append(replacement);
            startIndex = index + search.Length;
        }
    }
}
