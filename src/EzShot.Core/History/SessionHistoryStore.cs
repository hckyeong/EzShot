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

    public void Clear()
    {
        _items.Clear();
    }
}
