using System.Text.Json.Serialization;
using PerfSentinelHub.Cards;
using PerfSentinelHub.Jira;
using PerfSentinelHub.Links.Models;
using PerfSentinelHub.Recaps;
using PerfSentinelHub.Storage;

namespace PerfSentinelHub.Api;

// Pinned on the context so a payload written through an explicit JsonTypeInfo
// gets the same casing as one written through the ASP.NET options.
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(StatusResponse))]
[JsonSerializable(typeof(DetectionKnob))]
[JsonSerializable(typeof(IReadOnlyList<LinkReason>))]
[JsonSerializable(typeof(LinkLevel))]
[JsonSerializable(typeof(LinkReason))]
[JsonSerializable(typeof(ImportResponse))]
[JsonSerializable(typeof(DetectionImportResponse))]
[JsonSerializable(typeof(IReadOnlyList<SourceResponse>))]
[JsonSerializable(typeof(IReadOnlyList<StoredEpisode>))]
[JsonSerializable(typeof(SubmittedAnalysis))]
[JsonSerializable(typeof(AnalysisProblem))]
[JsonSerializable(typeof(DisclosureRefusal))]
[JsonSerializable(typeof(DisclosureImportResponse))]
[JsonSerializable(typeof(IReadOnlyList<DisclosureItem>))]
[JsonSerializable(typeof(DisclosureDetail))]
[JsonSerializable(typeof(ShareLinkCreated))]
[JsonSerializable(typeof(IReadOnlyList<SourceAckResponse>))]
[JsonSerializable(typeof(ActionResponse))]
[JsonSerializable(typeof(JiraTwinProblem))]
[JsonSerializable(typeof(JiraRoutesResponse))]
[JsonSerializable(typeof(IReadOnlyList<JiraPerson>))]
[JsonSerializable(typeof(AccessResponse))]
[JsonSerializable(typeof(RecapSnapshot))]
[JsonSerializable(typeof(RecapFilterOptions))]
[JsonSerializable(typeof(DetectorPrecisionResponse))]
[JsonSerializable(typeof(IReadOnlyList<RecapReportItem>))]
[JsonSerializable(typeof(RecapReportItem))]
[JsonSerializable(typeof(RecapReportDetail))]
[JsonSerializable(typeof(RecapJobState))]
[JsonSerializable(typeof(CardKeysResponse))]
[JsonSerializable(typeof(CardOptions))]
[JsonSerializable(typeof(CardAttachmentResponse))]
[JsonSerializable(typeof(CardSignedFigures))]
[JsonSerializable(typeof(CardFieldProblem))]
[JsonSerializable(typeof(OAuthError))]
[JsonSerializable(typeof(DeviceAuthorizationResponse))]
[JsonSerializable(typeof(DeviceTokenResponse))]
[JsonSerializable(typeof(DeviceVerifyResponse))]
[JsonSerializable(typeof(IReadOnlyList<TerminalTokenResponse>))]
[JsonSerializable(typeof(string[]))]
internal partial class HubJsonContext : JsonSerializerContext;
