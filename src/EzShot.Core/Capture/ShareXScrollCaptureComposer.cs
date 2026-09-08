#region License Information (GPL v3)

/*
    ShareX - A program that allows you to take screenshots and share any file type
    Copyright (c) 2007-2026 ShareX Team

    This program is free software; you can redistribute it and/or
    modify it under the terms of the GNU General Public License
    as published by the Free Software Foundation; either version 2
    of the License, or (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU General Public License for more details.

    You should have received a copy of the GNU General Public License
    along with this program; if not, write to the Free Software
    Foundation, Inc., 51 Franklin Street, Fifth Floor, Boston, MA  02110-1301, USA.

    Optionally you can also view the license at <http://www.gnu.org/licenses/>.
*/

#endregion License Information (GPL v3)

namespace EzShot.Core.Capture;

public enum ShareXScrollCaptureAppendStatus { FirstFrame, Matched, Estimated, NoMatch, Stationary }

public readonly record struct ShareXScrollCaptureAppendResult(
    ShareXScrollCaptureAppendStatus Status, int MatchCount, int MatchIndex,
    int IgnoreBottomOffset, int AddedRows, int OutputHeight, int ComparedRows)
{
    public ScrollCaptureRegionMatchEvidence? RegionEvidence { get; init; }
    public long RegionWorkingBytes { get; init; }
    public ScrollCaptureMotionEvidence? MotionEvidence { get; init; }
    public string? AccumulationVerification { get; init; }
}

/// <summary>
/// ShareX의 누적 결과 기반 행 검색과 하단 잘라 붙이기를 BGRA32 배열로 수행합니다.
/// 원본 커밋: df5097520dffbfa1997d6556e38a6a6fb25a9fa5, ScrollingCaptureManager.CombineImages.
/// 기본 행 매칭이 연결하지 못하면 복수 구간의 원본 픽셀 근거로 연결을 보완합니다.
/// 제품 전용 진입점은 직전 원시 본문 이동과 누적 연결을 검증하고 과거 추정을 사용하지 않습니다.
/// 수정일: 2026-09-08, 관리되는 픽셀·본문 이동·정지 검증·취소·크기 제한을 적용했습니다.
/// </summary>
public sealed class ShareXScrollCaptureComposer
{
    private int _frameHeight;
    private int _bestMatchCount;
    private int _bestMatchIndex;
    private int _bestIgnoreBottomOffset;
    private ScrollCaptureFrame? _lastAcceptedFrame;
    private readonly ScrollCaptureMotionTracker _motionTracker = new();

    public ScrollCaptureFrame? Result { get; private set; }
    public int AcceptedFrameCount { get; private set; }
    public int EstimatedJoinCount { get; private set; }

    // 원본 행 검색과 복수 구간 검증을 순서대로 수행하고 성공한 누적 결과만 교체합니다.
    public ShareXScrollCaptureAppendResult Append(ScrollCaptureFrame frame, CancellationToken cancellationToken = default) =>
        AppendCore(frame, cancellationToken, null);

