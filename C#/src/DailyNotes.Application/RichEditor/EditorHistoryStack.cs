namespace DailyNotes.Application.RichEditor;

public sealed record EditorSnapshot(
    string PlainText,
    string FormattingJson,
    int CaretOffset);

/// <summary>
/// Pilha unificada de Desfazer (<c>Ctrl+Z</c>) / Refazer (<c>Ctrl+Y</c>) com limite de 120 estados
/// (paridade com <c>utils/editor_history.py</c>).
/// </summary>
public sealed class EditorHistoryStack
{
    public int MaxStates { get; }
    private readonly List<EditorSnapshot> _states = [];
    private int _currentIndex = -1;

    public EditorHistoryStack(int maxStates = 120)
    {
        MaxStates = Math.Max(10, maxStates);
    }

    public bool CanUndo => _currentIndex > 0;
    public bool CanRedo => _currentIndex >= 0 && _currentIndex < _states.Count - 1;
    public int Count => _states.Count;

    public void Reset(EditorSnapshot initial)
    {
        _states.Clear();
        _states.Add(initial);
        _currentIndex = 0;
    }

    public bool Record(EditorSnapshot snapshot)
    {
        if (_currentIndex >= 0)
        {
            var current = _states[_currentIndex];
            if (string.Equals(current.PlainText, snapshot.PlainText, StringComparison.Ordinal) &&
                string.Equals(current.FormattingJson, snapshot.FormattingJson, StringComparison.Ordinal))
            {
                return false;
            }
        }

        // Descarta histórico de Refazer após nova ramificação
        if (_currentIndex < _states.Count - 1)
        {
            _states.RemoveRange(_currentIndex + 1, _states.Count - _currentIndex - 1);
        }

        _states.Add(snapshot);
        if (_states.Count > MaxStates)
        {
            var excess = _states.Count - MaxStates;
            _states.RemoveRange(0, excess);
        }

        _currentIndex = _states.Count - 1;
        return true;
    }

    public EditorSnapshot? Undo()
    {
        if (!CanUndo) return null;
        _currentIndex--;
        return _states[_currentIndex];
    }

    public EditorSnapshot? Redo()
    {
        if (!CanRedo) return null;
        _currentIndex++;
        return _states[_currentIndex];
    }
}
