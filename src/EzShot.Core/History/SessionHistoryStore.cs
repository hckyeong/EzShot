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
