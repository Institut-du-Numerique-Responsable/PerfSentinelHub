using System.Text.Json.Nodes;

namespace PerfSentinelHub.Jira;

/// <summary>
///     The ticket text as an Atlassian Document Format document, for Jira Cloud. Built node by node: a text node
///     holds its text literally, so nothing in it can become a mention, a macro or a format.
/// </summary>
public static class JiraAdf
{
    private const string ContentKey = "content";

    public static JsonObject Render(JiraText text)
    {
        return new JsonObject { ["type"] = "doc", ["version"] = 1, [ContentKey] = Array(text.Blocks.Select(Block)) };
    }

    private static JsonObject? Block(IJiraBlock block)
    {
        return block switch
        {
            JiraParagraph paragraph => Paragraph(paragraph.Spans),
            JiraCode code => Code(code.Text),
            JiraBullets bullets => Bullets(bullets.Items),
            _ => throw new ArgumentOutOfRangeException(nameof(block))
        };
    }

    // JsonArray.Add<T> is not AOT safe, and the params constructor is: the nodes go in as one array.
    private static JsonArray Array(IEnumerable<JsonObject?> nodes)
    {
        return new JsonArray(nodes.OfType<JsonNode>().ToArray());
    }

    // ADF refuses an empty text node, so an empty span or paragraph is left out rather than sent.
    private static JsonObject? Paragraph(IReadOnlyList<JiraSpan> spans)
    {
        var content = Array(spans.Select(Span));
        return content.Count == 0 ? null : new JsonObject { ["type"] = "paragraph", [ContentKey] = content };
    }

    private static JsonObject? Code(string text)
    {
        return text.Length == 0
            ? null
            : new JsonObject
            {
                ["type"] = "codeBlock",
                [ContentKey] = Array([new JsonObject { ["type"] = "text", ["text"] = text }])
            };
    }

    private static JsonObject? Bullets(IReadOnlyList<IReadOnlyList<JiraSpan>> items)
    {
        var content = Array(items.Select(Paragraph).Where(paragraph => paragraph is not null).Select(paragraph =>
            new JsonObject { ["type"] = "listItem", [ContentKey] = Array([paragraph]) }));
        return content.Count == 0 ? null : new JsonObject { ["type"] = "bulletList", [ContentKey] = content };
    }

    private static JsonObject? Span(JiraSpan span)
    {
        if (span.Text.Length == 0)
            return null;
        var node = new JsonObject { ["type"] = "text", ["text"] = span.Text };
        var marks = new List<JsonObject>();
        if (span.Code)
            marks.Add(new JsonObject { ["type"] = "code" });
        if (span.Href is { } href)
            marks.Add(new JsonObject { ["type"] = "link", ["attrs"] = new JsonObject { ["href"] = href } });
        if (marks.Count > 0)
            node["marks"] = Array(marks);
        return node;
    }
}
