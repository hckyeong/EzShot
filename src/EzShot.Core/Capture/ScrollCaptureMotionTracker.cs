namespace EzShot.Core.Capture;

public enum ScrollCaptureMotionKind { Unknown, Moved, Stationary }

/// <summary>마지막 확정 원시 화면을 기준으로 확인한 본문 이동과 정지 근거입니다.</summary>
public sealed record ScrollCaptureMotionEvidence(ScrollCaptureMotionKind Kind, int Displacement,
    int SupportingRegions, int SupportingBands, int TrackedRegions, int StationaryRegions,
    int AmbiguousRegions, string Reason);

internal readonly record struct ScrollCaptureMotionAnchor(int X, int Y, bool Tracked);
internal sealed record ScrollCaptureMotionAnalysis(ScrollCaptureMotionEvidence Evidence,
    ScrollCaptureMotionAnchor[] Anchors);

/// <summary>정보가 있는 원본 구간의 세로 이동을 찾고 실제 이동 구간만 정지 판정에 이어받습니다.</summary>
internal sealed class ScrollCaptureMotionTracker
{
    private const int Bands = 8, Columns = 12, Width = 16, Height = 12;
    private const int MaximumAnchors = Bands * Columns;
    // 좌표·투표·검증 결과와 이전 본문 좌표를 포함한 보수적인 작업 예약입니다.
    internal const long MaximumWorkingBytes = 64 * 1024;
    private ScrollCaptureMotionAnchor[] body = [];

    private readonly record struct Match(ScrollCaptureMotionAnchor Anchor, int Displacement, int Band);

    // 확정되지 않은 후보는 상태를 바꾸지 않고 원시 이동 근거만 반환합니다.
    internal ScrollCaptureMotionAnalysis Analyze(ScrollCaptureFrame previous, ScrollCaptureFrame current,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (previous.Width != current.Width || previous.Height != current.Height)
            throw new ArgumentException("본문 이동 비교의 원시 화면 크기가 다릅니다.");
        if (current.Width < Width || current.Height < Height * 2)
            return Unknown("정보 구간을 배치할 화면 크기 부족");
        var anchors = SelectAnchors(previous, body, previous.Height, token);
        Span<Match> matches = stackalloc Match[MaximumAnchors];
        var count = 0;
        var ambiguous = 0;
        var tracked = 0;
        var trackedZero = 0;
        var trackedPositive = 0;
        var zero = 0;
        var positive = 0;
        var zeroBands = 0;
        foreach (var anchor in anchors)
        {
            token.ThrowIfCancellationRequested();
            if (anchor.Tracked) tracked++;
            var displacement = FindDisplacement(previous, current, anchor, token);
            if (displacement == -2) ambiguous++;
            if (displacement < 0) continue;
            // 큰 이동의 짧은 겹침에서도 서로 떨어진 행을 구분하도록 실제 겹침 높이로 나눕니다.
            var band = Math.Min(Bands - 1, (anchor.Y - displacement) * Bands / (previous.Height - displacement));
            matches[count++] = new(anchor, displacement, band);
            if (displacement == 0)
            {
                zero++;
                if (anchor.Tracked || body.Length == 0) zeroBands |= 1 << band;
                if (anchor.Tracked) trackedZero++;
            }
            else
            {
                positive++;
                if (anchor.Tracked) trackedPositive++;
            }
        }

        var bestD = -1;
        var bestCount = 0;
        var bestBands = 0;
        var competing = false;
        for (var i = 0; i < count; i++)
        {
            var d = matches[i].Displacement;
            if (d == 0 || d == bestD) continue;
            var supporting = 0;
            var bands = 0;
            for (var j = 0; j < count; j++)
                if (matches[j].Displacement == d) { supporting++; bands |= 1 << matches[j].Band; }
            var bandCount = System.Numerics.BitOperations.PopCount((uint)bands);
            if (supporting < 4 || bandCount < 2) continue;
            if (bestD >= 0) competing = true;
            if (supporting > bestCount) { bestD = d; bestCount = supporting; bestBands = bandCount; }
        }

        if (!competing && bestD > 0 && bestCount * 4 >= (positive + trackedZero) * 3)
        {
            var accepted = new ScrollCaptureMotionAnchor[bestCount];
            var index = 0;
            for (var i = 0; i < count; i++)
                if (matches[i].Displacement == bestD)
                    accepted[index++] = matches[i].Anchor with { Y = matches[i].Anchor.Y - bestD, Tracked = true };
            return new(new(ScrollCaptureMotionKind.Moved, bestD, bestCount, bestBands,
                tracked, trackedZero, ambiguous, "독립 원시 구간의 양수 이동 확인"), accepted);
        }

        var stationary = body.Length == 0 ? zero : trackedZero;
        var stationaryBands = System.Numerics.BitOperations.PopCount((uint)zeroBands);
        if (bestD < 0 && trackedPositive == 0 && positive == 0 && stationary >= 4 && stationaryBands >= 2 &&
            (body.Length == 0 || trackedZero * 4 >= tracked * 3))
            return new(new(ScrollCaptureMotionKind.Stationary, 0, stationary, stationaryBands,
                tracked, stationary, ambiguous, body.Length == 0 ? "첫 화면 이동 이력 없음" : "이전에 이동한 본문 구간의 정지 확인"), []);

        return new(new(ScrollCaptureMotionKind.Unknown, 0, bestCount, bestBands, tracked,
            trackedZero, ambiguous, competing ? "서로 다른 본문 이동 후보 충돌" :
            ambiguous > 0 ? "반복 또는 인접 이동 후보를 구별하지 못함" : "독립 본문 이동·정지 근거 부족"), []);
    }

