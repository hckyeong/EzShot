using System.Collections.ObjectModel;

namespace EzShot.Core.History;

public sealed class SessionHistoryStore
{
    private readonly ObservableCollection<ScreenshotHistoryItem> _items = new();

    public ReadOnlyObservableCollection<ScreenshotHistoryItem> Items { get; }

    public SessionHistoryStore()
    {
        Items = new ReadOnlyObservableCollection<ScreenshotHistoryItem>(_items);
    }

    public void Add(ScreenshotHistoryItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        _items.Insert(0, item);
    }

    // 기록의 원본·식별자·순서를 유지하며 확정 편집 결과만 독립 복사하여 교체합니다.
    public ScreenshotHistoryItem? UpdateEditedImage(Guid id, byte[]? editedPngBytes)
    {
        if (editedPngBytes is { Length: 0 })
            throw new ArgumentException("편집 이미지가 비어 있습니다.", nameof(editedPngBytes));

        for (var index = 0; index < _items.Count; index++)
        {
            if (_items[index].Id != id) continue;
            var updated = _items[index] with { EditedPngBytes = editedPngBytes?.ToArray() };
            _items[index] = updated;
            return updated;
        }
        return null;
    }

    public void RemoveMany(IEnumerable<ScreenshotHistoryItem?> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        var idsToRemove = items
            .Where(item => item is not null)
            .Select(item => item!.Id)
            .ToHashSet();

        if (idsToRemove.Count == 0)
        {
            return;
        }

        for (var index = _items.Count - 1; index >= 0; index--)
        {
            if (idsToRemove.Contains(_items[index].Id))
            {
                _items.RemoveAt(index);
            }
        }
    }

    public void Clear()
    {
        _items.Clear();
    }
}
