using System.Numerics;

namespace EzShot.Core.VideoEditing;

// 완성 프레임이 있는 4096프레임 페이지에만 비트맵을 할당합니다.
internal sealed class ManagedFrameIndexReference
{
    private readonly Dictionary<long, ulong[]> _pages = [];
    public int PageCount => _pages.Count;

    // 완성된 프레임의 비트를 등록합니다.
    public void Add(long frame)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(frame);
        var page = frame >> 12;
        if (!_pages.TryGetValue(page, out var bits)) _pages.Add(page, bits = new ulong[64]);
        bits[(frame & 4095) >> 6] |= 1UL << (int)(frame & 63);
    }

    // 삭제된 프레임의 비트를 지우고 빈 페이지를 반환합니다.
    public void Remove(long frame)
    {
        if (!_pages.TryGetValue(frame >> 12, out var bits)) return;
        bits[(frame & 4095) >> 6] &= ~(1UL << (int)(frame & 63));
        if (Array.TrueForAll(bits, value => value == 0)) _pages.Remove(frame >> 12);
    }

    // 워드 단위로 건너뛰며 지정 구간의 첫 미완성 프레임을 찾습니다.
    public long NextMissingFrame(long start, long endExclusive)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        var cursor = start;
        while (cursor < endExclusive)
        {
            if (!_pages.TryGetValue(cursor >> 12, out var bits)) return cursor;
            var missing = ~bits[(cursor & 4095) >> 6] & (ulong.MaxValue << (int)(cursor & 63));
            if (missing != 0) return Math.Min(endExclusive, (cursor & ~63L) + BitOperations.TrailingZeroCount(missing));
            if (cursor > long.MaxValue - 64) return endExclusive;
            cursor = (cursor & ~63L) + 64;
        }
        return endExclusive;
    }

    // 잠금 안에서 작은 페이지 배열만 복사하여 외부 병합에 전달합니다.
    public KeyValuePair<long, ulong[]>[] Capture() => _pages.Select(page =>
        new KeyValuePair<long, ulong[]>(page.Key, (ulong[])page.Value.Clone())).ToArray();

    // 복사한 페이지를 정렬한 뒤 연속 비트를 한 번에 건너뛰며 구간을 병합합니다.
    public static IEnumerable<(long Start, long EndExclusive)> Merge(KeyValuePair<long, ulong[]>[] pages)
    {
        Array.Sort(pages, (left, right) => left.Key.CompareTo(right.Key));
        long start = -1, end = -1;
        foreach (var page in pages)
        for (var word = 0; word < 64; word++)
        {
            var bits = page.Value[word];
            while (bits != 0)
            {
                var offset = BitOperations.TrailingZeroCount(bits);
                var length = BitOperations.TrailingZeroCount(~(bits >> offset));
                var frame = (page.Key << 12) + word * 64 + offset;
                var next = offset + length;
                bits = next >= 64 ? 0 : bits & (ulong.MaxValue << next);
                if (frame == end) { end += length; continue; }
                if (start >= 0) yield return (start, end);
                start = frame; end = frame + length;
            }
        }
        if (start >= 0) yield return (start, end);
    }
}
