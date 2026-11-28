namespace PerfSentinelHub.Jira;

/// <summary>
///     A ticket's text as blocks, with no markup in it: each Jira flavor renders the same blocks its own way
///     (<see cref="JiraAdf" /> for Cloud, <see cref="JiraWikiMarkup" /> for Data Center), so what the engine or a
///     label wrote can never be read as markup by choosing one flavor or the other.
/// </summary>
public sealed record JiraText(IReadOnlyList<JiraBlock> Blocks);

public abstract record JiraBlock;

public sealed record JiraParagraph(IReadOnlyList<JiraSpan> Spans) : JiraBlock;

/// <summary>A block of verbatim text, such as a query template.</summary>
public sealed record JiraCode(string Text) : JiraBlock;

public sealed record JiraBullets(IReadOnlyList<IReadOnlyList<JiraSpan>> Items) : JiraBlock;

/// <summary>A run of text, inline code or a link. The text is data: renderers never read it as markup.</summary>
public sealed record JiraSpan(string Text, bool Code = false, Uri? Link = null)
{
    /// <summary>
    ///     The link's address when it is an absolute http or https one, else null: a link is never a
    ///     <c>javascript:</c> or relative address, whatever built the span.
    /// </summary>
    public string? Href => Link is { IsAbsoluteUri: true, Scheme: "http" or "https" } link ? link.AbsoluteUri : null;
}
