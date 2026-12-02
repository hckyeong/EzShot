using EzShot.NativeBridge;

namespace EzShot.Core.VideoEditing;

// 완성 프레임 인덱스는 Rust가 소유하고 공개 API는 기존 호출 형식을 유지합니다.
public sealed class VideoPreviewFrameIndex : IDisposable
{
    private readonly NativeFrameIndex _native = new();
    public int PageCount => checked((int)_native.Query(false));

    // 완성 프레임을 Rust 페이지에 등록합니다.
    public void Add(long frame) => _native.Change(frame,true);
    // 삭제된 프레임을 해제하고 빈 페이지도 반환합니다.
    public void Remove(long frame) => _native.Change(frame,false);
    // 지정 범위의 첫 미완성 프레임을 Rust 비트맵에서 찾습니다.
    public long NextMissingFrame(long start,long endExclusive) => _native.Query(true,start,endExclusive);
    // 호출 시점의 독립적인 페이지 배열을 반환합니다.
    public KeyValuePair<long,ulong[]>[] Capture() => _native.Capture();
    // 기존 입력 정렬 동작을 보존하고 구간 병합은 Rust에서 수행합니다.
    public static IEnumerable<(long Start,long EndExclusive)> Merge(KeyValuePair<long,ulong[]>[] pages)
    {
        Array.Sort(pages,(left,right)=>left.Key.CompareTo(right.Key));
        foreach(var range in NativeFrameIndex.Merge(pages)) yield return range;
    }
    // 인덱스가 교체되거나 편집창이 종료될 때 네이티브 메모리를 즉시 반환합니다.
    public void Dispose() => _native.Dispose();
}