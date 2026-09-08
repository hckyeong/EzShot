namespace EzShot.Core.Capture;

/// <summary>독립된 원본 블록들이 지지한 보완 매칭의 근거입니다.</summary>
public sealed record ScrollCaptureRegionMatchEvidence(
    string Method, int Displacement, int SupportingRegions, int SupportingBands,
    int VerifiedRegions, int ComparedBlocks, long ComparedPixels, int UsefulPixels,
    double MeanError, double RunnerUpMargin, long WorkingBytes);

internal readonly record struct ScrollCaptureRegionMatchResult(
    bool IsMatch, ScrollCaptureRegionMatchEvidence? Evidence);

/// <summary>떨어진 구간의 합의와 별도 원본 블록으로 양수 이동을 확인합니다.</summary>
internal static class ScrollCaptureRegionMatcher
{
    private const int Bands = 8;
    private const int Columns = 9;
    private const int CandidateCount = 5;
    private const int BlockWidth = 16;
    private const int BlockHeight = 6;
    private const double MaximumError = 2;
    // 후보 5개의 스택 저장소와 결과 객체를 포함하는 보수적인 동시 작업 상한입니다.
    internal const long MaximumWorkingBytes = 4096;

    private readonly record struct Score(int Displacement, int Supporting, int Active,
        int BandCount, int Exact, long Error, int Pixels)
    {
        public double Quality => Supporting == 0 ? 0 : (double)Exact / Supporting + 1 - (double)Error / (Pixels * 3 * 255);
        public bool Accepted => BandCount >= 2 && Supporting >= 4 && Supporting * 4 >= Active * 3;
    }

    // 누적 끝 비교창에서 이동 후보를 찾고 후보 생성에 쓰지 않은 행으로 검증합니다.
    internal static ScrollCaptureRegionMatchResult Match(ScrollCaptureFrame accumulated,
        ScrollCaptureFrame current, int ignoreBottom, CancellationToken cancellationToken = default,
        ScrollCaptureFrame? previousRawFrame = null)
    {
        ArgumentNullException.ThrowIfNull(accumulated);
        ArgumentNullException.ThrowIfNull(current);
        cancellationToken.ThrowIfCancellationRequested();
        if (accumulated.Width != current.Width || accumulated.Height < current.Height ||
            ignoreBottom < 0 || ignoreBottom >= current.Height || current.Width < 8)
            return default;
        if (previousRawFrame is not null &&
            (previousRawFrame.Width != current.Width || previousRawFrame.Height != current.Height))
            return default;
        var end = current.Height - ignoreBottom;
        if (end < 32) return default;
        Span<Score> candidates = stackalloc Score[CandidateCount];
        var count = 0;
        var discardedQuality = double.NegativeInfinity;
        long comparedPixels = 0;
        var comparedBlocks = 0;
        for (var d = 1; d <= end - 24; d++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var score = Evaluate(accumulated, current, end, d, false,
                cancellationToken, ref comparedBlocks, ref comparedPixels, previousRawFrame);
            if (!score.Accepted) continue;
            var position = count;
            while (position > 0 && candidates[position - 1].Quality < score.Quality) position--;
            if (position >= CandidateCount)
            {
                discardedQuality = Math.Max(discardedQuality, score.Quality);
                continue;
            }
            if (count == CandidateCount)
                discardedQuality = Math.Max(discardedQuality, candidates[CandidateCount - 1].Quality);
            for (var i = Math.Min(count, CandidateCount - 1); i > position; i--)
                candidates[i] = candidates[i - 1];
            candidates[position] = score;
            count = Math.Min(count + 1, CandidateCount);
        }
        Score best = default;
        var runner = double.NegativeInfinity;
        var generationQuality = 0d;
        for (var i = 0; i < count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var verified = Evaluate(accumulated, current, end, candidates[i].Displacement,
                true, cancellationToken, ref comparedBlocks, ref comparedPixels, previousRawFrame);
            if (!verified.Accepted) continue;
            if (verified.Quality > best.Quality)
            {
                runner = Math.Max(runner, best.Quality);
                best = verified;
                generationQuality = candidates[i].Quality;
            }
            else runner = Math.Max(runner, verified.Quality);
        }
        if (!best.Accepted || generationQuality - discardedQuality < 0.05 || best.Quality - runner < 0.05)
            return default;
        return new(true, new("다중 구간 원본 블록", best.Displacement, best.Supporting,
            best.BandCount, best.Supporting, comparedBlocks, comparedPixels, best.Pixels,
            (double)best.Error / (best.Pixels * 3), best.Quality - runner, MaximumWorkingBytes));
    }

