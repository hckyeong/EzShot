using System.Runtime.CompilerServices;

namespace EzShot.Core.Capture;

/// <summary>행마다 만든 작은 표본과 서로 떨어진 세 띠로 수직 이동을 검출합니다.</summary>
public sealed class ScrollCaptureOverlapDetector
{
    private const int MaximumColumns = 96;
    private const int MaximumStripRows = 12;
    private const double MaximumStripError = 0.04;
    private const double MinimumCandidateGap = 0.003;
    private readonly ConditionalWeakTable<ScrollCaptureFrame, RowSamples> cache = new();

    // 기존 공개 호출을 같은 경량 비교 경로에 연결합니다.
    public ScrollCaptureOverlapResult Detect(ScrollCaptureFrame previous, ScrollCaptureFrame current,
        CancellationToken cancellationToken = default) => DetectExpected(previous, current, null, cancellationToken);

    // 예상 이동 주변부터 검사하고 미확정이면 작은 자료로 전체 범위를 한 번 검사합니다.
    public ScrollCaptureOverlapResult DetectExpected(ScrollCaptureFrame previous, ScrollCaptureFrame current,
        int? expectedShift, CancellationToken cancellationToken = default) =>
        DetectCore(previous, current, null, null, expectedShift, cancellationToken);

    // 행 마스크를 사용하는 기존 호출도 동일한 띠 비교에 연결합니다.
    public ScrollCaptureOverlapResult Detect(ScrollCaptureFrame previous, ScrollCaptureFrame current,
        bool[] previousDynamicRows, bool[] currentDynamicRows, CancellationToken cancellationToken = default) =>
        Detect(previous, current,
            ScrollCaptureDynamicMask.FromDynamicRows(previous.Width, previous.Height, previousDynamicRows),
            ScrollCaptureDynamicMask.FromDynamicRows(current.Width, current.Height, currentDynamicRows), cancellationToken);

    // 기존 마스크가 제공되면 해당 표본을 제외하며 전체 화면 탐색기로 되돌아가지 않습니다.
    public ScrollCaptureOverlapResult Detect(ScrollCaptureFrame previous, ScrollCaptureFrame current,
        ScrollCaptureDynamicMask previousDynamicMask, ScrollCaptureDynamicMask currentDynamicMask,
        CancellationToken cancellationToken = default) =>
        DetectCore(previous, current, previousDynamicMask, currentDynamicMask, null, cancellationToken);

    // 안정화 호환 API도 같은 이동 판정만 사용하며 수집의 필수 관문으로 쓰지 않습니다.
    public bool IsVisuallyStable(ScrollCaptureFrame previous, ScrollCaptureFrame current,
        CancellationToken cancellationToken = default) =>
        Detect(previous, current, cancellationToken).Status == ScrollCaptureOverlapStatus.Duplicate;

    // 마스크를 받는 안정화 호환 API를 동일한 경량 이동 판정에 연결합니다.
    public bool IsVisuallyStable(ScrollCaptureFrame previous, ScrollCaptureFrame current,
        ScrollCaptureDynamicMask previousDynamicMask, ScrollCaptureDynamicMask currentDynamicMask,
        CancellationToken cancellationToken = default) =>
        Detect(previous, current, previousDynamicMask, currentDynamicMask, cancellationToken).Status == ScrollCaptureOverlapStatus.Duplicate;

    // 중복 판정은 별도 전체 화면 비교 없이 같은 비교기의 결과를 사용합니다.
    public bool IsVerticallyStationary(ScrollCaptureFrame previous, ScrollCaptureFrame current,
        CancellationToken cancellationToken = default) => IsVisuallyStable(previous, current, cancellationToken);

    // 기존 마스크 기반 정지 판정의 공개 계약을 유지합니다.
    public bool IsVerticallyStationary(ScrollCaptureFrame previous, ScrollCaptureFrame current,
        ScrollCaptureDynamicMask previousDynamicMask, ScrollCaptureDynamicMask currentDynamicMask,
        CancellationToken cancellationToken = default) =>
        IsVisuallyStable(previous, current, previousDynamicMask, currentDynamicMask, cancellationToken);

