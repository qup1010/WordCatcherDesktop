using WordCatcher.Core.Interfaces;

namespace WordCatcher.App.ViewModels;

// Each unpinned capture creates a new window. Keep only completed results, never the windows.
public sealed class PopupReadingSession
{
    internal sealed record Entry(QueryHistoryItem Item)
    {
        internal string CountText { get; set; } = string.Empty;
    }

    private readonly List<Entry> _items = new();
    private int _index = -1;

    internal Entry Remember(QueryHistoryItem item)
    {
        if (_index + 1 < _items.Count)
            _items.RemoveRange(_index + 1, _items.Count - _index - 1);

        // Re-triggering the shortcut on the same selection should not bury the previous word.
        var entry = new Entry(item);
        if (_index >= 0 && SameSelection(_items[_index].Item, item))
            _items[_index] = entry;
        else
            _items.Add(entry);

        if (_items.Count > 50) _items.RemoveAt(0);
        _index = _items.Count - 1;
        return entry;
    }

    private static bool SameSelection(QueryHistoryItem left, QueryHistoryItem right) =>
        left.Capture.SelectedText == right.Capture.SelectedText &&
        left.Capture.Sentence == right.Capture.Sentence &&
        left.Capture.SentenceOffset == right.Capture.SentenceOffset &&
        left.Capture.SourceUri == right.Capture.SourceUri &&
        left.Capture.SourceProcess == right.Capture.SourceProcess &&
        left.Capture.SourceWindowTitle == right.Capture.SourceWindowTitle;

    internal bool CanMove(int delta) => _index + delta >= 0 && _index + delta < _items.Count;
    internal Entry Move(int delta) => _items[_index += delta];

    internal void Clear()
    {
        _items.Clear();
        _index = -1;
    }
}