    // 합성 성공 뒤에만 다음 원시 화면의 본문 좌표를 확정합니다.
    internal void Commit(ScrollCaptureMotionAnalysis analysis) => body = analysis.Anchors;

    // 기존 공개 합성 경로로 기준이 바뀌면 검증되지 않은 본문 이력을 제거합니다.
    internal void Reset() => body = [];

    // 원시에서 찾은 이동 구간이 누적 끝의 같은 위치에서도 맞는지 별도로 검증합니다.
    internal static bool VerifyAccumulated(ScrollCaptureFrame accumulated, ScrollCaptureFrame previousRaw,
        ScrollCaptureFrame current, ScrollCaptureMotionAnalysis analysis, int ignoreBottom, CancellationToken token)
    {
        var supporting = 0;
        var bands = 0;
        var eligible = 0;
        var d = analysis.Evidence.Displacement;
        var offset = accumulated.Height - current.Height;
        var overlap = current.Height - ignoreBottom - d;
        if (overlap < Height * 2) return false;
        // 복사 경계 앞의 실제 겹침에 검증 구간을 다시 배치해 큰 이동의 좁은 겹침도 확인합니다.
        var anchors = SelectAnchors(current, [], overlap, token);
        foreach (var anchor in anchors)
        {
            token.ThrowIfCancellationRequested();
            var moved = ComparePatch(previousRaw, current, anchor.X, anchor.Y + d, anchor.Y, false);
            if (moved < 0) continue;
            var stationary = ComparePatch(previousRaw, current, anchor.X, anchor.Y, anchor.Y, false);
            if (stationary >= 0 && stationary <= moved) continue;
            eligible++;
            if (ComparePatch(accumulated, current, anchor.X, offset + anchor.Y + d, anchor.Y, false) < 0) continue;
            supporting++;
            bands |= 1 << Math.Min(Bands - 1, anchor.Y * Bands / overlap);
        }
        return supporting >= 4 && System.Numerics.BitOperations.PopCount((uint)bands) >= 2 && supporting * 4 >= eligible * 3;
    }

    // 기존 본문 좌표를 우선 배치하고 나머지 격자 안에서는 세로 경계가 가장 뚜렷한 구간을 고릅니다.
    private static ScrollCaptureMotionAnchor[] SelectAnchors(ScrollCaptureFrame frame,
        ReadOnlySpan<ScrollCaptureMotionAnchor> trackedAnchors, int selectionHeight, CancellationToken token)
    {
        var slots = new ScrollCaptureMotionAnchor?[MaximumAnchors];
        var columns = Math.Min(Columns, frame.Width / Width);
        var bands = Math.Min(Bands, selectionHeight / Height);
        foreach (var anchor in trackedAnchors)
        {
            if (anchor.Y < 0 || anchor.Y + Height > selectionHeight) continue;
            var band = Math.Min(bands - 1, anchor.Y * bands / selectionHeight);
            var column = Math.Min(columns - 1, anchor.X * columns / frame.Width);
            slots[band * Columns + column] ??= anchor;
        }
        for (var band = 0; band < bands; band++)
        for (var column = 0; column < columns; column++)
        {
            token.ThrowIfCancellationRequested();
            var slot = band * Columns + column;
            if (slots[slot] is not null) continue;
            var left = column * frame.Width / columns;
            var right = (column + 1) * frame.Width / columns - Width + 1;
            var top = band * selectionHeight / bands;
            var bottom = (band + 1) * selectionHeight / bands - Height + 1;
            var best = 7;
            for (var y = top; y < bottom; y += 2)
            {
                token.ThrowIfCancellationRequested();
                for (var x = left; x < right; x += 4)
                {
                    var information = VerticalInformation(frame, x, y);
                    if (information <= best) continue;
                    best = information;
                    slots[slot] = new(x, y, false);
                }
            }
        }
        return slots.Where(anchor => anchor.HasValue).Select(anchor => anchor!.Value).ToArray();
    }

