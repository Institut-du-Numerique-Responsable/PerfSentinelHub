using System.Text.Json;
using System.Text.Json.Nodes;
using PerfSentinelHub.Localization;

namespace PerfSentinelHub.Configuration;

public sealed partial class HubOptionsValidator
{
    // What the Hub sets on every issue itself: ExtraFields may not.
    private static readonly string[] JiraOwnFields =
        ["project", "issuetype", "summary", "description", "labels", "assignee"];

    private const string JiraProjectKeyShape =
        "a Jira project key: capital letters, digits and '_', starting with a letter, 20 characters at most";

    private static void ValidateJira(HubOptions options, List<string> errors)
    {
        if (options.Jira is not { } jira)
            return;
        ValidateJiraTarget(jira, errors);
        ValidateJiraCredentials(jira, errors);
        ValidateJiraDefaults(jira, errors);
        ValidateJiraProjects(jira, errors);
    }

    private static void ValidateJiraTarget(JiraOptions jira, List<string> errors)
    {
        if (jira.Flavor is not (JiraFlavor.Cloud or JiraFlavor.DataCenter))
            errors.Add("Hub:Jira:Flavor must be Cloud or DataCenter.");
        // Needed with a CloudId too: the calls go through the gateway, but the ticket link a person
        // clicks is {BaseUrl}browse/{key}.
        if (jira.BaseUrl is null)
            errors.Add("Hub:Jira:BaseUrl is required: the site address the ticket links name.");
        else if (IsInvalidSourceUrl(jira.BaseUrl))
            errors.Add("Hub:Jira:BaseUrl must be an absolute HTTP(S) URL " + UrlShape);

        if (jira.CloudId is not { } cloudId)
            return;
        // It becomes a path segment of the gateway address, so nothing but an id may go in.
        if (jira.Flavor == JiraFlavor.DataCenter)
            errors.Add("Hub:Jira:CloudId applies to Cloud only.");
        else if (cloudId.Length is 0 or > 64 ||
                 !cloudId.All(character => char.IsAsciiLetterOrDigit(character) || character == '-'))
            errors.Add("Hub:Jira:CloudId must be 1 to 64 letters, digits or '-'.");
    }

    private static void ValidateJiraCredentials(JiraOptions jira, List<string> errors)
    {
        if (jira.Flavor == JiraFlavor.Cloud && string.IsNullOrWhiteSpace(jira.User))
            errors.Add("Hub:Jira:User is required on Cloud: the API token is sent with the account's e-mail.");
        if (jira.Flavor == JiraFlavor.DataCenter && !string.IsNullOrWhiteSpace(jira.User))
            errors.Add("Hub:Jira:User applies to Cloud only: Data Center takes the token alone, as a Bearer.");
        if (string.IsNullOrWhiteSpace(jira.Token))
            errors.Add("Hub:Jira:Token is required.");
    }

    private static void ValidateJiraDefaults(JiraOptions jira, List<string> errors)
    {
        if (jira.DefaultProject is { } project && !JiraOptions.IsProjectKey(project))
            errors.Add($"Hub:Jira:DefaultProject must be {JiraProjectKeyShape}.");
        ValidateJiraExtraFields("Hub:Jira:ExtraFields", jira.ExtraFields, errors);
        if (jira.PollInterval < TimeSpan.FromMinutes(1) || jira.PollInterval > TimeSpan.FromHours(1))
            errors.Add("Hub:Jira:PollInterval must be between 1 minute and 1 hour.");
        if (jira.GraceDays is < 0 or > 14)
            errors.Add("Hub:Jira:GraceDays must be between 0 and 14.");
        if (!HubLang.IsKnown(jira.Language))
            errors.Add("Hub:Jira:Language must be en or fr.");
    }

    private static void ValidateJiraProjects(JiraOptions jira, List<string> errors)
    {
        foreach (var (key, project) in jira.Projects)
        {
            if (!JiraOptions.IsProjectKey(key))
                errors.Add($"Hub:Jira:Projects key '{key}' must be {JiraProjectKeyShape}.");
            ValidateJiraExtraFields($"Hub:Jira:Projects:{key}:ExtraFields", project.ExtraFields, errors);
        }
    }

    // Blank reads as absent, so a chart that renders an unset value empty still starts.
    private static void ValidateJiraExtraFields(string path, string? text, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;
        JsonObject? fields;
        try
        {
            fields = JsonNode.Parse(text) as JsonObject;
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException)
        {
            fields = null;
        }

        if (fields is null)
        {
            errors.Add($"{path} must be a JSON object, such as {{\"customfield_10100\": \"value\"}}.");
            return;
        }

        string[] own =
        [
            .. fields.Select(field => field.Key)
                .Where(name => JiraOwnFields.Contains(name, StringComparer.OrdinalIgnoreCase))
        ];
        if (own.Length > 0)
            errors.Add($"{path} must not set {string.Join(", ", own)}: the Hub fills them itself.");
    }
}