    // 원시 본문 이동과 누적 픽셀을 검증하며 정지·미확정 후보는 누적에 붙이지 않습니다.
    public ShareXScrollCaptureAppendResult AppendVerified(ScrollCaptureFrame frame, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frame);
        cancellationToken.ThrowIfCancellationRequested();
        ScrollCaptureLimits.ValidateFrameSize(frame.Width, frame.Height);
        if (Result is null) return Append(frame, cancellationToken);
        ValidateWorkingSet(frame, Result.Height, 0, ScrollCaptureMotionTracker.MaximumWorkingBytes);
        var motion = _motionTracker.Analyze(_lastAcceptedFrame!, frame, cancellationToken);
        if (motion.Evidence.Kind != ScrollCaptureMotionKind.Moved)
            return new(motion.Evidence.Kind == ScrollCaptureMotionKind.Stationary
                ? ShareXScrollCaptureAppendStatus.Stationary : ShareXScrollCaptureAppendStatus.NoMatch,
                0, 0, 0, 0, Result.Height, 0)
            {
                MotionEvidence = motion.Evidence,
                RegionWorkingBytes = ScrollCaptureMotionTracker.MaximumWorkingBytes,
                AccumulationVerification = "양수 이동 미확정으로 누적 변경 없음"
            };
        return AppendCore(frame, cancellationToken, motion);
    }

    // 기존 공개 이식 경로와 검증된 제품 경로의 좌표 계산·원자적 복사를 공유합니다.
    private ShareXScrollCaptureAppendResult AppendCore(ScrollCaptureFrame frame, CancellationToken cancellationToken,
        ScrollCaptureMotionAnalysis? motion)
    {
        ArgumentNullException.ThrowIfNull(frame);
        cancellationToken.ThrowIfCancellationRequested();
        ScrollCaptureLimits.ValidateFrameSize(frame.Width, frame.Height);
        var previous = Result;
        if (previous is null)
        {
            ScrollCaptureLimits.ValidateOutputSize(frame.Width, frame.Height, 1);
            ValidateWorkingSet(frame, 0, frame.Height);
            var copy = new byte[frame.Bgra32Pixels.Length];
            CopyRows(frame, 0, frame.Height, copy, 0, cancellationToken);
            var first = ScrollCaptureFrame.FromOwnedBgra32Pixels(frame.Width, frame.Height, copy);
            cancellationToken.ThrowIfCancellationRequested();
            Result = first;
            _lastAcceptedFrame = frame;
            _frameHeight = frame.Height;
            AcceptedFrameCount = 1;
            return new(ShareXScrollCaptureAppendStatus.FirstFrame, 0, 0, 0, frame.Height, frame.Height, 0);
        }

        if (frame.Width != previous.Width || frame.Height != _frameHeight)
            throw new ArgumentException("스크롤 캡처 원시 프레임 크기는 첫 화면과 같아야 합니다.", nameof(frame));
        ScrollCaptureLimits.ValidateOutputSize(previous.Width, previous.Height, AcceptedFrameCount + 1);

        var matchCount = 0;
        var matchIndex = 0;
        var matchLimit = frame.Height / 2;
        var sideOffset = Math.Min(Math.Max(50, frame.Width / 20), frame.Width / 3);
        var compareLength = checked((frame.Width - sideOffset * 2) * ScrollCaptureFrame.BytesPerPixel);
        var comparedRows = 0;
        var ignoreBottomMax = frame.Height / 3;
        var ignoreBottom = Math.Max(50, frame.Height / 10);
        for (var i = 0; i <= ignoreBottomMax; i++)
        {
            if (!RowsEqual(previous, previous.Height - 1 - i, frame, frame.Height - 1 - i,
                    sideOffset, compareLength, cancellationToken))
            {
                comparedRows++;
                ignoreBottom += i;
                break;
            }
            comparedRows++;
        }
        ignoreBottom = Math.Min(Math.Max(ignoreBottom, _bestIgnoreBottomOffset), ignoreBottomMax);
        var rectBottom = previous.Height - ignoreBottom - 1;

        // 제품 경로는 이미 원시 이동을 검증했으므로 같은 화면의 기본 행 탐색을 중복하지 않습니다.
        for (var currentY = frame.Height - 1; motion is null && currentY >= 0 && matchCount < matchLimit; currentY--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var currentMatchCount = 0;
            for (var y = 0; currentY - y >= 0 && currentMatchCount < matchLimit; y++)
            {
                // 원본의 포인터 범위 밖 접근 대신 기존 결과를 보존하는 명시적 실패를 사용합니다.
                if (rectBottom - y < 0)
                    throw new InvalidOperationException("스크롤 캡처 비교 행이 누적 이미지 범위를 벗어났습니다.");
                comparedRows++;
                if (!RowsEqual(previous, rectBottom - y, frame, currentY - y,
                        sideOffset, compareLength, cancellationToken)) break;
                currentMatchCount++;
            }
            if (currentMatchCount > matchCount)
            {
                matchCount = currentMatchCount;
                matchIndex = currentY;
            }
        }

        var matchHeight = frame.Height - matchIndex - 1;
        var retainedHeight = previous.Height - ignoreBottom;
        var outputHeight = checked(retainedHeight + matchHeight);
        ScrollCaptureRegionMatchEvidence? regionEvidence = null;
        long regionWorkingBytes = motion is null ? 0 : ScrollCaptureMotionTracker.MaximumWorkingBytes;
        if (motion is not null)
        {
            var d = motion.Evidence.Displacement;
            var sourceStart = frame.Height - ignoreBottom - d;
            if (sourceStart < 0 || retainedHeight <= 0 ||
                !ScrollCaptureMotionTracker.VerifyAccumulated(previous, _lastAcceptedFrame!, frame, motion, ignoreBottom, cancellationToken))
                return new(ShareXScrollCaptureAppendStatus.NoMatch, matchCount, matchIndex,
                    ignoreBottom, 0, previous.Height, comparedRows)
                {
                    MotionEvidence = motion.Evidence,
                    RegionWorkingBytes = regionWorkingBytes,
                    AccumulationVerification = "원시 이동은 확인했으나 누적 연결 근거 또는 복사 범위가 부족함"
                };
            matchIndex = sourceStart - 1;
            matchHeight = frame.Height - sourceStart;
            outputHeight = checked(retainedHeight + matchHeight);
        }
        else if (matchCount == 0 || matchHeight <= 0 || retainedHeight <= 0 || outputHeight <= previous.Height)
        {
            regionWorkingBytes = ScrollCaptureRegionMatcher.MaximumWorkingBytes;
            ValidateWorkingSet(frame, previous.Height, 0, regionWorkingBytes);
            var regional = ScrollCaptureRegionMatcher.Match(previous, frame, ignoreBottom, cancellationToken, _lastAcceptedFrame);
            if (regional.IsMatch && regional.Evidence is { } evidence)
            {
                var sourceStart = checked(frame.Height - ignoreBottom - evidence.Displacement);
                if (evidence.Displacement <= 0 || sourceStart < 0 || sourceStart >= frame.Height || retainedHeight <= 0)
                    throw new InvalidOperationException("보완 매칭의 이동량과 복사 시작 행이 유효하지 않습니다.");
                regionEvidence = evidence;
                matchIndex = sourceStart - 1;
                matchHeight = frame.Height - sourceStart;
                outputHeight = checked(retainedHeight + matchHeight);
            }
        }

        var estimated = motion is null && regionEvidence is null && matchCount == 0 && _bestMatchCount > 0;
        if (estimated)
        {
            matchCount = _bestMatchCount;
            matchIndex = _bestMatchIndex;
            ignoreBottom = _bestIgnoreBottomOffset;
            matchHeight = frame.Height - matchIndex - 1;
            retainedHeight = previous.Height - ignoreBottom;
            outputHeight = checked(retainedHeight + matchHeight);
        }
        if ((motion is null && regionEvidence is null && matchCount == 0) || matchHeight <= 0 || retainedHeight <= 0 || outputHeight <= previous.Height)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new(ShareXScrollCaptureAppendStatus.NoMatch, matchCount, matchIndex,
                ignoreBottom, 0, previous.Height, comparedRows) { RegionWorkingBytes = regionWorkingBytes };
        }

        ScrollCaptureLimits.ValidateOutputSize(frame.Width, outputHeight, AcceptedFrameCount + 1);
        ValidateWorkingSet(frame, previous.Height, outputHeight, regionWorkingBytes);
        var pixels = new byte[checked(frame.Width * outputHeight * ScrollCaptureFrame.BytesPerPixel)];
        CopyRows(previous, 0, retainedHeight, pixels, 0, cancellationToken);
        CopyRows(frame, matchIndex + 1, matchHeight, pixels, retainedHeight, cancellationToken);
        var next = ScrollCaptureFrame.FromOwnedBgra32Pixels(frame.Width, outputHeight, pixels);
        cancellationToken.ThrowIfCancellationRequested();
        if (motion is null && regionEvidence is null && matchCount > _bestMatchCount)
        {
            _bestMatchCount = matchCount;
            _bestMatchIndex = matchIndex;
            _bestIgnoreBottomOffset = ignoreBottom;
        }
        Result = next;
        _lastAcceptedFrame = frame;
        if (motion is not null) _motionTracker.Commit(motion);
        else _motionTracker.Reset();
        AcceptedFrameCount++;
        if (estimated) EstimatedJoinCount++;
        return new(estimated ? ShareXScrollCaptureAppendStatus.Estimated : ShareXScrollCaptureAppendStatus.Matched,
            matchCount, matchIndex, ignoreBottom, outputHeight - previous.Height, outputHeight, comparedRows)
        {
            RegionEvidence = regionEvidence,
            RegionWorkingBytes = regionWorkingBytes,
            MotionEvidence = motion?.Evidence,
            AccumulationVerification = motion is null ? null : "원시 본문 이동과 누적 원본 구간 검증 통과"
        };
    }

    // 기존 호출 호환성을 위한 전체 비교이며 제품의 본문 종료 판정에는 사용하지 않습니다.
    public static bool AreIdentical(ScrollCaptureFrame first, ScrollCaptureFrame second, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        cancellationToken.ThrowIfCancellationRequested();
        if (first.Width != second.Width || first.Height != second.Height) return false;
        var rowBytes = checked(first.Width * ScrollCaptureFrame.BytesPerPixel);
        for (var row = 0; row < first.Height; row++)
            if (!RowsEqual(first, row, second, row, 0, rowBytes, cancellationToken)) return false;
        cancellationToken.ThrowIfCancellationRequested();
        return true;
    }

    // 양 끝을 제외한 한 행의 모든 BGRA 바이트를 원본 memcmp와 같은 의미로 비교합니다.
    private static bool RowsEqual(ScrollCaptureFrame first, int firstRow, ScrollCaptureFrame second,
        int secondRow, int sideOffset, int length, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var firstStart = checked((firstRow * first.Width + sideOffset) * ScrollCaptureFrame.BytesPerPixel);
        var secondStart = checked((secondRow * second.Width + sideOffset) * ScrollCaptureFrame.BytesPerPixel);
        return first.Bgra32Pixels.Span.Slice(firstStart, length)
            .SequenceEqual(second.Bgra32Pixels.Span.Slice(secondStart, length));
    }

    // 행마다 취소를 확인하면서 원본 픽셀을 크기 변환 없이 출력에 복사합니다.
    private static void CopyRows(ScrollCaptureFrame source, int sourceRow, int rowCount,
        byte[] destination, int destinationRow, CancellationToken cancellationToken)
    {
        var stride = checked(source.Width * ScrollCaptureFrame.BytesPerPixel);
        for (var row = 0; row < rowCount; row++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            source.Bgra32Pixels.Span.Slice(checked((sourceRow + row) * stride), stride)
                .CopyTo(destination.AsSpan(checked((destinationRow + row) * stride), stride));
        }
    }

    // 이전·새 누적 이미지, 원시 두 화면과 보완 비교의 작업 예약을 합산해 검증합니다.
    private static void ValidateWorkingSet(ScrollCaptureFrame frame, int previousHeight, int nextHeight, long matchingWorkingBytes = 0)
    {
        var bytes = checked((long)frame.Width * (previousHeight + (long)nextHeight + 2L * frame.Height)
            * ScrollCaptureFrame.BytesPerPixel + matchingWorkingBytes);
        if (bytes > ScrollCaptureLimits.MaximumCompositionWorkingBytes)
            throw new InvalidOperationException("스크롤 캡처 합성 작업 버퍼가 메모리 안전 상한을 초과했습니다.");
    }
}
