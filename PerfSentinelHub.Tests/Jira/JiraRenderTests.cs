using System.Text.Json.Nodes;
using PerfSentinelHub.Jira;

namespace PerfSentinelHub.Tests.Jira;

public sealed class JiraRenderTests
{
    // Every piece of wiki markup the engine's or a label's text could carry, in one string.
    private const string Hostile = "{code}x{code} [~admin] |a|b| *gras* h1. titre\nligne";

    private static JiraText One(params IJiraBlock[] blocks)
    {
        return new JiraText(blocks);
    }

    private static JiraParagraph Paragraph(string text)
    {
        return new JiraParagraph([new JiraSpan(text)]);
    }

    [Fact]
    public void The_wiki_text_of_a_paragraph_escapes_every_markup_character_and_line_break()
    {
        var wiki = JiraWikiMarkup.Render(One(Paragraph(Hostile)));

        Assert.Equal(@"\{code\}x\{code\} \[\~admin\] \|a\|b\| \*gras\* h1. titre\\ ligne", wiki);
        Assert.DoesNotContain('\n', wiki);
        foreach (var special in "{[|*")
            Assert.All(Indexes(wiki, special), index => Assert.Equal('\\', wiki[index - 1]));
    }

    [Theory]
    [InlineData("h1. title")]
    [InlineData("h6. title")]
    [InlineData("bq. quote")]
    public void The_wiki_text_never_starts_a_line_with_a_heading_or_a_quote(string text)
    {
        var wiki = JiraWikiMarkup.Render(One(Paragraph(text)));

        Assert.Equal("\u200B" + text, wiki);
    }

    [Theory]
    [InlineData("* item", @"\* item")]
    [InlineData("# item", @"\# item")]
    [InlineData("- item", @"\- item")]
    [InlineData("---- rule", @"\-\-\-\- rule")]
    [InlineData("!http://x.example/a.png!", @"\!http://x.example/a.png\!")]
    [InlineData("a_b", @"a\_b")]
    [InlineData("a\r\nb\rc", @"a\\ b\\ c")]
    [InlineData("tab\there\u0007", "tab here ")]
    public void The_wiki_text_neutralizes_list_rule_image_and_control_characters(string text, string expected)
    {
        Assert.Equal(expected, JiraWikiMarkup.Render(One(Paragraph(text))));
    }

    [Fact]
    public void A_backslash_in_the_wiki_text_cannot_pair_into_a_line_break_or_an_escape()
    {
        var wiki = JiraWikiMarkup.Render(One(Paragraph(@"a\\*b")));

        Assert.DoesNotContain(@"\\", wiki, StringComparison.Ordinal);
        Assert.Equal("a\\\u200B\\\u200B\\*b", wiki);
    }

