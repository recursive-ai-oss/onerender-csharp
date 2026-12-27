using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

/// <summary>A word of a paragraph handed to the spelling host: a UAX #29 word segment that holds a letter and no digit.</summary>
/// <param name="Start">UTF-16 offset of the first unit in <see cref="SpellCheckRequest.Text"/>.</param>
/// <param name="Length">Length in UTF-16 units; greater than zero.</param>
public readonly record struct SpellWord(int Start, int Length);

/// <summary>A range of text the host found misspelled, in UTF-16 units of <see cref="SpellCheckRequest.Text"/>.</summary>
/// <param name="Start">Offset of the first unit.</param>
/// <param name="Length">Length in units; ranges that are empty or leave the text are dropped.</param>
public readonly record struct SpellRange(int Start, int Length);

/// <summary>One paragraph of editable text the page asks its <see cref="ISpellingHost"/> to check.</summary>
public sealed class SpellCheckRequest
{
    internal SpellCheckRequest(long id, string text, string language, IReadOnlyList<SpellWord> words, Node element, object owner, object paragraph)
    {
        Id = id;
        Text = text;
        Language = language;
        Words = words;
        Element = element;
        Owner = owner;
        Paragraph = paragraph;
    }

    internal object Owner { get; }

    internal object Paragraph { get; }

    /// <summary>Identifies the request; unique within the page.</summary>
    public long Id { get; }

    /// <summary>The paragraph: the text of one block of an editing host, or one line of a text field. UTF-16.</summary>
    public string Text { get; }

    /// <summary>The BCP 47 language of the text from <c>lang</c> (inherited), or the empty string when none is known.</summary>
    public string Language { get; }

    /// <summary>The words of <see cref="Text"/> by UAX #29 word boundaries that hold a letter and no digit, in order. A host may use them or segment the text itself.</summary>
    public IReadOnlyList<SpellWord> Words { get; }

    /// <summary>The text control or editing host the paragraph belongs to.</summary>
    public Node Element { get; }
}

/// <summary>A request for replacement suggestions for one misspelled word.</summary>
public sealed class SpellSuggestionRequest
{
    private readonly Action<IReadOnlyList<string>> _done;
    private int _completed;

    internal SpellSuggestionRequest(string word, string language, Action<IReadOnlyList<string>> done)
    {
        Word = word;
        Language = language;
        _done = done;
    }

    /// <summary>The misspelled word.</summary>
    public string Word { get; }

    /// <summary>The BCP 47 language of the word, or the empty string.</summary>
    public string Language { get; }

    /// <summary>Answers the request. Call it once, on the page's thread; later calls are ignored.</summary>
    /// <param name="suggestions">The suggestions, best first; empty when there are none.</param>
    /// <exception cref="ArgumentNullException"><paramref name="suggestions"/> is null.</exception>
    public void Complete(IReadOnlyList<string> suggestions)
    {
        ArgumentNullException.ThrowIfNull(suggestions);
        if (Interlocked.Exchange(ref _completed, 1) == 0)
        {
            _done(suggestions);
        }
    }
}

/// <summary>
/// What a page asks of its host to check spelling in editable text: text fields, text areas and editing hosts (HTML §6.8.8, the
/// <c>spellcheck</c> attribute). Set it on <see cref="InteractivePage.SpellingHost"/>; without one nothing is checked or drawn.
/// </summary>
public interface ISpellingHost
{
    /// <summary>
    /// Asks the host to check one paragraph. Return true to take the request and answer, now or later, with
    /// <see cref="InteractivePage.CompleteSpellCheck"/> on the page's thread. Return false to decline: the paragraph stays unmarked and is not asked
    /// about again until its text changes or <see cref="InteractivePage.InvalidateSpelling"/> is called.
    /// </summary>
    /// <param name="request">The paragraph.</param>
    bool RequestCheck(SpellCheckRequest request);

    /// <summary>
    /// Asks the host for suggestions for a misspelled word. Return true to take the request and answer with
    /// <see cref="SpellSuggestionRequest.Complete"/>; return false to decline (the caller shows no suggestions).
    /// </summary>
    /// <param name="request">The word.</param>
    bool RequestSuggestions(SpellSuggestionRequest request) => false;
}

/// <summary>A misspelled word the page marked, found with <see cref="InteractivePage.TryGetMisspellingAt"/>.</summary>
public sealed class Misspelling
{
    internal Misspelling(string word, string language, Node element, Layout.Rect bounds, object owner, object paragraph, int start, int length)
    {
        Word = word;
        Language = language;
        Element = element;
        Bounds = bounds;
        Owner = owner;
        Paragraph = paragraph;
        Start = start;
        Length = length;
    }

    internal object Owner { get; }

    internal object Paragraph { get; }

    internal int Start { get; }

    internal int Length { get; }

    /// <summary>The misspelled word as written.</summary>
    public string Word { get; }

    /// <summary>The BCP 47 language of the text, or the empty string.</summary>
    public string Language { get; }

    /// <summary>The text control or editing host that holds the word.</summary>
    public Node Element { get; }

    /// <summary>The word's rectangle on its first line, in viewport CSS px, for placing a menu.</summary>
    public Layout.Rect Bounds { get; }
}