    // 빈 배경과 수직으로 같은 무늬를 제외하도록 세로 색상 변화량을 계산합니다.
    private static int VerticalInformation(ScrollCaptureFrame frame, int x, int y)
    {
        var pixels = frame.Bgra32Pixels.Span;
        var information = 0;
        for (var dx = 0; dx < Width; dx += 4)
        for (var row = 0; row < Height - 1; row += 5)
        {
            var index = ((y + row) * frame.Width + x + dx) * 4;
            var below = index + frame.Width * 4;
            for (var channel = 0; channel < 3; channel++)
                information += Math.Abs(pixels[index + channel] - pixels[below + channel]);
        }
        return information;
    }

    // 0과 모든 유효 양수 이동을 비교하고 독립 원본 블록에서도 유일한 후보만 반환합니다.
    private static int FindDisplacement(ScrollCaptureFrame previous, ScrollCaptureFrame current,
        ScrollCaptureMotionAnchor anchor, CancellationToken token)
    {
        var best = double.PositiveInfinity;
        var runner = double.PositiveInfinity;
        var bestD = -1;
        var maximum = Math.Min(anchor.Y, current.Height - 24);
        for (var d = 0; d <= maximum; d++)
        {
            if ((d & 31) == 0) token.ThrowIfCancellationRequested();
            if (ComparePatch(previous, current, anchor.X, anchor.Y, anchor.Y - d, true) < 0) continue;
            var error = ComparePatch(previous, current, anchor.X, anchor.Y, anchor.Y - d, false);
            if (error < 0) continue;
            if (error < best) { runner = best; best = error; bestD = d; }
            else runner = Math.Min(runner, error);
            if (best == 0 && runner == 0) return -2;
        }
        if (bestD < 0) return -1;
        // 색상 변화로 여러 위치가 허용 오차 안에 들어오면 평균 오차가 낮다는 이유만으로 이동을 확정하지 않습니다.
        if (best > 0 && double.IsFinite(runner)) return -2;
        return runner - best < 0.1 ? -2 : bestD;
    }

    // 성긴 생성 표본과 별도 행의 검증 픽셀에 평균 RGB 오차와 큰 오차 비율을 함께 적용합니다.
    private static double ComparePatch(ScrollCaptureFrame previous, ScrollCaptureFrame current,
        int x, int previousY, int currentY, bool sample)
    {
        var before = previous.Bgra32Pixels.Span;
        var after = current.Bgra32Pixels.Span;
        var sum = 0;
        var large = 0;
        var count = sample ? 12 : Width * Height;
        for (var row = 0; row < Height; row++)
        {
            var sampleRow = row is 0 or 5 or 11;
            if (sample && !sampleRow) continue;
            for (var dx = 0; dx < Width; dx += sample ? 5 : 1)
            {
                var a = ((previousY + row) * previous.Width + x + dx) * 4;
                var b = ((currentY + row) * current.Width + x + dx) * 4;
                var blue = Math.Abs(before[a] - after[b]);
                var green = Math.Abs(before[a + 1] - after[b + 1]);
                var red = Math.Abs(before[a + 2] - after[b + 2]);
                sum += blue + green + red;
                if (Math.Max(blue, Math.Max(green, red)) > 6) large++;
                if (sum > count * 3 * 2 || large * 50 > count) return -1;
            }
        }
        return (double)sum / (count * 3);
    }

    // 비교할 화면 정보가 없는 경우 구조화된 미확정 결과를 반환합니다.
    private static ScrollCaptureMotionAnalysis Unknown(string reason) =>
        new(new(ScrollCaptureMotionKind.Unknown, 0, 0, 0, 0, 0, 0, reason), []);
}
