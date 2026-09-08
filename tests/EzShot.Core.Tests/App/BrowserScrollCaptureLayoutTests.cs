namespace EzShot.Core.Tests.App;

public sealed class BrowserScrollCaptureLayoutTests
{
    [Fact]
    public void ScreenshotCaptureService_Normalizes_Bgra_Frames_And_Releases_Locked_Bitmap()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "ScreenshotCaptureService.cs"));

        Assert.Contains("public ScrollCaptureFrame DecodeScrollCaptureFrame", code);
        Assert.Contains("PixelFormat.Format32bppArgb", code);
        Assert.Contains("bitmap.LockBits", code);
        Assert.Contains("finally", code);
        Assert.Contains("bitmap.UnlockBits(bitmapData);", code);
        Assert.Contains("ScrollCaptureFrame.FromOwnedBgra32Pixels", code);
    }

    // 화면별 합성 경로에서도 메모리 상한·단일 프레임 해제·취소 가능한 PNG 저장을 유지합니다.
    [Fact]
    public void ScreenshotCaptureService_Stitches_One_Frame_At_A_Time_Within_Core_Limits()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "ScreenshotCaptureService.cs"));
        var method = ExtractMethod(code, "IReadOnlyList<int> bottomReservations,");

        Assert.Contains("ScrollCaptureLimits.CalculateOutputHeight", method);
        Assert.Contains("using var inputStream", method);
        Assert.Contains("using var sourceImage", method);
        Assert.Contains("CompositingMode.SourceCopy", method);
        Assert.Contains("ScrollCaptureFixedRegionPolicy.CreateStitchSegments", method);
        Assert.Contains("cancellationToken.ThrowIfCancellationRequested();", method);
        Assert.DoesNotContain("new List<Bitmap>", method);
        Assert.Contains("FileOptions.DeleteOnClose", code);
        Assert.Contains("SavePngWithCancellation(outputBitmap, temporaryStream, cancellationToken);", method);
        Assert.Contains("ReadPngBytes(", method);
        Assert.Contains("CancellationCheckingWriteStream", code);
    }

    // 앱 어댑터가 실제 수집기와 ShareX 누적 합성 및 최종 인코딩을 연결하는지 확인합니다.
    [Fact]
    public void BrowserScrollCaptureService_Connects_The_Tested_Runner_And_ShareX_Composer()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "BrowserScrollCaptureService.cs"));
        Assert.Contains("new ScrollCaptureSessionRunner(operations", code);
        Assert.Contains("runner.RunAsync(cancellationToken)", code);
        Assert.Contains("EncodeScrollCaptureOutput", code);
        Assert.DoesNotContain("StitchScrollCapturePngs", code);
        var runner = File.ReadAllText(FindAppFilePath("Services", "ScrollCaptureSessionRunner.cs"));
        Assert.Contains("new ShareXScrollCaptureComposer()", runner);
        Assert.DoesNotContain("ShareXScrollCaptureComposer.AreIdentical", runner);
        Assert.Contains("composer.AppendVerified(current", runner);
        Assert.DoesNotContain("ScrollCaptureFrameAnalyzer", runner);
        Assert.DoesNotContain("ScrollCaptureOverlapDetector", runner);
        Assert.DoesNotContain("ScrollCaptureFixedRegionPolicy", runner);
        Assert.Contains("ScrollCaptureLimits.ValidateFrameSize(captureRect.Width, captureRect.Height);", code);
        Assert.DoesNotContain("WaitForStableFrameAsync", code);
        Assert.DoesNotContain("MoveToDocumentTopAsync", code);
        Assert.Contains("input.ScrollDown(detents);", code);
    }

    // 비교 경로는 원시 픽셀을 사용하고 최종 결과만 인코딩하며 일반 PNG API는 유지합니다.
    [Fact]
    public void Scroll_Candidates_Use_Raw_Pixels_Without_Png_Roundtrips()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "BrowserScrollCaptureService.cs"));
        Assert.Contains("CaptureScrollRegionFrame", code);
        Assert.Contains("EncodeScrollCaptureOutput", code);
        Assert.DoesNotContain("EncodeScrollCaptureFrame", code);
        Assert.DoesNotContain("DecodeScrollCaptureFrame", code);
        Assert.DoesNotContain("CaptureScrollRegionPng", code);
        var screenshot = File.ReadAllText(FindAppFilePath("Services", "ScreenshotCaptureService.cs"));
        Assert.Contains("public byte[] CaptureRegionPng", screenshot);
        Assert.Contains("public byte[] CaptureScrollRegionPng", screenshot);
    }
    [Fact]
    // 선택 방식과 관계없이 공통 세션의 종료까지 취소 감시를 정리하는지 확인합니다.
    public void BrowserScrollCaptureService_Monitors_Escape_For_The_Entire_Session()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "BrowserScrollCaptureService.cs"));
        var captureMethod = ExtractMethod(code, "private async Task<BrowserScrollCaptureResult> CaptureWithInputAsync");

        Assert.Contains("CancellationTokenSource.CreateLinkedTokenSource", captureMethod);
        Assert.Contains("MonitorEscapeAsync(input, sessionCancellation)", captureMethod);
        Assert.Contains("CaptureSessionAsync(input, captureRect, sessionCancellation.Token, context)", captureMethod);
        Assert.Contains("sessionCancellation.Cancel();", captureMethod);
        Assert.Contains("await escapeMonitor;", captureMethod);
    }

    [Fact]
    // 상세 선택 경로는 대상을 다시 고르지 않고 기존 경로와 같은 수집·합성 세션을 사용합니다.
    public void BrowserScrollCaptureService_Preserves_Unit_Target_And_Shares_Capture_Session()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "BrowserScrollCaptureService.cs"))
            .Replace("\r\n", "\n", StringComparison.Ordinal);
        var legacy = ExtractMethod(code, "public async Task<BrowserScrollCaptureResult> CaptureAsync(\n        ScreenRect captureRect");
        var selected = ExtractMethod(code, "public async Task<BrowserScrollCaptureResult> CaptureAsync(\n        UnitRegionSelectionResult selection");
        var compatible = ExtractMethod(code, "public Task<BrowserScrollCaptureResult> CaptureAsync(\n        UnitRegionSelectionResult selection");
        var prepared = ExtractMethod(code, "private async Task<BrowserScrollCaptureResult> CapturePreparedAsync");

        Assert.Contains("BrowserScrollInputService.Create(captureRect)", legacy);
        Assert.Contains("selection.Candidate.Bounds", selected);
        Assert.Contains("BrowserScrollInputService.Create(selection)", selected);
        Assert.Contains("new ScrollSessionContext(null, null, options)", selected);
        Assert.DoesNotContain("ScrollCaptureTargetResolver", selected);
        Assert.DoesNotContain("BrowserScrollInputService.Create(captureRect)", selected);
        Assert.Contains("CaptureAsync(selection, new ScrollCaptureSessionOptions(), cancellationToken)", compatible);
        foreach (var method in new[] { legacy, selected })
        {
            Assert.Contains("await CapturePreparedAsync(", method);
        }
        Assert.Contains("ValidateCaptureRect(captureRect);", prepared);
        Assert.Contains("cancellationToken.ThrowIfCancellationRequested();", prepared);
        Assert.Contains("await CaptureWithInputAsync(input, captureRect, cancellationToken, context)", prepared);
    }

    [Fact]
    // 각 프레임 촬영 앞뒤에 단계별 전경 창 검증이 유지되는지 확인합니다.
    public void BrowserScrollCaptureService_Checks_Target_Before_And_After_Every_Frame()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "BrowserScrollCaptureService.cs"));
        var method = ExtractMethod(code, "private async Task<ScrollCaptureFrame> CaptureTargetFrameAsync");
        var captureIndex = method.IndexOf("await Task.Run", StringComparison.Ordinal);
        var firstFocusIndex = method.IndexOf("input.EnsureTargetIsForeground(\"화면 촬영 전\");", StringComparison.Ordinal);
        var secondFocusIndex = method.IndexOf(
            "input.EnsureTargetIsForeground(\"화면 촬영 후\");",
            StringComparison.Ordinal);

        Assert.True(firstFocusIndex >= 0);
        Assert.True(captureIndex > firstFocusIndex);
        Assert.True(secondFocusIndex > captureIndex);
    }

    // 전송 완료는 안내창 복원 전에 기록하고 최종 결과 표시 완료는 호출자에게 맡깁니다.
    [Fact]
    public void Diagnostics_Record_Send_Before_Cleanup_Without_Completing_Result_Flow()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "BrowserScrollCaptureService.cs"));
        var input = ExtractMethod(code, "public async Task ScrollAsync");
        Assert.True(input.IndexOf("sent();", StringComparison.Ordinal) > input.IndexOf("input.ScrollDown", StringComparison.Ordinal));
        Assert.True(input.IndexOf("sent();", StringComparison.Ordinal) < input.IndexOf("finally", StringComparison.Ordinal));
        var runner = File.ReadAllText(FindAppFilePath("Services", "ScrollCaptureSessionRunner.cs"));
        Assert.Contains("RecordWheelSent()", runner);
        Assert.DoesNotContain(".Complete()", code);
        Assert.DoesNotContain(".Complete()", runner);
    }
    // 스크롤 PNG 바이트 제한은 촬영·합성 오류로 덮지 않고 자원 제한으로 전달합니다.
    [Fact]
    public void Png_Byte_Limit_Remains_A_Resource_Failure()
    {
        var screenshot = File.ReadAllText(FindAppFilePath("Services", "ScreenshotCaptureService.cs"));
        var read = ExtractMethod(screenshot, "private static byte[] ReadPngBytes");
        Assert.Contains("new ScrollCaptureOperationException(\"SC-LIMIT\", limitMessage)", read);
        var code = File.ReadAllText(FindAppFilePath("Services", "BrowserScrollCaptureService.cs"));
        Assert.Contains("exception is not OperationCanceledException and not ScrollCaptureOperationException", code);
    }

    // 안내 복원 오류는 원래 예외가 존재할 때 재던지지 않고 부가 오류로 보존합니다.
    [Fact]
    public void Cleanup_Preserves_The_Primary_Failure_And_Cancellation()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "BrowserScrollCaptureService.cs"));
        var restore = ExtractMethod(code, "public void RestoreGuide(Exception? primaryFailure)");
        Assert.Contains("AddCleanupFailure(cleanupFailure)", restore);
        Assert.Contains("if (primaryFailure is null)", restore);
        var fail = ExtractMethod(code, "public void Fail(Exception exception, bool final = false)");
        Assert.Contains("exception is OperationCanceledException", fail);
        Assert.Contains("Options.Diagnostics?.Cancel()", fail);
        Assert.Contains("ScrollCaptureForegroundException => \"SC-FOCUS\"", fail);
        Assert.DoesNotContain("exception.Message.Contains", fail);
    }

    private static string ExtractMethod(string code, string signature)
    {
        var startIndex = code.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(startIndex >= 0);

        var openingBraceIndex = code.IndexOf('{', startIndex);
        Assert.True(openingBraceIndex >= 0);

        var depth = 0;
        for (var index = openingBraceIndex; index < code.Length; index++)
        {
            if (code[index] == '{')
            {
                depth++;
            }
            else if (code[index] == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return code[startIndex..(index + 1)];
                }
            }
        }

        throw new InvalidOperationException($"{signature} 메서드 본문을 찾지 못했습니다.");
    }

    private static string FindAppFilePath(params string[] relativePathParts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            var path = Path.Combine(
                new[] { directory.FullName, "src", "EzShot.App" }
                    .Concat(relativePathParts)
                    .ToArray());

            if (File.Exists(path))
            {
                return path;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException($"{Path.Combine(relativePathParts)} 파일을 찾지 못했습니다.");
    }
}