    // 호환용 동적 마스크를 블록당 작은 고정 표본으로 계산하며 기본 수집에서는 호출하지 않습니다.
    public ScrollCaptureDynamicMask DetectDynamicMask(ScrollCaptureFrame previous, ScrollCaptureFrame current,
        CancellationToken cancellationToken = default)
    {
        Validate(previous, current, null, null, cancellationToken);
        var cols = (previous.Width + 15) / 16;
        var rows = (previous.Height + 7) / 8;
        var blocks = new bool[cols * rows];
        var a = previous.Bgra32Pixels.Span;
        var b = current.Bgra32Pixels.Span;
        for (var by = 0; by < rows; by++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var bx = 0; bx < cols; bx++)
            {
                long error = 0;
                var count = 0;
                for (var y = by * 8; y < Math.Min(previous.Height, by * 8 + 8); y += 2)
                for (var x = bx * 16; x < Math.Min(previous.Width, bx * 16 + 16); x += 2)
                {
                    var i = (y * previous.Width + x) * 4;
                    error += ColorError(ReadColor(a, i), ReadColor(b, i));
                    count++;
                }
                blocks[by * cols + bx] = error > count * 765 * 0.025;
            }
        }
        return ScrollCaptureDynamicMask.FromOwnedBlocks(previous.Width, previous.Height, blocks);
    }

    // 행 마스크 호환 결과를 반환합니다.
    public bool[] DetectDynamicRows(ScrollCaptureFrame previous, ScrollCaptureFrame current,
        CancellationToken cancellationToken = default) => DetectDynamicMask(previous, current, cancellationToken).ToDynamicRows();

    // 프레임당 표본을 재사용하고 정지·이동·반복 후보를 한 경로에서 판정합니다.
    private ScrollCaptureOverlapResult DetectCore(ScrollCaptureFrame previous, ScrollCaptureFrame current,
        ScrollCaptureDynamicMask? previousMask, ScrollCaptureDynamicMask? currentMask, int? expected, CancellationToken token)
    {
        Validate(previous, current, previousMask, currentMask, token);
        var a = ApplyMask(GetSamples(previous, token), previousMask, token);
        var b = ApplyMask(GetSamples(current, token), currentMask, token);
        var height = previous.Height;
        var fixedTop = EqualEdgeRows(a, b, false, token);
        var fixedBottom = EqualEdgeRows(a, b, true, token);
        if (previousMask is null && currentMask is null)
            SelectChangingColumns(ref a, ref b, token);
        var top = fixedTop >= 8 && fixedTop <= height / 3 ? fixedTop : 0;
        var footer = fixedBottom >= 8 && fixedBottom < height ? fixedBottom : 0;
        // 완전히 정지한 화면도 여백 외에 서로 떨어진 두 띠의 근거를 요구합니다.
        var zero = Evaluate(a, b, 0, 0, 0, previousMask, currentMask, null, null, token);
        if (fixedTop == height && zero.Valid)
            return Result(ScrollCaptureOverlapStatus.Duplicate, height, zero, Candidate.Empty, 0);

        var minimumOverlap = Math.Min(Math.Max(48, height / 10), Math.Max(2, height / 2));
        var maximumShift = height - minimumOverlap;
        Candidate best = Candidate.Empty, second = Candidate.Empty, third = Candidate.Empty;
        var low = 1;
        var high = maximumShift;
        if (expected is > 0)
        {
            var radius = Math.Max(32, height / 10);
            low = Math.Clamp(expected.Value - radius, 1, Math.Max(1, maximumShift));
            high = Math.Clamp(expected.Value + radius, low, Math.Max(low, maximumShift));
        }
        Search(a, b, low, high, top, footer, previousMask, currentMask, token, ref best, ref second, ref third);
        // 모호한 좁은 탐색도 넓은 범위에서 확인하며 실제 이동을 예상값으로 확정하지 않습니다.
        if ((expected is not > 0 || !IsUnique(best, second)) && (low > 1 || high < maximumShift))
            Search(a, b, 1, maximumShift, top, footer, previousMask, currentMask, token, ref best, ref second, ref third);

        if (best.Valid)
        {
            // 최대 세 후보만 원본의 옆 픽셀 띠에서 검증해 표본 간 우연한 일치를 거릅니다.
            var verified = Verify(previous, current, a, b, best, top, footer, previousMask, currentMask, token);
            var verifiedSecond = Verify(previous, current, a, b, second, top, footer, previousMask, currentMask, token);
            var verifiedThird = Verify(previous, current, a, b, third, top, footer, previousMask, currentMask, token);
            best = Candidate.Empty; second = Candidate.Empty; third = Candidate.Empty;
            Consider(verified, ref best, ref second, ref third);
            Consider(verifiedSecond, ref best, ref second, ref third);
            Consider(verifiedThird, ref best, ref second, ref third);
        }
        if (best.Valid && IsUnique(best, second) && (!zero.Valid || best.Score + MinimumCandidateGap < zero.Score))
        {
            if (footer > height / 4)
                return Uncertain(ScrollCaptureOverlapFailureReason.FixedFooterAmbiguous, height, best, second);
            return Result(ScrollCaptureOverlapStatus.Matched, height, best, second, footer);
        }
        if (zero.Valid && (!best.Valid || zero.Score + MinimumCandidateGap < best.Score))
            return Result(ScrollCaptureOverlapStatus.Duplicate, height, zero, best, 0);
        return Uncertain(best.Valid ? ScrollCaptureOverlapFailureReason.AmbiguousCandidates
            : ScrollCaptureOverlapFailureReason.InsufficientStaticEvidence, height, best, second);
    }

    // 고정 크기 후보 세 개만 보관하며 각 수직 위치를 한 번 평가합니다.
    private static void Search(RowSamples a, RowSamples b, int low, int high, int top, int footer,
        ScrollCaptureDynamicMask? am, ScrollCaptureDynamicMask? bm, CancellationToken token,
        ref Candidate best, ref Candidate second, ref Candidate third)
    {
        for (var shift = low; shift <= high; shift++)
        {
            token.ThrowIfCancellationRequested();
            var candidate = Evaluate(a, b, shift, top, footer, am, bm, null, null, token);
            Consider(candidate, ref best, ref second, ref third);
        }
    }

    // 같은 위치를 다시 만났을 때 중복 후보를 만들지 않고 떨어진 후보만 보관합니다.
    private static void Consider(Candidate candidate, ref Candidate best, ref Candidate second, ref Candidate third)
    {
        if (!candidate.Valid) return;
        if (candidate.Shift == best.Shift || candidate.Shift == second.Shift || candidate.Shift == third.Shift) return;
        if (candidate.Score < best.Score)
        { third = second; second = best; best = candidate; }
        else if (candidate.Score < second.Score) { third = second; second = candidate; }
        else if (candidate.Score < third.Score) third = candidate;
    }

    // 서로 떨어진 겹침 내 세 띠 중 최소 두 띠의 일치가 있어야 후보가 됩니다.
    private static Candidate Evaluate(RowSamples a, RowSamples b, int shift, int top, int footer,
        ScrollCaptureDynamicMask? am, ScrollCaptureDynamicMask? bm,
        ScrollCaptureFrame? rawA, ScrollCaptureFrame? rawB, CancellationToken token)
    {
        var end = a.Height - shift - footer;
        var length = end - top;
        if (length < 2) return Candidate.Empty;
        var first = double.PositiveInfinity;
        var second = double.PositiveInfinity;
        var count = 0;
        var supported = 0;
        for (var band = 0; band < 3; band++)
        {
            token.ThrowIfCancellationRequested();
            var begin = top + length * band / 3;
            var limit = top + length * (band + 1) / 3;
            if (limit <= begin) continue;
            var rows = Math.Min(MaximumStripRows, limit - begin);
            var anchor = band == 0 ? begin : band == 2 ? limit - rows : (begin + limit - rows) / 2;
            var start = FindInformativeStrip(a, b, begin, limit, rows, anchor, shift);
            long error = 0;
            var valid = 0;
            var matching = 0;
            var rejected = false;
            var maximumError = rows * a.Columns * 765 * MaximumStripError;
            for (var y = start; y < start + rows && !rejected; y++)
            for (var col = 0; col < a.Columns; col++)
            {
                var ai = (y + shift) * a.Columns + col;
                var bi = y * b.Columns + col;
                if (a.Information[ai] == 0 && b.Information[bi] == 0) continue;
                var x = a.X[col];
                if (am?.IsDynamicAtPixel(x, y + shift) == true || bm?.IsDynamicAtPixel(x, y) == true) continue;
                var distance = rawA is null
                    ? ColorError(a.Colors[ai], b.Colors[bi])
                    : ColorError(ReadColor(rawA.Bgra32Pixels.Span, ((y + shift) * rawA.Width + Math.Min(x + 1, rawA.Width - 1)) * 4),
                        ReadColor(rawB!.Bgra32Pixels.Span, (y * rawB.Width + Math.Min(x + 1, rawB.Width - 1)) * 4));
                valid++;
                if (distance <= 24) matching++;
                error += distance;
                // 남은 모든 표본이 일치해도 허용 오차를 넘는 띠는 즉시 종료합니다.
                if (error > maximumError) { rejected = true; break; }
            }
            if (rejected || valid < 4 || matching < valid * 0.8) continue;
            var score = error / (valid * 765d);
            if (score > MaximumStripError) continue;
            supported++;
            count += valid;
            if (score < first) { second = first; first = score; }
            else if (score < second) second = score;
        }
        // 세 띠가 모두 지지하는 후보는 반복 무늬 두 띠만 맞는 후보보다 우선합니다.
        return double.IsFinite(second) ? new Candidate(shift, (first + second) / 2 + (3 - supported) * MaximumStripError, count) : Candidate.Empty;
    }

    // 띠가 여백이면 같은 구획 안에서 글자·경계가 있는 가까운 띠로 옮깁니다.
    private static int FindInformativeStrip(RowSamples a, RowSamples b, int begin, int limit, int rows, int anchor, int shift)
    {
        var best = anchor;
        var bestInfo = InformationIn(a, b, anchor, rows, shift);
        if (bestInfo >= 8) return best;
        for (var y = begin; y <= limit - rows; y++)
        {
            var info = InformationIn(a, b, y, rows, shift);
            if (info > bestInfo) { best = y; bestInfo = info; }
            if (bestInfo >= 8) break;
        }
        return best;
    }

    // 누적 행 정보량으로 후보별 추가 배열이나 전체 픽셀 순회 없이 띠를 고릅니다.
    private static int InformationIn(RowSamples a, RowSamples b, int y, int rows, int shift) =>
        Math.Min(a.RowTotals[y + shift + rows] - a.RowTotals[y + shift], b.RowTotals[y + rows] - b.RowTotals[y]);

    // 원본의 좁은 띠에서 후보를 재검증하며 큰 이미지나 점수 목록을 할당하지 않습니다.
    private static Candidate Verify(ScrollCaptureFrame previous, ScrollCaptureFrame current, RowSamples a, RowSamples b,
        Candidate candidate, int top, int footer, ScrollCaptureDynamicMask? am, ScrollCaptureDynamicMask? bm, CancellationToken token) =>
        candidate.Valid ? Evaluate(a, b, candidate.Shift, top, footer, am, bm, previous, current, token) : Candidate.Empty;

    // 아주 가까운 오차의 다른 이동 후보를 하나의 확정 위치로 추측하지 않습니다.
    private static bool IsUnique(Candidate best, Candidate second) =>
        best.Valid && (!second.Valid || second.Score - best.Score > MinimumCandidateGap);

    // 고정 상하단은 작은 행 표본의 같은 위치 일치로만 탐지합니다.
    private static int EqualEdgeRows(RowSamples a, RowSamples b, bool bottom, CancellationToken token)
    {
        var rows = 0;
        for (; rows < a.Height; rows++)
        {
            token.ThrowIfCancellationRequested();
            var y = bottom ? a.Height - 1 - rows : rows;
            var equal = 0;
            for (var col = 0; col < a.Columns; col++)
                if (ColorError(a.Colors[y * a.Columns + col], b.Colors[y * b.Columns + col]) <= 3) equal++;
            if (equal < a.Columns * 0.98) break;
        }
        return rows;
    }

    // 원시 프레임의 수명을 늘리지 않는 약한 키에 행 표본을 한 번 보관합니다.
    private RowSamples GetSamples(ScrollCaptureFrame frame, CancellationToken token)
    {
        if (cache.TryGetValue(frame, out var existing)) return existing;
        var created = RowSamples.Create(frame, token);
        return cache.GetValue(frame, _ => created);
    }

    // 호환 마스크가 있으면 띠 선택 정보량에서도 동적 표본을 제외합니다.
    private static RowSamples ApplyMask(RowSamples samples, ScrollCaptureDynamicMask? mask, CancellationToken token)
    {
        if (mask is null || mask.DynamicBlockCount == 0) return samples;
        var info = new byte[samples.Information.Length];
        var totals = new int[samples.Height + 1];
        for (var y = 0; y < samples.Height; y++)
        {
            token.ThrowIfCancellationRequested();
            var count = 0;
            for (var col = 0; col < samples.Columns; col++)
            {
                var index = y * samples.Columns + col;
                if (samples.Information[index] != 0 && !mask.IsDynamicAtPixel(samples.X[col], y))
                { info[index] = 1; count++; }
            }
            totals[y + 1] = totals[y] + count;
        }
        return samples with { Information = info, RowTotals = totals };
    }

    // 같은 위치에 고정된 사이드바가 좁은 본문의 이동을 정지로 덮지 않게 합니다.
    private static void SelectChangingColumns(ref RowSamples a, ref RowSamples b, CancellationToken token)
    {
        var changing = new bool[a.Columns];
        var active = 0;
        for (var col = 0; col < a.Columns; col++)
        {
            token.ThrowIfCancellationRequested();
            var count = 0;
            for (var y = 0; y < a.Height; y++)
            {
                var index = y * a.Columns + col;
                if ((a.Information[index] != 0 || b.Information[index] != 0) && ColorError(a.Colors[index], b.Colors[index]) > 24) count++;
            }
            if (count >= Math.Max(2, a.Height / 100)) { changing[col] = true; active++; }
        }
        if (active == 0 || active == a.Columns) return;
        a = RestrictColumns(a, changing, token);
        b = RestrictColumns(b, changing, token);
    }

    // 색 표본은 공유하면서 현재 비교에서 사용할 열의 정보량만 구성합니다.
    private static RowSamples RestrictColumns(RowSamples samples, bool[] changing, CancellationToken token)
    {
        var info = new byte[samples.Information.Length];
        var totals = new int[samples.Height + 1];
        for (var y = 0; y < samples.Height; y++)
        {
            token.ThrowIfCancellationRequested();
            var count = 0;
            for (var col = 0; col < samples.Columns; col++)
            {
                var index = y * samples.Columns + col;
                if (changing[col]) { info[index] = samples.Information[index]; count += info[index]; }
            }
            totals[y + 1] = totals[y] + count;
        }
        return samples with { Information = info, RowTotals = totals };
    }

    // 겹침 높이는 전체 프레임 기준으로 반환해 기존 PNG 합성과 호환합니다.
    private static ScrollCaptureOverlapResult Result(ScrollCaptureOverlapStatus status, int height, Candidate best,
        Candidate second, int footer) => new(status, height - best.Shift, best.Score, second.Score, footer,
            bestCandidateOverlapHeight: height - best.Shift, comparableFeatureCount: best.Count);

    // 불확실한 후보는 높이 누적에 사용할 수 없는 결과로 전달합니다.
    private static ScrollCaptureOverlapResult Uncertain(ScrollCaptureOverlapFailureReason reason, int height,
        Candidate best, Candidate second) => new(ScrollCaptureOverlapStatus.Uncertain, 0, best.Score, second.Score,
            failureReason: reason, bestCandidateOverlapHeight: best.Valid ? height - best.Shift : 0, comparableFeatureCount: best.Count);

    // 크기·마스크·취소를 비교 전에 검증합니다.
    private static void Validate(ScrollCaptureFrame a, ScrollCaptureFrame b, ScrollCaptureDynamicMask? am,
        ScrollCaptureDynamicMask? bm, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(a); ArgumentNullException.ThrowIfNull(b);
        if (a.Width != b.Width || a.Height != b.Height) throw new ArgumentException("비교할 프레임의 크기가 같아야 합니다.");
        if ((am is not null && (am.Width != a.Width || am.Height != a.Height)) ||
            (bm is not null && (bm.Width != b.Width || bm.Height != b.Height)))
            throw new ArgumentException("마스크 크기가 프레임과 같아야 합니다.");
    }

    // 알파를 제외한 원본 RGB를 압축 없는 정수 표본으로 읽습니다.
    private static uint ReadColor(ReadOnlySpan<byte> pixels, int offset) =>
        (uint)(pixels[offset] | pixels[offset + 1] << 8 | pixels[offset + 2] << 16);

    // RGB 채널 차이를 정수로 누적해 후보마다 부동소수 배열을 만들지 않습니다.
    private static int ColorError(uint a, uint b) =>
        Math.Abs((int)(a & 255) - (int)(b & 255)) +
        Math.Abs((int)((a >> 8) & 255) - (int)((b >> 8) & 255)) +
        Math.Abs((int)(a >> 16) - (int)(b >> 16));

    private readonly record struct Candidate(int Shift, double Score, int Count)
    {
        public bool Valid => Count > 0 && double.IsFinite(Score);
        public static Candidate Empty => new(-1, double.PositiveInfinity, 0);
    }

    private sealed record RowSamples(int Height, int Columns, int[] X, uint[] Colors, byte[] Information, int[] RowTotals)
    {
        // 가로 최대 96개 원본 표본과 국소 경계를 프레임당 한 번 계산합니다.
        public static RowSamples Create(ScrollCaptureFrame frame, CancellationToken token)
        {
            var margin = Math.Min(frame.Width / 20, 16);
            var columns = Math.Min(MaximumColumns, frame.Width - margin * 2);
            var xs = new int[columns];
            for (var col = 0; col < columns; col++)
                xs[col] = margin + (frame.Width - margin * 2 - 1) * col / Math.Max(1, columns - 1);
            var colors = new uint[columns * frame.Height];
            var info = new byte[colors.Length];
            var totals = new int[frame.Height + 1];
            var pixels = frame.Bgra32Pixels.Span;
            for (var y = 0; y < frame.Height; y++)
            {
                token.ThrowIfCancellationRequested();
                var count = 0;
                for (var col = 0; col < columns; col++)
                {
                    var offset = (y * frame.Width + xs[col]) * 4;
                    var color = ReadColor(pixels, offset);
                    colors[y * columns + col] = color;
                    var left = ReadColor(pixels, (y * frame.Width + Math.Max(0, xs[col] - 1)) * 4);
                    var above = ReadColor(pixels, (Math.Max(0, y - 1) * frame.Width + xs[col]) * 4);
                    if (Math.Max(ColorError(color, left), ColorError(color, above)) >= 8)
                    { info[y * columns + col] = 1; count++; }
                }
                totals[y + 1] = totals[y] + count;
            }
            return new(frame.Height, columns, xs, colors, info, totals);
        }
    }
}
