using System.Text.RegularExpressions;

namespace PerfSentinelHub.Jira;

/// <summary>
///     The ticket text as Jira wiki markup, for Data Center. Unlike ADF, wiki markup has no text node: the
///     text itself is the markup, so every character that could start a format, a macro, a link, a mention or a
///     table is backslash-escaped and a line break becomes an explicit <c>\\</c>, which keeps a line of text from
///     ever starting a heading, a quote or a list. Verbatim blocks go in <c>{noformat}</c> instead, where
///     nothing but the closing tag is read.
/// </summary>
public static partial class JiraWikiMarkup
{
    // A zero-width space: invisible, and it breaks a pair of characters Jira would read as markup.
    private const char Invisible = '\u200B';

    // Every character a wiki format, macro, link, mention, table, list, rule, image or emoticon starts with.
    private const string Special = "{}[]|*_?^~!#()+-";

    public static string Render(JiraText text)
    {
        return string.Join("\n\n", text.Blocks.Select(Block).Where(block => block.Length > 0));
    }

    private static string Block(IJiraBlock block)
    {
        return block switch
        {
            JiraParagraph paragraph => Guard(Line(paragraph.Spans)),
            JiraCode code => Code(code.Text),
            JiraBullets bullets => string.Join('\n',
                bullets.Items.Select(Line).Where(item => item.Length > 0).Select(item => "* " + item)),
            _ => throw new ArgumentOutOfRangeException(nameof(block))
        };
    }

    private static string Code(string text)
    {
        // The closing tag is the only thing a noformat block reads: no text may carry one.
        return text.Length == 0
            ? ""
            : "{noformat}\n" + NoFormatTag().Replace(text, "{" + Invisible) + "\n{noformat}";
    }

    private static string Line(IReadOnlyList<JiraSpan> spans)
    {
        return string.Concat(spans.Select(Span));
    }

    private static string Span(JiraSpan span)
    {
        if (span.Text.Length == 0)
            return "";
        var href = span.Href;
        // The text of a link sits between "[" and "|": it cannot carry either, or the closing bracket.
        var text = Escape(href is null ? span.Text : span.Text.Replace('|', ' ').Replace('[', ' ').Replace(']', ' '));
        if (span.Code)
            text = "{{" + text + "}}";
        return href is null ? text : "[" + text + "|" + Address(href) + "]";
    }

    // Uri.AbsoluteUri leaves some of these in a path or a query, and the wiki link reads them.
    private static string Address(string href)
    {
        return string.Concat(href.Select(c => "[]|{}".Contains(c) ? Uri.HexEscape(c) : c.ToString()));
    }

    private static string Escape(string text)
    {
        return string.Concat(text.Replace("\r\n", "\n").Select(Escaped));
    }

    private static string Escaped(char c)
    {
        switch (c)
        {
            case '\n' or '\r' or '\u2028' or '\u2029':
                return @"\\ ";
            // Two backslashes are a line break and one before a special character an escape: never let two meet.
            case '\\':
                return "\\" + Invisible;
        }

        if (char.IsControl(c))
            return " ";
        return Special.Contains(c) ? "\\" + c : c.ToString();
    }

    // "h1." to "h6." and "bq." make a heading or a quote only at the start of a line.
    private static string Guard(string line)
    {
        var heading = line.Length >= 3 && line[0] == 'h' && line[1] is >= '1' and <= '6' && line[2] == '.';
        return heading || line.StartsWith("bq.", StringComparison.Ordinal) ? Invisible + line : line;
    }

    [GeneratedRegex(@"\{(?=noformat)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NoFormatTag();
}
