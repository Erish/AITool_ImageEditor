namespace AITool.ImageEditor.Core;

/// <summary>
/// Undo/redo based on whole-document snapshots. Call <see cref="Push"/>
/// with the document state <i>before</i> a mutation (once per brush stroke,
/// once per command).
/// </summary>
public sealed class History
{
    private const int MaxEntries = 40;

    private sealed record Snapshot(int Width, int Height, List<Layer> Layers,
        int ActiveIndex, RectI? Selection);

    private readonly List<Snapshot> _undo = new();
    private readonly List<Snapshot> _redo = new();

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    private static Snapshot Capture(Document doc) => new(
        doc.Width, doc.Height,
        doc.Layers.Select(l => l.Clone()).ToList(),
        doc.ActiveIndex, doc.Selection);

    private static void Restore(Document doc, Snapshot snapshot)
    {
        doc.Width = snapshot.Width;
        doc.Height = snapshot.Height;
        doc.Layers.Clear();
        doc.Layers.AddRange(snapshot.Layers.Select(l => l.Clone()));
        doc.ActiveIndex = Math.Clamp(snapshot.ActiveIndex, 0, doc.Layers.Count - 1);
        doc.Selection = snapshot.Selection;
    }

    public void Push(Document doc)
    {
        _undo.Add(Capture(doc));
        if (_undo.Count > MaxEntries) _undo.RemoveAt(0);
        _redo.Clear();
    }

    public bool Undo(Document doc)
    {
        if (_undo.Count == 0) return false;
        _redo.Add(Capture(doc));
        var snapshot = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        Restore(doc, snapshot);
        return true;
    }

    public bool Redo(Document doc)
    {
        if (_redo.Count == 0) return false;
        _undo.Add(Capture(doc));
        var snapshot = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        Restore(doc, snapshot);
        return true;
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
    }
}
