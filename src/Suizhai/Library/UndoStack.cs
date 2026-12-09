namespace Suizhai.Library;

/// <summary>有界撤销栈（默认保留最近 20 步），与视图模型与界面解耦。</summary>
internal sealed class UndoStack(int limit = 20)
{
    internal sealed record Entry(string Description, Action Undo);

    readonly List<Entry> _entries = [];

    public bool CanUndo => _entries.Count > 0;
    public int Count => _entries.Count;
    public string? LatestDescription => _entries.Count > 0 ? _entries[^1].Description : null;

    public void Push(string description, Action undo)
    {
        _entries.Add(new Entry(description, undo));
        if (_entries.Count > limit) _entries.RemoveAt(0);
    }

    public Entry? Pop()
    {
        if (_entries.Count == 0) return null;
        var entry = _entries[^1];
        _entries.RemoveAt(_entries.Count - 1);
        return entry;
    }

    public void Clear() => _entries.Clear();
}
