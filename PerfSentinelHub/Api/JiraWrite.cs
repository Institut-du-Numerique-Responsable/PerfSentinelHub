using System.Text.Json;
using PerfSentinelHub.Collection;
using PerfSentinelHub.Configuration;

namespace PerfSentinelHub.Api;

/// <summary>
///     A Jira gesture on a finding, the body of <c>POST /api/actions/jira</c>. <c>Mode</c> is take, assign, link,
///     resume or join; link needs <c>IssueKey</c> and join <c>ActionSignature</c>, the other fields are optional.
/// </summary>
public sealed record JiraWrite(
    string Signature,
    string Mode,
    string? Project,
    string? AssigneeId,
    string? IssueKey,
    string? ActionSignature,
    bool CreateAnyway)
{
    public const string Take = "take";
    public const string Assign = "assign";
    public const string Link = "link";
    public const string Resume = "resume";
    public const string Join = "join";

    private const int MaxAssigneeChars = 256;
    private static readonly string[] Modes = [Take, Assign, Link, Resume, Join];

    /// <summary>A Jira issue key: a project key, a dash and the issue's number.</summary>
    public static bool IsIssueKey(string? value)
    {
        var dash = value?.LastIndexOf('-') ?? -1;
        return dash > 0 && dash < value!.Length - 1 &&
               JiraOptions.IsProjectKey(value[..dash]) && value[(dash + 1)..].All(char.IsAsciiDigit);
    }

    public static JiraWrite? TryParse(ReadOnlyMemory<byte> payload, out string? error)
    {
        return Parse(payload, TryRead, out error);
    }

    /// <summary>The body of <c>PUT /api/jira/routes</c>: a service and its project, null to clear it.</summary>
    public static JiraRouteWrite? TryParseRoute(ReadOnlyMemory<byte> payload, out string? error)
    {
        return Parse(payload, TryReadRoute, out error);
    }

    private delegate T? Reader<out T>(JsonElement root, out string? error) where T : class;

    private static T? Parse<T>(ReadOnlyMemory<byte> payload, Reader<T> read, out string? error) where T : class
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
                return read(document.RootElement, out error);
            error = "The body must be a JSON object.";
            return null;
        }
        // The second is an unpaired surrogate, a string the reader cannot hand over.
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            error = "The body is not valid JSON.";
            return null;
        }
    }

    private static JiraRouteWrite? TryReadRoute(JsonElement root, out string? error)
    {
        error = null;
        if (AckWrite.ReadText(root, "service", AckParser.MaxSignatureLength) is not { } service)
            error = "service is required, 1024 characters at most and no control character.";
        else if (!root.TryGetProperty("project", out _))
            error = "A route needs a project; send null to remove it.";
        else if (!Optional(root, "project", 20, JiraOptions.IsProjectKey, out var project))
            error = "project must be a Jira project key, or null to remove the route.";
        else
            return new JiraRouteWrite(service, project);
        return null;
    }

    private static JiraWrite? TryRead(JsonElement root, out string? error)
    {
        if (ReadSignature(root, "signature") is not { } signature)
            return Refuse("signature is required, 1024 characters at most and no control character.", out error);
        var mode = root.TryGetProperty("mode", out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
        if (!Modes.Contains(mode, StringComparer.Ordinal))
            return Refuse("mode must be take, assign, link, resume or join.", out error);
        if (!Optional(root, "project", 20, JiraOptions.IsProjectKey, out var project))
            return Refuse("project must be a Jira project key.", out error);
        if (!Optional(root, "assignee_id", MaxAssigneeChars, _ => true, out var assignee))
            return Refuse("assignee_id must be 1 to 256 characters with no control character.", out error);
        if (!Optional(root, "issue_key", 32, IsIssueKey, out var issueKey) || (mode == Link && issueKey is null))
            return Refuse("issue_key is required to link, and must be a Jira issue key.", out error);
        if (!Optional(root, "action_signature", AckParser.MaxSignatureLength, IsSignature, out var actionSignature) ||
            (mode == Join && actionSignature is null))
            return Refuse("action_signature is required to join, 1024 characters at most.", out error);
        if (!TryReadFlag(root, out var createAnyway))
            return Refuse("create_anyway must be true or false.", out error);

        error = null;
        return new JiraWrite(signature, mode!, project, assignee, issueKey, actionSignature, createAnyway);
    }

    private static string? ReadSignature(JsonElement root, string name)
    {
        return AckWrite.ReadText(root, name, AckParser.MaxSignatureLength) is { } text && IsSignature(text)
            ? text
            : null;
    }

    private static bool IsSignature(string text)
    {
        return text is not ("." or "..");
    }

    // Absent or null is no value; anything else must read as text under the cap and pass the check.
    private static bool Optional(
        JsonElement root,
        string name,
        int maxChars,
        Func<string, bool> check,
        out string? text)
    {
        text = null;
        if (!root.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return true;
        text = AckWrite.ReadText(root, name, maxChars);
        return text is not null && check(text);
    }

    private static bool TryReadFlag(JsonElement root, out bool flag)
    {
        flag = false;
        // Absent or null is false, as an absent or null text field is no value.
        if (!root.TryGetProperty("create_anyway", out var value) || value.ValueKind == JsonValueKind.Null)
            return true;
        flag = value.ValueKind == JsonValueKind.True;
        return flag || value.ValueKind == JsonValueKind.False;
    }

    private static JiraWrite? Refuse(string why, out string? error)
    {
        error = why;
        return null;
    }
}

public sealed record JiraRouteWrite(string Service, string? Project);
