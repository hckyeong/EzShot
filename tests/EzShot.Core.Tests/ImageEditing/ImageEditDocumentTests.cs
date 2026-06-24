using EzShot.Core.ImageEditing;

namespace EzShot.Core.Tests.ImageEditing;

public sealed class ImageEditDocumentTests
{
    [Fact]
    public void AddOperation_AppendsOperationAndClearsRedoStack()
    {
        var document = new ImageEditDocument();
        var first = ImageEditOperation.CreateStroke(
            ImageEditTool.Pen,
            "#FF0000",
            4,
            new[] { new ImageEditPoint(1, 2), new ImageEditPoint(3, 4) });
        var second = ImageEditOperation.CreateRectangle(
            "#00FF00",
            3,
            new ImageEditPoint(10, 10),
            new ImageEditPoint(20, 20));

        document.AddOperation(first);
        document.Undo();
        document.AddOperation(second);

        Assert.Single(document.Operations);
        Assert.Equal(second, document.Operations[0]);
        Assert.False(document.CanRedo);
    }

    [Fact]
    public void UndoAndRedo_MoveOperationsBetweenStacks()
    {
        var document = new ImageEditDocument();
        var operation = ImageEditOperation.CreateArrow(
            "#FFFFFF",
            5,
            new ImageEditPoint(10, 20),
            new ImageEditPoint(100, 120));

        document.AddOperation(operation);
        document.Undo();

        Assert.Empty(document.Operations);
        Assert.True(document.CanRedo);

        document.Redo();

        Assert.Single(document.Operations);
        Assert.Equal(operation, document.Operations[0]);
    }

    [Fact]
    public void SetCropRect_ReplacesCurrentCropAndSupportsUndo()
    {
        var document = new ImageEditDocument();
        var firstCrop = ImageEditRect.FromPoints(new ImageEditPoint(10, 20), new ImageEditPoint(110, 220));
        var secondCrop = ImageEditRect.FromPoints(new ImageEditPoint(30, 40), new ImageEditPoint(230, 240));

        document.SetCropRect(firstCrop);
        document.SetCropRect(secondCrop);

        Assert.Equal(secondCrop, document.CropRect);

        document.Undo();

        Assert.Equal(firstCrop, document.CropRect);
    }

    [Fact]
    public void ClearCropRect_RemovesCropAndSupportsUndo()
    {
        var document = new ImageEditDocument();
        var crop = ImageEditRect.FromPoints(new ImageEditPoint(10, 20), new ImageEditPoint(110, 220));

        document.SetCropRect(crop);
        document.ClearCropRect();

        Assert.Null(document.CropRect);

        document.Undo();

        Assert.Equal(crop, document.CropRect);
    }

    [Fact]
    public void CloneCurrentState_CopiesOperationsAndCropWithoutUndoHistory()
    {
        var document = new ImageEditDocument();
        var operation = ImageEditOperation.CreateRectangle(
            "#00FF00",
            3,
            new ImageEditPoint(20, 20),
            new ImageEditPoint(40, 40));
        var crop = ImageEditRect.FromPoints(new ImageEditPoint(10, 20), new ImageEditPoint(110, 220));

        document.AddOperation(operation);
        document.SetCropRect(crop);

        var clone = document.CloneCurrentState();

        Assert.Single(clone.Operations);
        Assert.Equal(operation, clone.Operations[0]);
        Assert.Equal(crop, clone.CropRect);
        Assert.False(clone.CanUndo);
        Assert.False(clone.CanRedo);
    }

    [Fact]
    public void CloneWithHistory_CopiesCurrentStateAndUndoRedoHistory()
    {
        var document = new ImageEditDocument();
        var first = ImageEditOperation.CreateStroke(
            ImageEditTool.Pen,
            "#FF0000",
            4,
            new[] { new ImageEditPoint(1, 2), new ImageEditPoint(3, 4) });
        var second = ImageEditOperation.CreateRectangle(
            "#00FF00",
            3,
            new ImageEditPoint(10, 10),
            new ImageEditPoint(20, 20));

        document.AddOperation(first);
        document.AddOperation(second);
        document.Undo();

        var clone = document.CloneWithHistory();

        Assert.Single(clone.Operations);
        Assert.Equal(first, clone.Operations[0]);
        Assert.True(clone.CanUndo);
        Assert.True(clone.CanRedo);

        clone.Redo();

        Assert.Equal(2, clone.Operations.Count);
        Assert.Equal(second, clone.Operations[1]);
    }

    [Fact]
    public void CloneWithHistoryWithoutCrop_RemovesCurrentCropAndKeepsHistory()
    {
        var document = new ImageEditDocument();
        var operation = ImageEditOperation.CreateRectangle(
            "#00FF00",
            3,
            new ImageEditPoint(20, 20),
            new ImageEditPoint(40, 40));
        var crop = ImageEditRect.FromPoints(new ImageEditPoint(10, 20), new ImageEditPoint(110, 220));

        document.AddOperation(operation);
        document.SetCropRect(crop);

        var clone = document.CloneWithHistoryWithoutCrop();

        Assert.Single(clone.Operations);
        Assert.Equal(operation, clone.Operations[0]);
        Assert.Null(clone.CropRect);
        Assert.True(clone.CanUndo);
        Assert.False(clone.CanRedo);
    }

