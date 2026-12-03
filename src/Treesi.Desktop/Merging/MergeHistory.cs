using Treesi.Domain;

namespace Treesi.Desktop.Merging;

/// <summary>
/// Undo and redo for the merge editor. Sessions are immutable, so each step is simply the session it left behind:
/// channel actions, toolbar actions and hand edits share one history. Keys typed in one region with less than
/// <see cref="TypingBurst"/> between them are one step, so undo removes a word or a line rather than a letter.
/// </summary>
public sealed class MergeHistory
{
    /// <summary>The longest pause between keys that still counts as one burst of typing.</summary>
    public static readonly TimeSpan TypingBurst = TimeSpan.FromSeconds(1);

    /// <summary>The oldest steps are forgotten past this many, so a long session keeps a bounded number of texts.</summary>
    public const int Limit = 500;

    /// <summary>
    /// The most result characters the steps keep together by default, 32 Mi characters. Each step holds its own result
    /// text, so a large file reaches this long before <see cref="Limit"/>; the oldest steps are forgotten first.
    /// </summary>
    public const long DefaultCharacterLimit = 32L * 1024 * 1024;

    private readonly LinkedList<MergeSession> _undo = new();
    private readonly Stack<MergeSession> _redo = new();
    private readonly TimeProvider _clock;
    private readonly long _characterLimit;
    private long _characters;
    private int? _typingRegion;
    private DateTimeOffset _typedAt;

    public MergeHistory(TimeProvider? clock = null, long characterLimit = DefaultCharacterLimit)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(characterLimit);
        _clock = clock ?? TimeProvider.System;
        _characterLimit = characterLimit;
    }

    /// <summary>The result characters held by the steps that can be undone or redone.</summary>
    public long Characters => _characters;

    /// <summary>The session the history stands on, or null before <see cref="Reset"/>.</summary>
    public MergeSession? Current { get; private set; }

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    /// <summary>Starts over from <paramref name="session"/>, with nothing to undo or redo.</summary>
    public void Reset(MergeSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _undo.Clear(); _redo.Clear();
        _characters = 0;
        Current = session;
        _typingRegion = null;
    }

    /// <summary>Records <paramref name="session"/> as the step after the current one, dropping anything that could be redone.</summary>
    public void Push(MergeSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _typingRegion = null;
        Record(session);
    }

    /// <summary>
    /// Records a hand edit in <paramref name="region"/>. It joins the previous step when that step was typing in the same
    /// region less than <see cref="TypingBurst"/> ago.
    /// </summary>
    public void Type(MergeSession session, int region)
    {
        ArgumentNullException.ThrowIfNull(session);
        var now = _clock.GetUtcNow();
        if (_typingRegion == region && now - _typedAt <= TypingBurst && _undo.Count > 0)
        {
            ClearRedo();
            Current = session;
        }
        else
        {
            Record(session);
            _typingRegion = region;
        }
        _typedAt = now;
    }

    /// <summary>Steps back, returning the session to show, or null when there is nothing to undo.</summary>
    public MergeSession? Undo()
    {
        if (_undo.Last is not { } previous || Current is not { } current) return null;
        _undo.RemoveLast();
        _redo.Push(current);
        _characters += current.Result.Length - previous.Value.Result.Length;
        _typingRegion = null;
        return Current = previous.Value;
    }

    /// <summary>Steps forward again, returning the session to show, or null when there is nothing to redo.</summary>
    public MergeSession? Redo()
    {
        if (_redo.Count == 0 || Current is not { } current) return null;
        _undo.AddLast(current);
        var next = _redo.Pop();
        _characters += current.Result.Length - next.Result.Length;
        _typingRegion = null;
        return Current = next;
    }

    private void Record(MergeSession session)
    {
        ClearRedo();
        if (Current is { } current)
        {
            _undo.AddLast(current);
            _characters += current.Result.Length;
            while (_undo.First is { } oldest && (_undo.Count > Limit || _characters > _characterLimit))
            {
                _characters -= oldest.Value.Result.Length;
                _undo.RemoveFirst();
            }
        }
        Current = session;
    }

    private void ClearRedo()
    {
        foreach (var step in _redo) _characters -= step.Result.Length;
        _redo.Clear();
    }
}
