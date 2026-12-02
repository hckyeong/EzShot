using EzShot.NativeBridge;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class NativeWmaAudioTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "EzShotWmaTests", Guid.NewGuid().ToString("N"));

    // 두 압축 블록에 48 kHz 모노 신호를 담은 고정 블록 WMA v2 표본입니다.
    private const string Encoded = """
        MCaydY5mzxGm2QCqAGLObO4BAAAAAAAABQAAAAECodyrjEepzxGO5ADADCBTZWgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAANAG
        AAAAAAAAAIA+1d6xnQEBAAAAAAAAABD+5QEAAAAAUPgMAAAAAAAcDAAAAAAAAAIAAACwBAAAsAQAAAB9AAC1A79fLqnPEY7j
        AMAMIFNlLgAAAAAAAAAR0tOruqnPEY7mAMAMIFNlBgAAAAAAQKTQ0gfj0hGX8ACgyV6oUGQAAAAAAAAAAQAoAFcATQAvAEUA
        bgBjAG8AZABpAG4AZwBTAGUAdAB0AGkAbgBnAHMAAAAAABwATABhAHYAZgA2ADIALgAxADIALgAxADAAMgAAAJEH3Le3qc8R
        juYAwAwgU2VyAAAAAAAAAECeafhNW88RqP0AgF9cRCtQzcO/j2HPEYuyAKoAtOIgAAAAAAAAAAAcAAAACAAAAAEAAAAAAGEB
        AQCAuwAAoA8AAKoAEAAKAAAAAAABAAAAAAABqgCqAAEAAEBS0YYdMdARo6QAoMkDSPZkAAAAAAAAAEFS0YYdMdARo6QAoMkD
        SPYBAAAAAgAXAFcAaQBuAGQAbwB3AHMAIABNAGUAZABpAGEAIABBAHUAZABpAG8AIABWADgAAAAAAAIAYQE2JrJ1jmbPEabZ
        AKoAYs5s4gQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAQAAAAAAAAABAYIAABFdLAMAAAAAKwCCAQEAAAAACKoAAAAcDAAAqgDY
        /0AAAAb9vm+b/z/O87z/P87zvPW+t5by35yzknJ5fy6jTUnL6dlo41O8xpxqSeUxy5U5gSt2ElgegAJYVgAKWN8ACljegApY
        VwAKj7XlRpiSn16cZmlJ2WjvllGlvzlb7zlBb+dKAlZ2lEo2trY2Y23Fi1x6YtddNNdXaP1c573Oe9znvc4vDi8AkAkAkAkA
        kAkAkAkAkAkAkAkAmrq6urq/QE5OTk5OTgECAAAAAAiqAAAARwwAAKoA2v9AAAAE9LtFG0sWsABLHiAAUDGQD6BOTk5OTk5O
        Tk5OTk5OTk5OTk5OTk5OTk5OTk5OTk5OTk5OTk5OTk5OTk5OTk5OTk5OTk5OTk5OTk5OTk5OTk5OTk5OTk5OTk5OTk5OTk5O
        Tk5OTk5OTk5OTk5OTk5OTk5OTk5OTk5OTk5OTk5OTk5OTk5OTk5OTk5OTk5OTk5OTk5OTk5OTk5OTk5OTk5OTk5OTk4AAAAA
        AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
        AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
        AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
        AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
        AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
        AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
        AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
        AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
        AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
        AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
        AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
        AAAAAAAAAAAAAAAAAAAAAA==
        """;

    // 오디오 압축 블록이 각각 0개와 1개인 WMA v2 원본입니다.
    private const string Empty = """
        MCaydY5mzxGm2QCqAGLObO4BAAAAAAAABQAAAAECodyrjEepzxGO5ADADCBTZWgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAACAC
        AAAAAAAAAIA+1d6xnQEAAAAAAAAAAMAF2QEAAAAAAAAAAAAAAAAcDAAAAAAAAAIAAACwBAAAsAQAAAB9AAC1A79fLqnPEY7j
        AMAMIFNlLgAAAAAAAAAR0tOruqnPEY7mAMAMIFNlBgAAAAAAQKTQ0gfj0hGX8ACgyV6oUGQAAAAAAAAAAQAoAFcATQAvAEUA
        bgBjAG8AZABpAG4AZwBTAGUAdAB0AGkAbgBnAHMAAAAAABwATABhAHYAZgA2ADIALgAxADIALgAxADAAMgAAAJEH3Le3qc8R
        juYAwAwgU2VyAAAAAAAAAECeafhNW88RqP0AgF9cRCtQzcO/j2HPEYuyAKoAtOIgAAAAAAAAAAAcAAAACAAAAAEAAAAAAGEB
        AQCAuwAAoA8AAKoAEAAKAAAAAAABAAAAAAABqgCqAAEAAEBS0YYdMdARo6QAoMkDSPZkAAAAAAAAAEFS0YYdMdARo6QAoMkD
        SPYBAAAAAgAXAFcAaQBuAGQAbwB3AHMAIABNAGUAZABpAGEAIABBAHUAZABpAG8AIABWADgAAAAAAAIAYQE2JrJ1jmbPEabZ
        AKoAYs5sMgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAABAQ==
        """;
    private const string OneBlock = """
        MCaydY5mzxGm2QCqAGLObO4BAAAAAAAABQAAAAECodyrjEepzxGO5ADADCBTZWgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAPwC
        AAAAAAAAAIA+1d6xnQEBAAAAAAAAANAs2QEAAAAAECcAAAAAAAAcDAAAAAAAAAIAAADcAAAA3AAAAAB9AAC1A79fLqnPEY7j
        AMAMIFNlLgAAAAAAAAAR0tOruqnPEY7mAMAMIFNlBgAAAAAAQKTQ0gfj0hGX8ACgyV6oUGQAAAAAAAAAAQAoAFcATQAvAEUA
        bgBjAG8AZABpAG4AZwBTAGUAdAB0AGkAbgBnAHMAAAAAABwATABhAHYAZgA2ADIALgAxADIALgAxADAAMgAAAJEH3Le3qc8R
        juYAwAwgU2VyAAAAAAAAAECeafhNW88RqP0AgF9cRCtQzcO/j2HPEYuyAKoAtOIgAAAAAAAAAAAcAAAACAAAAAEAAAAAAGEB
        AQCAuwAAoA8AAKoAEAAKAAAAAAABAAAAAAABqgCqAAEAAEBS0YYdMdARo6QAoMkDSPZkAAAAAAAAAEFS0YYdMdARo6QAoMkD
        SPYBAAAAAgAXAFcAaQBuAGQAbwB3AHMAIABNAGUAZABpAGEAIABBAHUAZABpAG8AIABWADgAAAAAAAIAYQE2JrJ1jmbPEabZ
        AKoAYs5sDgEAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAQAAAAAAAAABAYIAAAldFAAAAAAAAIEBAQAAAAAIqgAAABwMAACqANv/
        QAAADy85FGlvtSt9y8oPL86TsNqdnEnYenZCdhTeb+XtOX8bUiUalnajSgeXb+cjfLf8/zlvN+t9QFvJWcrZOTHOXScj1vhb
        3LmfOc3+rfaKDjnWKdtqUbG1txNmNt0bHtrmw4xi4nAYE6B5cCQCauo1dWQCQCa79u/buXB5AJAJAJAurq6sgE1dXUi6uo1d
        XV1dWQCQCaurq6ur8mrq6uv6urq69E5OAAAAAAAAAAAAAAAAAAAAAAAAAAA=
        """;

    // 압축 블록이 없거나 첫 해독 지연을 채우는 경우 범위를 0으로 확정합니다.
    [Theory]
    [InlineData(Empty)]
    [InlineData(OneBlock)]
    public async Task ZeroLengthRemainAtEnd(string encoded)
    {
        Directory.CreateDirectory(_folder);
        var path = Path.Combine(_folder, "출력 없는 원본.wma");
        await File.WriteAllBytesAsync(path, Convert.FromBase64String(encoded));

        using var reader = await NativeAudioReader.OpenAsync(path);
        var output = new float[31];
        Assert.Equal(new NativeAudioBlock(0, 0), await reader.ReadAsync(output));
        Assert.Equal(new NativeAudioBlock(0, 0), await reader.ReadAsync(output, 502));
        Assert.Equal(new NativeAudioBlock(0, 0), await reader.ReadAsync(output, 0));
    }

    // 마지막 겹침 표본의 파형, 반복 끝 경계, 탐색 및 취소 뒤 읽기를 확인합니다.
    [Fact]
    public async Task OverlapPreservesAudioAndSeekAfterEnd()
    {
        Directory.CreateDirectory(_folder);
        var path = Path.Combine(_folder, "끝 겹침.wma");
        await File.WriteAllBytesAsync(path, Convert.FromBase64String(Encoded));

        using (var reader = await NativeAudioReader.OpenAsync(path))
        {
            const int frames = 2048;
            const int tail = 17;
            Assert.Equal(48000u, reader.Info.SampleRate);
            Assert.Equal(1u, reader.Info.Channels);

            var all = new float[frames + 10];
            Assert.Equal(new NativeAudioBlock(0, frames), await reader.ReadAsync(all));
            Assert.InRange(all[0], 0.09835f, 0.09855f);
            Assert.InRange(all[256], -0.70322f, -0.70301f);
            Assert.InRange(all[frames - tail], -0.00583f, -0.00561f);
            Assert.Equal(new NativeAudioBlock(frames, 0), await reader.ReadAsync(all));
            Assert.Equal(new NativeAudioBlock(frames, 0), await reader.ReadAsync(all, frames + 99));

            var selection = new float[33];
            foreach (var start in new[] { frames - tail, frames - tail, 0, frames - tail })
            {
                var count = Math.Min(frames - start, selection.Length);
                Assert.Equal(new NativeAudioBlock(start, count), await reader.ReadAsync(selection, start));
                Assert.Equal(all.AsSpan(start, count).ToArray(), selection.AsSpan(0, count).ToArray());
            }

            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => reader.ReadAsync(selection, 0, canceled.Token));
            Assert.Equal(new NativeAudioBlock(0, selection.Length), await reader.ReadAsync(selection, 0));
            Assert.Equal(all.AsSpan(0, selection.Length).ToArray(), selection);
        }

        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True(exclusive.Length > 0);
    }

    // 검사에서 생성한 고유 폴더를 정리합니다.
    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }
}