    [Fact]
    public void CloneWithHistoryWithoutCrop_RemovesCropFromUndoAndRedoHistory()
    {
        var crop = ImageEditRect.FromPoints(new ImageEditPoint(10, 20), new ImageEditPoint(110, 220));
        var undoDocument = new ImageEditDocument();
        undoDocument.SetCropRect(crop);
        undoDocument.ClearCropRect();

        var undoClone = undoDocument.CloneWithHistoryWithoutCrop();

        undoClone.Undo();

        Assert.Null(undoClone.CropRect);

        var redoDocument = new ImageEditDocument();
        redoDocument.SetCropRect(crop);
        redoDocument.Undo();

        var redoClone = redoDocument.CloneWithHistoryWithoutCrop();

        redoClone.Redo();

        Assert.Null(redoClone.CropRect);
    }

    [Fact]
    public void CloneWithUndoHistoryWithoutCrop_KeepsUndoButDropsRedoHistory()
    {
        var first = ImageEditOperation.CreateStroke(
            ImageEditTool.Pen,
            "#FF0000",
            4,
            new[] { new ImageEditPoint(1, 2), new ImageEditPoint(3, 4) });
        var second = ImageEditOperation.CreateRectangle(
            "#00FF00",
            3,
            new ImageEditPoint(10, 10),
            new ImageEditPoint(20, 20));
        var document = new ImageEditDocument();
        document.AddOperation(first);
        document.AddOperation(second);
        document.Undo();

        var clone = document.CloneWithUndoHistoryWithoutCrop();

        Assert.True(clone.CanUndo);
        Assert.False(clone.CanRedo);
    }

    [Fact]
    public void CloneWithUndoHistoryWithoutCrop_DropsCropOnlyUndoSnapshots()
    {
        var firstCrop = ImageEditRect.FromPoints(new ImageEditPoint(10, 20), new ImageEditPoint(110, 220));
        var secondCrop = ImageEditRect.FromPoints(new ImageEditPoint(30, 40), new ImageEditPoint(130, 240));
        var document = new ImageEditDocument();
        document.SetCropRect(firstCrop);
        document.SetCropRect(secondCrop);

        var clone = document.CloneWithUndoHistoryWithoutCrop();

        Assert.False(clone.CanUndo);
    }

    [Fact]
    public void CreatePixelEraserOperation_StoresStrokePointsAndThickness()
    {
        var operation = ImageEditOperation.CreateStroke(
            ImageEditTool.PixelEraser,
            "#000000",
            12,
            new[] { new ImageEditPoint(1, 2), new ImageEditPoint(3, 4) });

        Assert.Equal(ImageEditTool.PixelEraser, operation.Tool);
        Assert.Equal(12, operation.Thickness);
        Assert.Equal(2, operation.Points.Count);
    }

    [Fact]
    public void RemoveOperation_RemovesTargetAndSupportsUndo()
    {
        var document = new ImageEditDocument();
        var first = ImageEditOperation.CreateStroke(
            ImageEditTool.Pen,
            "#FF0000",
            4,
            new[] { new ImageEditPoint(1, 1), new ImageEditPoint(10, 10) });
        var second = ImageEditOperation.CreateRectangle(
            "#00FF00",
            3,
            new ImageEditPoint(20, 20),
            new ImageEditPoint(40, 40));

        document.AddOperation(first);
        document.AddOperation(second);
        document.RemoveOperation(second);

        Assert.Single(document.Operations);
        Assert.Equal(first, document.Operations[0]);

        document.Undo();

        Assert.Equal(2, document.Operations.Count);
    }

    [Fact]
    public void CreateEllipseOperation_StoresBoundingPointsAndThickness()
    {
        var operation = ImageEditOperation.CreateEllipse(
            "#00FF00",
            6,
            new ImageEditPoint(10, 20),
            new ImageEditPoint(110, 220));

        Assert.Equal(ImageEditTool.Ellipse, operation.Tool);
        Assert.Equal(6, operation.Thickness);
        Assert.Equal(2, operation.Points.Count);
    }

    [Fact]
    public void CreateEllipseOperation_RejectsDegenerateBounds()
    {
        Assert.Throws<ArgumentException>(() => ImageEditOperation.CreateEllipse(
            "#00FF00",
            6,
            new ImageEditPoint(10, 20),
            new ImageEditPoint(10, 120)));

        Assert.Throws<ArgumentException>(() => ImageEditOperation.CreateEllipse(
            "#00FF00",
            6,
            new ImageEditPoint(10, 20),
            new ImageEditPoint(110, 20)));
    }

    [Fact]
    public void CreateTextOperation_StoresTextPositionColorAndFontSize()
    {
        var operation = ImageEditOperation.CreateText(
            "메모",
            "#000000",
            24,
            new ImageEditPoint(50, 60));

        Assert.Equal(ImageEditTool.Text, operation.Tool);
        Assert.Equal("메모", operation.Text);
        Assert.Equal(24, operation.FontSize);
        Assert.Single(operation.Points);
    }
}
