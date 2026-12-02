using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.VideoLibrary;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.Tests.VideoLibrary;

public sealed class NativeLibraryCatalogTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "EzShot-native-catalog-tests", Guid.NewGuid().ToString("N"));

    // 사용자 데이터와 분리한 목록·파일 검사 경로를 생성합니다.
    public NativeLibraryCatalogTests() => Directory.CreateDirectory(_root);

    // 조회에 필요한 최소 목록 DTO를 서로 다른 원본 경로로 만듭니다.
    private NativeLibraryItem Item(int ownership = 0, bool removed = false, bool deleted = false) =>
        new(Guid.NewGuid(), ownership, removed, deleted, 0, Path.Combine(_root, Guid.NewGuid().ToString("N") + ".mkv"), null);

    // 준비·공개 단계를 분리한 실제 네이티브 목록 교체를 수행합니다.
    private static void Publish(NativeLibraryCatalog catalog, params NativeLibraryItem[] items)
    {
        using var prepared = catalog.Prepare(items);
        catalog.Publish(prepared);
    }

    // 중복·취소된 준비와 미확정 변경 계획이 현재 상태를 바꾸지 않음을 확인합니다.
    [Fact]
    public void PreparationAndPlansDoNotPublishPrematurely()
    {
        using var catalog = new NativeLibraryCatalog();
        var item = Item();
        Publish(catalog, item);
        using (catalog.Prepare([Item()])) { }
        Assert.True(catalog.Query(NativeLibraryQueryKind.Exists, item.Id));
        Assert.Throws<InvalidDataException>(() => catalog.Prepare([item, item]));
        Assert.True(catalog.Query(NativeLibraryQueryKind.Exists, item.Id));
        var plan = catalog.Plan(NativeLibraryPlanKind.Tombstone, item.Id);
        Assert.Equal(3u, Assert.Single(plan.Choices).Flags);
        Assert.Empty(catalog.Plan(NativeLibraryPlanKind.Deleted).Choices);
        using var lease = catalog.Acquire(item.Id);
        Assert.Throws<InvalidOperationException>(() => catalog.ReserveDeletion(item.Id, true, false));
    }

    // 새 스냅샷을 공개해도 이전 사용권은 유지하며 제외한 외부 항목의 새 사용만 막습니다.
    [Fact]
    public void PublishingPreservesExistingLeases()
    {
        using var catalog = new NativeLibraryCatalog();
        var item = Item(1);
        Publish(catalog, item);
        var lease = catalog.Acquire(item.Id);
        Publish(catalog, item with { Removed = true }, Item());
        Assert.Throws<InvalidOperationException>(() => catalog.Acquire(item.Id));
        Assert.Throws<InvalidOperationException>(() => catalog.ReserveDeletion(item.Id, false, false));
        lease.Dispose();
        lease.Dispose();
        Assert.Equal(0, catalog.ReserveDeletion(item.Id, false, false));
        catalog.ReleaseDeletion(item.Id);
    }

    // 동시에 사용권과 삭제 예약을 요청하면 서로 배타적으로 한쪽만 성공해야 합니다.
    [Fact]
    public async Task LeaseAndDeletionReservationAreMutuallyExclusive()
    {
        using var catalog = new NativeLibraryCatalog();
        var item = Item();
        Publish(catalog, item);
        for (var iteration = 0; iteration < 24; iteration++)
        {
            using var start = new ManualResetEventSlim();
            IDisposable? lease = null;
            var reserved = false;
            var acquire = Task.Run(() =>
            {
                start.Wait();
                return Record.Exception(() => lease = catalog.Acquire(item.Id));
            });
            var deletion = Task.Run(() =>
            {
                start.Wait();
                return Record.Exception(() => reserved = catalog.ReserveDeletion(item.Id, true, false) >= 0);
            });
            start.Set();
            var results = await Task.WhenAll(acquire, deletion);
            Assert.Single(results.Where(error => error is null));
            Assert.IsType<InvalidOperationException>(Assert.Single(results.Where(error => error is not null)));
            lease?.Dispose();
            if (reserved) catalog.ReleaseDeletion(item.Id);
        }
        using var finalLease = catalog.Acquire(item.Id);
    }

    // 세션 예약은 진행 중 사용권을 거부하고 목록이 비워져도 기존 예약을 해제할 수 있습니다.
    [Fact]
    public void SessionReservationsSurviveSnapshotChanges()
    {
        using var catalog = new NativeLibraryCatalog();
        var item = Item();
        Publish(catalog, item, Item(1));
        using (var lease = catalog.Acquire(item.Id)) Assert.Throws<InvalidOperationException>(catalog.ReserveAll);
        catalog.ReserveAll();
        Assert.Throws<InvalidOperationException>(() => catalog.Acquire(item.Id));
        Publish(catalog);
        catalog.ReleaseAll();
        Publish(catalog, item);
        using var restoredLease = catalog.Acquire(item.Id);
    }

    // 삭제·외부 제외·누락 제외 필터와 원본 목록 순서를 기존 조건식과 비교합니다.
    [Fact]
    public void PlanFiltersAndFlagsMatchOriginalPolicy()
    {
        using var catalog = new NativeLibraryCatalog();
        var entries = Enumerable.Range(0, 160).Select(index => (index % 5) switch
        {
            0 => Item(), 1 => Item(1), 2 => Item(1, true), 3 => Item(0, true, true), _ => Item(0, true)
        }).ToArray();
        Publish(catalog, entries);
        Assert.Equal(entries.Where(item => item.Deleted).Select(item => item.Id),
            catalog.Plan(NativeLibraryPlanKind.Deleted).Choices.Select(item => item.Id));
        Assert.Equal(entries.Where(item => item.Deleted || item.Ownership == 1 && item.Removed).Select(item => item.Id),
            catalog.Plan(NativeLibraryPlanKind.TimelineRemoved).Choices.Select(item => item.Id));
        Assert.Equal(entries.Where(item => item.Ownership == 0 && !item.Deleted).Select(item => item.Id),
            catalog.Plan(NativeLibraryPlanKind.LiveManaged).Choices.Select(item => item.Id));
        var target = entries[1];
        var removed = catalog.Plan(NativeLibraryPlanKind.RemoveExternal, target.Id);
        Assert.Equal(1, removed.Target);
        Assert.Equal(entries.Select(item => item.Id), removed.Choices.Select(item => item.Id));
        Assert.Equal(1u, removed.Choices[1].Flags);
        Assert.Equal(entries.Where(item => item.Id != target.Id).Select(item => item.Id),
            catalog.Plan(NativeLibraryPlanKind.Erase, target.Id).Choices.Select(item => item.Id));
        Assert.Equal(-1, catalog.Plan(NativeLibraryPlanKind.RemoveExternal, entries[2].Id).Target);
        Assert.Throws<InvalidOperationException>(() => catalog.Plan(NativeLibraryPlanKind.RemoveExternal, entries[0].Id));
        File.WriteAllBytes(entries[0].Video, [1, 2, 3]);
        Assert.Throws<InvalidOperationException>(() => catalog.Plan(NativeLibraryPlanKind.RemoveMissing, entries[0].Id));
        Assert.Equal(1, catalog.Plan(NativeLibraryPlanKind.RemoveMissing, target.Id).Target);
    }

    // 같은 경로를 쓰는 항목의 복구 판단과 용량 중복 제거를 확인합니다.
    [Fact]
    public void SharedPathsRecoveryAndStorageBytesMatchPolicy()
    {
        using var catalog = new NativeLibraryCatalog();
        var first = Item();
        File.WriteAllBytes(first.Video, new byte[37]);
        var second = Item(1) with { Video = first.Video.ToUpperInvariant() };
        var third = Item() with { Video = first.Video.ToUpperInvariant() };
        Publish(catalog, first, second, third);
        Assert.Equal(37, catalog.StorageBytes());
        Assert.True(catalog.Query(NativeLibraryQueryKind.SharesOtherLive, first.Id, first.Video));
        Assert.True(catalog.Query(NativeLibraryQueryKind.RestoreDeletion, Guid.NewGuid(), first.Video));
        Assert.False(catalog.Query(NativeLibraryQueryKind.SharesAny, Guid.NewGuid(), Path.Combine(_root, "없음.mkv")));
        Publish(catalog, first with { Removed = true, Deleted = true });
        Assert.False(catalog.Query(NativeLibraryQueryKind.RestoreDeletion, first.Id, first.Video));
        Assert.Equal(37, catalog.StorageBytes());
    }

    // 항목 하나의 제외로 바뀌지 않은 DTO와 과거 목록 스냅샷을 교체하지 않습니다.
    [Fact]
    public async Task RemovingOneAssetKeepsUnchangedInstancesAndOldSnapshot()
    {
        var store = new VideoLibraryStore(Path.Combine(_root, "library"));
        var first = Item(1);
        var second = Item(1);
        File.WriteAllBytes(first.Video, [1, 2, 3]);
        File.WriteAllBytes(second.Video, [4, 5, 6]);
        var one = await store.AddExternalAsync(new VideoAsset { Id = first.Id, VideoPath = first.Video, Name = "첫 영상", Duration = TimeSpan.FromSeconds(1), Width = 2, Height = 2, FrameRateNumerator = 30 });
        var two = await store.AddExternalAsync(new VideoAsset { Id = second.Id, VideoPath = second.Video, Name = "둘째 영상", Duration = TimeSpan.FromSeconds(1), Width = 2, Height = 2, FrameRateNumerator = 30 });
        var old = store.Assets;
        await store.RemoveExternalFromLibraryAsync(one.Id);
        Assert.Same(two, store.Assets[1]);
        Assert.Same(one, old[0]);
        Assert.False(old[0].RemovedFromLibrary);
        Assert.True(store.Assets[0].RemovedFromLibrary);
    }

    // 이 검사에서 생성한 고유 폴더 범위를 검증한 뒤 정리합니다.
    public void Dispose()
    {
        var allowed = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "EzShot-native-catalog-tests")) + Path.DirectorySeparatorChar;
        var target = Path.GetFullPath(_root);
        if (!target.StartsWith(allowed, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("검사 경로 범위를 벗어났습니다.");
        Directory.Delete(target, true);
    }
}