    [Fact]
    public void A_wiki_code_block_is_a_noformat_block_and_a_noformat_inside_it_is_neutralized()
    {
        Assert.Equal("{noformat}\nSELECT 1\n{noformat}", JiraWikiMarkup.Render(One(new JiraCode("SELECT 1"))));

        var wiki = JiraWikiMarkup.Render(One(new JiraCode("a {noformat} b {NoFormat:x} c")));

        Assert.StartsWith("{noformat}\n", wiki);
        Assert.EndsWith("\n{noformat}", wiki);
        Assert.Equal(2, Count(wiki, "{noformat}"));
        Assert.DoesNotContain("{noformat:", wiki, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Wiki_blocks_are_separated_by_a_blank_line_and_bullets_take_one_line_each()
    {
        var bullets = new JiraBullets([[new JiraSpan("one *")], [new JiraSpan("two"), new JiraSpan("!", true)]]);

        var wiki = JiraWikiMarkup.Render(One(Paragraph("intro"), bullets, new JiraCode("x")));

        Assert.Equal("intro\n\n* one \\*\n* two{{\\!}}\n\n{noformat}\nx\n{noformat}", wiki);
    }

    [Fact]
    public void A_wiki_code_span_is_monospace_and_a_link_is_a_wiki_link_to_an_http_address()
    {
        var link = new JiraSpan("Open in the Hub", Link: new Uri("https://hub.example.com/a?b=1&c=2"));

        var wiki = JiraWikiMarkup.Render(One(new JiraParagraph([new JiraSpan("abc[1]", true), new JiraSpan(" "), link])));

        Assert.Equal(@"{{abc\[1\]}} [Open in the Hub|https://hub.example.com/a?b=1&c=2]", wiki);
    }

    [Fact]
    public void A_link_text_cannot_close_the_wiki_link_and_a_non_http_address_is_not_linked()
    {
        var odd = new JiraSpan("a|b]c[d", Link: new Uri("https://hub.example.com/"));
        var script = new JiraSpan("click", Link: new Uri("javascript:alert(1)"));
        var relative = new JiraSpan("rel", Link: new Uri("/relative", UriKind.Relative));

        var wiki = JiraWikiMarkup.Render(One(new JiraParagraph([odd, new JiraSpan(" "), script, new JiraSpan(" "), relative])));

        Assert.Equal("[a b c d|https://hub.example.com/] click rel", wiki);
    }

    [Fact]
    public void A_wiki_address_with_markup_characters_is_percent_encoded()
    {
        var span = new JiraSpan("x", Link: new Uri("https://hub.example.com/a|b]{c}"));

        var wiki = JiraWikiMarkup.Render(One(new JiraParagraph([span])));

        Assert.Equal("[x|https://hub.example.com/a%7Cb%5D%7Bc%7D]", wiki);
    }

    [Fact]
    public void The_adf_text_of_a_paragraph_stays_one_text_node_without_marks()
    {
        var adf = JiraAdf.Render(One(Paragraph(Hostile)));

        var content = adf["content"]!.AsArray();
        var paragraph = Assert.Single(content)!.AsObject();
        Assert.Equal("paragraph", (string?)paragraph["type"]);
        var node = Assert.Single(paragraph["content"]!.AsArray())!.AsObject();
        Assert.Equal("text", (string?)node["type"]);
        Assert.Equal(Hostile, (string?)node["text"]);
        Assert.False(node.ContainsKey("marks"));
    }

    [Fact]
    public void An_adf_document_has_the_document_shape()
    {
        var adf = JiraAdf.Render(One(Paragraph("a")));

        Assert.Equal(
            """{"type":"doc","version":1,"content":[{"type":"paragraph","content":[{"type":"text","text":"a"}]}]}""",
            adf.ToJsonString());
    }

    [Fact]
    public void An_adf_link_is_a_link_mark_with_an_href_and_a_code_span_is_a_code_mark()
    {
        var link = new JiraSpan("Open", true, new Uri("https://hub.example.com/f?a=1"));

        var adf = JiraAdf.Render(One(new JiraParagraph([link])));

        var node = adf["content"]![0]!["content"]![0]!.AsObject();
        var marks = node["marks"]!.AsArray();
        Assert.Equal("code", (string?)marks[0]!["type"]);
        Assert.Equal("link", (string?)marks[1]!["type"]);
        Assert.Equal("https://hub.example.com/f?a=1", (string?)marks[1]!["attrs"]!["href"]);
    }

    [Fact]
    public void An_adf_address_that_is_not_http_is_dropped()
    {
        var span = new JiraSpan("click", Link: new Uri("javascript:alert(1)"));

        var adf = JiraAdf.Render(One(new JiraParagraph([span])));

        Assert.False(adf["content"]![0]!["content"]![0]!.AsObject().ContainsKey("marks"));
    }

    [Fact]
    public void Adf_code_and_bullets_are_a_code_block_and_a_bullet_list_and_empty_text_is_left_out()
    {
        var bullets = new JiraBullets([[new JiraSpan("one")], [new JiraSpan("")], [new JiraSpan("two")]]);

        var adf = JiraAdf.Render(One(new JiraCode("SELECT 1"), bullets, new JiraCode(""), Paragraph("")));

        Assert.Equal(
            """{"type":"doc","version":1,"content":[""" +
            """{"type":"codeBlock","content":[{"type":"text","text":"SELECT 1"}]},""" +
            """{"type":"bulletList","content":[""" +
            """{"type":"listItem","content":[{"type":"paragraph","content":[{"type":"text","text":"one"}]}]},""" +
            """{"type":"listItem","content":[{"type":"paragraph","content":[{"type":"text","text":"two"}]}]}]}]}""",
            adf.ToJsonString());
    }

    private static IEnumerable<int> Indexes(string text, char value)
    {
        for (var index = text.IndexOf(value); index >= 0; index = text.IndexOf(value, index + 1))
            yield return index;
    }

    private static int Count(string text, string value)
    {
        var count = 0;
        for (var index = text.IndexOf(value, StringComparison.Ordinal);
             index >= 0;
             index = text.IndexOf(value, index + 1, StringComparison.Ordinal))
            count++;
        return count;
    }
}
