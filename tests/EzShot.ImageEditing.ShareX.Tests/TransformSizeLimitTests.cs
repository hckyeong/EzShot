using EzShot.ImageEditing.ShareX;
using ShareX.ImageEditor.Core.ImageEffects.Filters;
using ShareX.ImageEditor.Core.ImageEffects.Manipulations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Tests;

public sealed class TransformSizeLimitTests
{
    // 거대한 UI 확대 요청은 새 이미지나 이력 생성 전에 거부됩니다.
    [Theory]
    [InlineData("Resize")]
    [InlineData("CanvasSize")]
    public void OversizedCommandIsRejectedWithoutChangingSource(string command)
    {
        using var session = CreateSession();
        session.SetOption(command + ".width", 32768);
        session.SetOption(command + ".height", 32768);
        var source = session.Core.SourceImage;
        long revision = session.Revision;
        Assert.Throws<ArgumentOutOfRangeException>(() => session.Execute(command));
        Assert.Same(source, session.Core.SourceImage);
        Assert.Equal(revision, session.Revision);
        Assert.False(session.CanUndo);
        Assert.False(session.HasChanges);
    }

    // 종횡비 유지의 실제 원본 계산 결과를 검증해 요청 너비·높이 곱만 검사하는 누락을 방지합니다.
    [Fact]
    public void AspectRatioExpansionUsesUpstreamTargetSize()
    {
        var effect = new ResizeImageEffect { Width = 32768, Height = 1, MaintainAspectRatio = true };
        Assert.Throws<ArgumentOutOfRangeException>(() => ShareXEditorSession.ValidateEffectTargetSize(effect, 64, 48));
        effect.MaintainAspectRatio = false;
        ShareXEditorSession.ValidateEffectTargetSize(effect, 64, 48);
    }

    // 여백 경계값은 실제 비트맵 할당 없이 원본 캔버스 치수 공식으로 확인합니다.
    [Fact]
    public void PaddingLimitUsesAllFourSides()
    {
        var effect = new ResizeCanvasImageEffect { Top = 5, Right = 5, Bottom = 5, Left = 5 };
        ShareXEditorSession.ValidateEffectTargetSize(effect, 7990, 7990);
        effect.Right = 6;
        Assert.Throws<ArgumentOutOfRangeException>(() => ShareXEditorSession.ValidateEffectTargetSize(effect, 7990, 7990));
    }

    // 그림자의 양쪽 흐림 여유와 음수 오프셋도 원본 확장 공식으로 제한합니다.
    [Fact]
    public void ShadowLimitIncludesBlurAndSignedOffsets()
    {
        var effect = new ShadowImageEffect { Size = 5, OffsetX = 0, OffsetY = 0, AutoResize = true };
        ShareXEditorSession.ValidateEffectTargetSize(effect, 7990, 7990);
        effect.OffsetX = -1;
        Assert.Throws<ArgumentOutOfRangeException>(() => ShareXEditorSession.ValidateEffectTargetSize(effect, 7990, 7990));
        effect.AutoResize = false;
        ShareXEditorSession.ValidateEffectTargetSize(effect, 7990, 7990);
    }

    // 동일한 원본 확대 효과를 효과 API로 호출해도 스냅샷·확대 할당 전에 거부합니다.
    [Fact]
    public async Task OversizedEffectIsRejectedBeforeProcessing()
    {
        using var session = CreateSession();
        var effect = new ResizeImageEffect { Width = 32768, Height = 32768 };
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => session.PreviewEffectAsync(effect, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => session.ApplyEffectAsync(effect, CancellationToken.None));
        Assert.False(session.CanUndo);
        Assert.Equal(64, session.Width);
    }

    // 큰 메모리를 사용하지 않고 검사할 작은 원본 세션을 생성합니다.
    private static ShareXEditorSession CreateSession()
    {
        using var bitmap = new SKBitmap(64, 48);
        bitmap.Erase(SKColors.White);
        using var image = SKImage.FromBitmap(bitmap);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        return new ShareXEditorSession(png.ToArray());
    }
}
