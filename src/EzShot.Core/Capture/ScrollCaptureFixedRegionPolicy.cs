namespace EzShot.Core.Capture;

/// <summary>
/// 프레임 전환마다 검출한 고정 영역을 안전하게 합성할 수 있는지 판단합니다.
/// </summary>
public static class ScrollCaptureFixedRegionPolicy
{
    // 화면별 하단 보류 구간을 다음 화면으로 복원하고 마지막 하단만 남기는 합성 좌표를 계산합니다.
    public static IReadOnlyList<ScrollCaptureStitchSegment> CreateStitchSegments(int frameHeight,
        IReadOnlyList<int> overlapHeights, IReadOnlyList<int> bottomReservations)
    {
        ArgumentNullException.ThrowIfNull(overlapHeights);
        ArgumentNullException.ThrowIfNull(bottomReservations);
        if (frameHeight <= 0) throw new ArgumentOutOfRangeException(nameof(frameHeight));
        if (bottomReservations.Count == 0 || overlapHeights.Count != bottomReservations.Count - 1)
            throw new ArgumentException("프레임별 하단 정보 수와 겹침 정보 수가 일치하지 않습니다.");
        var segments = new List<ScrollCaptureStitchSegment>(bottomReservations.Count + 1);
        var offset = 0;
        var coveredEnd = 0;
        for (var index = 0; index < bottomReservations.Count; index++)
        {
            var bottom = bottomReservations[index];
            if (bottom < 0 || bottom >= frameHeight) throw new ArgumentOutOfRangeException(nameof(bottomReservations));
            if (index > 0)
            {
                var overlap = overlapHeights[index - 1];
                if (overlap < 0 || overlap >= frameHeight) throw new ArgumentOutOfRangeException(nameof(overlapHeights));
                offset = checked(offset + frameHeight - overlap);
            }
            if (offset > coveredEnd)
                throw new InvalidOperationException($"하단에 가려진 {offset - coveredEnd}px 구간이 다음 화면에도 없어 연결할 수 없습니다.");
            var bodyEnd = checked(offset + frameHeight - bottom);
            if (bodyEnd > coveredEnd)
            {
                segments.Add(new(index, coveredEnd - offset, coveredEnd, bodyEnd - coveredEnd));
                coveredEnd = bodyEnd;
            }
        }
        var lastBottom = bottomReservations[^1];
        if (lastBottom > 0)
            segments.Add(new(bottomReservations.Count - 1, frameHeight - lastBottom,
                checked(offset + frameHeight - lastBottom), lastBottom));
        return segments;
    }

    public static int ResolveConsistentFooterHeight(IReadOnlyList<int> detectedHeights)
    {
        ArgumentNullException.ThrowIfNull(detectedHeights);

        if (detectedHeights.Count == 0 || detectedHeights.All(height => height == 0))
        {
            return 0;
        }

        if (detectedHeights.Any(height => height <= 0))
        {
            throw new InvalidOperationException(
                "캡처 도중 고정 하단 영역이 나타나거나 사라져 안전하게 합성할 수 없습니다.");
        }

        var orderedHeights = detectedHeights.OrderBy(height => height).ToArray();
        if (orderedHeights[^1] - orderedHeights[0] > 2)
        {
            throw new InvalidOperationException("고정 하단 영역 높이가 프레임마다 달라 안전하게 합성할 수 없습니다.");
        }

        return orderedHeights[orderedHeights.Length / 2];
    }
}

/// <summary>원본 프레임에서 최종 PNG로 복사할 연속 행 구간입니다.</summary>
public readonly record struct ScrollCaptureStitchSegment(int FrameIndex, int SourceY, int DestinationY, int Height);