    // 생성 표본과 분리된 검증 블록에 같은 기준을 적용하며 변화 제외 비율을 고정합니다.
    private static Score Evaluate(ScrollCaptureFrame accumulated, ScrollCaptureFrame current,
        int end, int displacement, bool verify, CancellationToken token,
        ref int comparedBlocks, ref long comparedPixels, ScrollCaptureFrame? previousRawFrame)
    {
        var previous = accumulated.Bgra32Pixels.Span;
        var next = current.Bgra32Pixels.Span;
        var width = current.Width;
        var offset = accumulated.Height - current.Height;
        // 누적 합성으로 패널 행이 옮겨져도 고정 여부는 직전 원시 화면 좌표에서 판별합니다.
        var stationary = previousRawFrame is null ? previous : previousRawFrame.Bgra32Pixels.Span;
        var stationaryOffset = previousRawFrame is null ? offset : 0;
        var overlap = end - displacement;
        var bandCount = Math.Min(Bands, overlap / 12);
        var columns = Math.Min(Columns, width / 8);
        var blockWidth = Math.Min(BlockWidth, width / columns);
        var supporting = 0;
        var active = 0;
        var exact = 0;
        var supportingBands = 0;
        long totalError = 0;
        var usefulPixels = 0;
        for (var band = 0; band < bandCount; band++)
        {
            token.ThrowIfCancellationRequested();
            var y = band * (overlap - 12) / Math.Max(1, bandCount - 1) + (verify ? 6 : 0);
            var bandSupport = 0;
            for (var column = 0; column < columns; column++)
            {
                token.ThrowIfCancellationRequested();
                var x = columns == 1 ? 0 : column * (width - blockWidth) / (columns - 1);
                long shiftedError = 0;
                long stationaryError = 0;
                var pixels = 0;
                var largeErrorPixels = 0;
                var rows = verify ? BlockHeight : 2;
                var step = verify ? 1 : Math.Max(1, blockWidth / 3);
                for (var row = 0; row < rows; row++)
                {
                    token.ThrowIfCancellationRequested();
                    for (var dx = 0; dx < blockWidth; dx += step)
                    {
                        var nowIndex = ((y + row) * width + x + dx) * 4;
                        var movedIndex = ((offset + y + row + displacement) * width + x + dx) * 4;
                        var fixedIndex = ((stationaryOffset + y + row) * width + x + dx) * 4;
                        comparedPixels++;
                        // 패널 경계 블록에서도 동일좌표의 정확한 고정 픽셀만 제외합니다.
                        if (stationary[fixedIndex] == next[nowIndex] &&
                            stationary[fixedIndex + 1] == next[nowIndex + 1] &&
                            stationary[fixedIndex + 2] == next[nowIndex + 2]) continue;
                        comparedPixels++;
                        for (var channel = 0; channel < 3; channel++)
                        {
                            shiftedError += Math.Abs(previous[movedIndex + channel] - next[nowIndex + channel]);
                            stationaryError += Math.Abs(stationary[fixedIndex + channel] - next[nowIndex + channel]);
                        }
                        if (Math.Abs(previous[movedIndex] - next[nowIndex]) > 6 ||
                            Math.Abs(previous[movedIndex + 1] - next[nowIndex + 1]) > 6 ||
                            Math.Abs(previous[movedIndex + 2] - next[nowIndex + 2]) > 6)
                            largeErrorPixels++;
                        pixels++;
                    }
                }
                comparedBlocks++;
                if (pixels < rows * ((blockWidth + step - 1) / step) / 4) continue;
                // 동일좌표가 더 잘 맞는 고정 블록과 양쪽이 같은 반복 블록은 투표하지 않습니다.
                if (stationaryError <= pixels * 3 * MaximumError && stationaryError <= shiftedError) continue;
                active++;
                // 큰 채널 오차는 평균으로 희석하지 않고 블록 픽셀의 2%까지만 허용합니다.
                if (shiftedError > pixels * 3 * MaximumError || largeErrorPixels * 50 > pixels ||
                    stationaryError <= shiftedError) continue;
                supporting++;
                bandSupport++;
                if (shiftedError == 0) exact++;
                totalError += shiftedError;
                usefulPixels += pixels;
            }
            if (bandSupport > 0) supportingBands++;
        }
        return new(displacement, supporting, active, supportingBands, exact, totalError, usefulPixels);
    }
}
