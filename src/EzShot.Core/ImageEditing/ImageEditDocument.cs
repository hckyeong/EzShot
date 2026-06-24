namespace EzShot.Core.ImageEditing;

public sealed class ImageEditDocument
{
    private readonly List<ImageEditOperation> _operations = new();
    private readonly Stack<ImageEditDocumentSnapshot> _undoStack = new();
    private readonly Stack<ImageEditDocumentSnapshot> _redoStack = new();

    public IReadOnlyList<ImageEditOperation> Operations => _operations;

    public ImageEditRect? CropRect { get; private set; }

    public bool CanUndo => _undoStack.Count > 0;

    public bool CanRedo => _redoStack.Count > 0;

    public void AddOperation(ImageEditOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        SaveUndoSnapshot();
        _operations.Add(operation);
        _redoStack.Clear();
    }

    public void RemoveOperation(ImageEditOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var index = _operations.IndexOf(operation);
        if (index < 0)
        {
            return;
        }

        SaveUndoSnapshot();
        _operations.RemoveAt(index);
        _redoStack.Clear();
    }

    public void SetCropRect(ImageEditRect cropRect)
    {
        SaveUndoSnapshot();
        CropRect = cropRect;
        _redoStack.Clear();
    }

    public void ClearCropRect()
    {
        if (CropRect is null)
        {
            return;
        }

        SaveUndoSnapshot();
        CropRect = null;
        _redoStack.Clear();
    }

    public void Undo()
    {
        if (!CanUndo)
        {
            return;
        }

        _redoStack.Push(CaptureSnapshot());
        RestoreSnapshot(_undoStack.Pop());
    }

    public void Redo()
    {
        if (!CanRedo)
        {
            return;
        }

        _undoStack.Push(CaptureSnapshot());
        RestoreSnapshot(_redoStack.Pop());
    }

    public void Clear()
    {
        if (_operations.Count == 0 && CropRect is null)
        {
            return;
        }

        SaveUndoSnapshot();
        _operations.Clear();
        CropRect = null;
        _redoStack.Clear();
    }

    public ImageEditDocument CloneCurrentState()
    {
        return Clone(includeUndoHistory: false, includeRedoHistory: false, clearCurrentCrop: false);
    }

    public ImageEditDocument CloneWithHistory()
    {
        return Clone(includeUndoHistory: true, includeRedoHistory: true, clearCurrentCrop: false);
    }

    public ImageEditDocument CloneWithHistoryWithoutCrop()
    {
        return Clone(includeUndoHistory: true, includeRedoHistory: true, clearCurrentCrop: true);
    }

    public ImageEditDocument CloneWithUndoHistoryWithoutCrop()
    {
        return Clone(includeUndoHistory: true, includeRedoHistory: false, clearCurrentCrop: true);
    }

    private void SaveUndoSnapshot()
    {
        _undoStack.Push(CaptureSnapshot());
    }

    private ImageEditDocument Clone(bool includeUndoHistory, bool includeRedoHistory, bool clearCurrentCrop)
    {
        var clone = new ImageEditDocument();
        var currentSnapshot = CloneSnapshot(CaptureSnapshot(), clearCurrentCrop);
        clone.RestoreSnapshot(currentSnapshot);

        if (includeUndoHistory)
        {
            foreach (var snapshot in CompactSnapshots(_undoStack.Reverse(), currentSnapshot, clearCurrentCrop))
            {
                clone._undoStack.Push(snapshot);
            }
        }

        if (includeRedoHistory)
        {
            foreach (var snapshot in CompactSnapshots(_redoStack.Reverse(), currentSnapshot, clearCurrentCrop))
            {
                clone._redoStack.Push(snapshot);
            }
        }

        return clone;
    }

    private ImageEditDocumentSnapshot CaptureSnapshot()
    {
        return new ImageEditDocumentSnapshot(_operations.ToArray(), CropRect);
    }

    private static ImageEditDocumentSnapshot CloneSnapshot(ImageEditDocumentSnapshot snapshot, bool clearCrop)
    {
        return new ImageEditDocumentSnapshot(snapshot.Operations.ToArray(), clearCrop ? null : snapshot.CropRect);
    }

    private static IEnumerable<ImageEditDocumentSnapshot> CompactSnapshots(
        IEnumerable<ImageEditDocumentSnapshot> snapshots,
        ImageEditDocumentSnapshot currentSnapshot,
        bool clearCrop)
    {
        var compacted = new List<ImageEditDocumentSnapshot>();
        foreach (var snapshot in snapshots)
        {
            var cloned = CloneSnapshot(snapshot, clearCrop);
            if (compacted.Count == 0 || !AreEquivalent(compacted[^1], cloned))
            {
                compacted.Add(cloned);
            }
        }

        while (compacted.Count > 0 && AreEquivalent(compacted[^1], currentSnapshot))
        {
            compacted.RemoveAt(compacted.Count - 1);
        }

        return compacted;
    }

    private static bool AreEquivalent(ImageEditDocumentSnapshot first, ImageEditDocumentSnapshot second)
    {
        return first.CropRect == second.CropRect
            && first.Operations.SequenceEqual(second.Operations);
    }

    private void RestoreSnapshot(ImageEditDocumentSnapshot snapshot)
    {
        _operations.Clear();
        _operations.AddRange(snapshot.Operations);
        CropRect = snapshot.CropRect;
    }

    private sealed record ImageEditDocumentSnapshot(
        IReadOnlyList<ImageEditOperation> Operations,
        ImageEditRect? CropRect);
}
