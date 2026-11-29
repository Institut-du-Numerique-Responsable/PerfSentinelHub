using System.Text.Json.Nodes;
using PerfSentinelHub.Localization;

namespace PerfSentinelHub.Configuration;

public enum JiraFlavor
{
    Cloud,
    DataCenter
}

/// <summary>
///     The optional Jira link of the recap actions. Hub:Jira absent leaves it off: nothing here is read or
///     validated, and the Hub never calls Jira. Cloud signs in as User with an API token, Data Center sends
///     the token as a Bearer.
/// </summary>
public sealed record JiraOptions
{
    private const string GatewayRoot = "https://api.atlassian.com/ex/jira/";
    private static readonly string[] DefaultLabels = ["perf-sentinel"];

    public JiraFlavor? Flavor { get; set; }

    // The site address on Cloud, the install root on Data Center, context path included: https://jira.corp/jira.
    public Uri? BaseUrl { get; set; }

    // Cloud only: reaches the site through api.atlassian.com, which a scoped API token needs, in place of BaseUrl.
    public string? CloudId { get; set; }

    // Cloud only: the account e-mail the API token is sent with.
    public string? User { get; set; }

    // Trimmed on binding, like RecapSmtpOptions.Password, so a token mounted from a file compares right.
    public string? Token
    {
        get;
        set => field = value?.Trim();
    }

    // Used when an action names no project. Null leaves the project to the request.
    public string? DefaultProject { get; set; }

    public string IssueType { get; set; } = "Task";

    // Empty keeps perf-sentinel, which Settings applies: a bound list appends to its default, so a default
    // here would stay beside the operator's own labels.
    public IReadOnlyList<string> Labels { get; set; } = [];

    // A JSON object of extra fields every issue carries, such as a custom field.
    public string? ExtraFields { get; set; }

    // Per project key, each field replacing the default above.
    public IReadOnlyDictionary<string, JiraProjectOptions> Projects { get; set; } =
        new Dictionary<string, JiraProjectOptions>();

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMinutes(5);

    // How long an action the Hub has not seen done stays open after its ticket is.
    public int GraceDays { get; set; } = 2;

    // The language of the ticket titles, bodies and comments. The Hub has no global language: a recap has its own.
    public string Language { get; set; } = HubLang.En;

    // Where every Jira call goes: the gateway on Cloud with a CloudId, the base URL otherwise, trailing slash on.
    // Only meaningful once the validator has accepted the section, which guarantees a BaseUrl. It still reads
    // without throwing before that, since the binder reads every getter: null! there, never an exception.
    // The '/' below is the URL path separator a relative Jira route resolves against, not a file path.
#pragma warning disable S1075
    public Uri ApiRoot => Flavor == JiraFlavor.Cloud && CloudId is not null
        ? new Uri(GatewayRoot + CloudId + '/')
        : Site!;

    // The site with a trailing slash, which ticket pages hang off; null until a validated section guarantees it.
    public Uri? Site => BaseUrl is { IsAbsoluteUri: true }
        ? new Uri(BaseUrl.GetLeftPart(UriPartial.Path).TrimEnd('/') + '/')
        : null;
#pragma warning restore S1075

    /// <summary>The page of a ticket on the site, <c>{BaseUrl}browse/{key}</c>.</summary>
    public Uri? Browse(string issueKey)
    {
        return Site is { } site ? new Uri(site.AbsoluteUri + "browse/" + Uri.EscapeDataString(issueKey)) : null;
    }

    // The project's own settings over the defaults, field by field. A fresh JsonObject every call: a node
    // belongs to one parent, so a caller attaching it to a request cannot share it with the next one.
    public (string IssueType, IReadOnlyList<string> Labels, JsonObject? ExtraFields) Settings(string projectKey)
    {
        var project = Projects.GetValueOrDefault(projectKey);
        var extraFields = project?.ExtraFields ?? ExtraFields;
        var labels = project?.Labels ?? (Labels.Count > 0 ? Labels : DefaultLabels);
        return (project?.IssueType ?? IssueType, labels,
            string.IsNullOrWhiteSpace(extraFields) ? null : JsonNode.Parse(extraFields)!.AsObject());
    }

    /// <summary>A Jira project key, ^[A-Z][A-Z0-9_]{0,19}$: nothing a JQL string or a URL could not carry.</summary>
    public static bool IsProjectKey(string? value)
    {
        return value is { Length: >= 1 and <= 20 } && char.IsAsciiLetterUpper(value[0]) &&
               value.All(character => char.IsAsciiLetterUpper(character) || char.IsAsciiDigit(character) ||
                                      character == '_');
    }
}

/// <summary>
///     One project's own settings. A null field keeps the Hub:Jira default. The defaults are the binder's:
///     it refuses a constructor parameter no key names unless the parameter has one.
/// </summary>
public sealed record JiraProjectOptions(
    string? IssueType = null,
    IReadOnlyList<string>? Labels = null,
    string? ExtraFields = null);
