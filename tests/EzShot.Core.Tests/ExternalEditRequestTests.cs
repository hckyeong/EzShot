using System.Text.Json;
using EzShot.Core.Activation;

namespace EzShot.Core.Tests;

public sealed class ExternalEditRequestTests : IDisposable
{
    private readonly string _folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "EzShot-activation-" + Guid.NewGuid());

    // 사용자 파일과 분리된 시험 파일을 준비합니다.
    public ExternalEditRequestTests() => Directory.CreateDirectory(_folder);

    // 한글과 공백이 있는 절대경로를 정확히 보존합니다.
    [Theory]
    [InlineData(".png")]
    [InlineData(".JPG")]
    [InlineData(".jpeg")]
    [InlineData(".bmp")]
    [InlineData(".webp")]
    [InlineData(".mp4")]
    public void ParsesSupportedFile(string extension)
    {
        var path = CreateFile("한글 파일" + extension);
        Assert.True(ExternalEditRequest.TryParseArguments(new[] { "--edit-file", path }, out var request, out var error));
        Assert.Null(error);
        Assert.Equal(path, request!.Path);
        Assert.NotEqual(Guid.Empty, request.RequestId);
    }

    // 빈 인수는 기존 일반 시작으로 유지합니다.
    [Fact]
    public void EmptyArgumentsRemainNormalLaunch()
    {
        Assert.True(ExternalEditRequest.TryParseArguments(Array.Empty<string>(), out var request, out _));
        Assert.Null(request);
    }

    // 누락되거나 추가된 인수와 상대경로를 거부합니다.
    [Theory]
    [InlineData("--edit-file")]
    [InlineData("--edit-file", "relative.png")]
    [InlineData("--unknown", "C:\\file.png")]
    [InlineData("--edit-file", "C:\\file.png", "C:\\other.png")]
    public void RejectsInvalidArguments(params string[] args) =>
        Assert.False(ExternalEditRequest.TryParseArguments(args, out _, out _));

    // 실제 폴더와 미지원 확장자는 파일 편집 요청으로 받지 않습니다.
    [Fact]
    public void RejectsDirectoryAndUnsupportedFile()
    {
        Assert.False(ExternalEditRequest.TryParseArguments(new[] { "--edit-file", _folder }, out _, out _));
        Assert.False(ExternalEditRequest.TryParseArguments(new[] { "--edit-file", CreateFile("a.gif") }, out _, out _));
    }

    // 잘못된 JSON과 미지원 버전은 예외 없이 명시적으로 거부합니다.
    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    public void InvalidJsonDoesNotEscape(string json) => Assert.False(ExternalEditProtocol.Parse(json, out _).IsAccepted);

    // 직렬화된 요청은 식별자와 경로를 보존합니다.
    [Fact]
    public void ProtocolRoundTripAndVersionRejection()
    {
        var request = NewRequest();
        Assert.True(ExternalEditProtocol.Parse(JsonSerializer.Serialize(request), out var actual).IsAccepted);
        Assert.Equal(request, actual);
        Assert.Equal("unsupported", ExternalEditProtocol.Parse(JsonSerializer.Serialize(request with { Version = 9 }), out _).Status);
    }

    // 끝나지 않거나 제한을 초과하는 메시지와 취소된 읽기를 차단합니다.
    [Fact]
    public async Task EnforcesFramingAndSize()
    {
        Assert.Equal("SHOW", await ExternalEditProtocol.ReadLineAsync(new StringReader("SHOW\r\n"), default));
        await Assert.ThrowsAsync<EndOfStreamException>(() => ExternalEditProtocol.ReadLineAsync(new StringReader("SHOW"), default));
        await Assert.ThrowsAsync<InvalidDataException>(() => ExternalEditProtocol.ReadLineAsync(new StringReader(new string('a', ExternalEditProtocol.MaximumMessageCharacters + 1) + "\n"), default));
    }

    // 초기화 지연과 실행 중 추가 요청에도 순차 실행 및 용량 제한을 유지합니다.
    [Fact]
    public void QueueWaitsAndRunsSequentially()
    {
        var queue = new ExternalEditQueue(2);
        var first = NewRequest();
        var second = NewRequest();
        Assert.True(queue.Enqueue(first).IsAccepted);
        Assert.True(queue.Enqueue(second).IsAccepted);
        Assert.False(queue.TryDequeue(out _));
        queue.IsReady = true;
        Assert.True(queue.TryDequeue(out var actual));
        Assert.Equal(first, actual);
        Assert.False(queue.TryDequeue(out _));
        Assert.Equal("queue-full", queue.Enqueue(NewRequest()).Status);
        queue.Complete(first);
        Assert.True(queue.TryDequeue(out actual));
        Assert.Equal(second, actual);
    }

    // 접수와 완료 이후 재전송은 중복 실행하지 않으며 충돌 식별자는 거부합니다.
    [Fact]
    public void QueueDeduplicatesBeforeAndAfterCompletion()
    {
        var queue = new ExternalEditQueue(1) { IsReady = true };
        var request = NewRequest();
        Assert.True(queue.Enqueue(request).IsAccepted);
        Assert.True(queue.Enqueue(request).IsAccepted);
        Assert.Equal("invalid", queue.Enqueue(request with { Path = CreateFile("other.png") }).Status);
        Assert.True(queue.TryDequeue(out _));
        queue.Complete(request);
        Assert.True(queue.Enqueue(request).IsAccepted);
        Assert.False(queue.TryDequeue(out _));
        queue.Close();
        Assert.Equal("unavailable", queue.Enqueue(NewRequest()).Status);
    }

    // 실제 로컬 파이프의 분할 전송과 잘못된 요청 이후 정상 접수를 확인합니다.
    [Fact]
    public async Task PipeRecoversAfterInvalidMessage()
    {
        var name = "EzShot.Tests." + Guid.NewGuid();
        using var server = new System.IO.Pipes.NamedPipeServerStream(name, System.IO.Pipes.PipeDirection.InOut,
            1, System.IO.Pipes.PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous | System.IO.Pipes.PipeOptions.CurrentUserOnly);
        using var client = new System.IO.Pipes.NamedPipeClientStream(".", name, System.IO.Pipes.PipeDirection.InOut,
            System.IO.Pipes.PipeOptions.Asynchronous | System.IO.Pipes.PipeOptions.CurrentUserOnly);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await Task.WhenAll(server.WaitForConnectionAsync(timeout.Token), client.ConnectAsync(timeout.Token));
        using var reader = new StreamReader(server);
        using var writer = new StreamWriter(client) { AutoFlush = true };
        var invalidReceive = ExternalEditProtocol.ReadLineAsync(reader, timeout.Token);
        await writer.WriteLineAsync("{".AsMemory(), timeout.Token);
        Assert.Equal("invalid", ExternalEditProtocol.Parse(await invalidReceive, out _).Status);
        var request = NewRequest();
        var json = JsonSerializer.Serialize(request);
        var receive = ExternalEditProtocol.ReadLineAsync(reader, timeout.Token);
        await writer.WriteAsync(json.AsMemory(0, json.Length / 2), timeout.Token);
        await writer.WriteLineAsync(json.AsMemory(json.Length / 2), timeout.Token);
        Assert.True(ExternalEditProtocol.Parse(await receive, out var actual).IsAccepted);
        Assert.Equal(request, actual);
    }

    // 연결만 하고 메시지를 보내지 않는 클라이언트는 제한 시간에 읽기를 취소합니다.
    [Fact]
    public async Task PipeReadHonorsTimeout()
    {
        var name = "EzShot.Tests." + Guid.NewGuid();
        using var server = new System.IO.Pipes.NamedPipeServerStream(name, System.IO.Pipes.PipeDirection.In,
            1, System.IO.Pipes.PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous);
        using var client = new System.IO.Pipes.NamedPipeClientStream(".", name, System.IO.Pipes.PipeDirection.Out,
            System.IO.Pipes.PipeOptions.Asynchronous);
        using var connectionTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await Task.WhenAll(server.WaitForConnectionAsync(connectionTimeout.Token), client.ConnectAsync(connectionTimeout.Token));
        using var reader = new StreamReader(server);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ExternalEditProtocol.ReadLineAsync(reader, timeout.Token));
    }
    // 각 요청은 실제 임시 파일과 고유 식별자를 사용합니다.
    private ExternalEditRequest NewRequest() => new(1, Guid.NewGuid(), "edit-file", CreateFile(Guid.NewGuid() + ".png"));

    // 테스트에서 경로 검사에 필요한 파일만 만듭니다.
    private string CreateFile(string name)
    {
        var path = System.IO.Path.Combine(_folder, name);
        File.WriteAllBytes(path, new byte[] { 0 });
        return path;
    }

    // 이 테스트가 만든 전용 폴더만 정리합니다.
    public void Dispose() => Directory.Delete(_folder, true);
}



