using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace PerfSentinelHub.Tests.Support;

/// <summary>
///     A Jira that records every request and answers what the test programmed, in order. It is the factory of
///     the client under test too, so no host is needed: the client asks for "jira" and gets this handler.
///     An unprogrammed call fails loudly rather than answering a default.
/// </summary>
internal sealed class FakeJiraHandler : HttpMessageHandler, IHttpClientFactory
{
    private readonly Queue<Func<RecordedRequest, CancellationToken, Task<HttpResponseMessage>>> _answers = new();

    public List<RecordedRequest> Requests { get; } = [];

    public HttpClient CreateClient(string name)
    {
        Assert.Equal("jira", name);
        return new HttpClient(this, false);
    }

    public FakeJiraHandler Answer(HttpStatusCode status, string body = "")
    {
        return Answer((_, _) => Task.FromResult(Response(status, body)));
    }

    public FakeJiraHandler Answer(Func<RecordedRequest, CancellationToken, Task<HttpResponseMessage>> answer)
    {
        _answers.Enqueue(answer);
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var recorded = new RecordedRequest(
            request.Method,
            request.RequestUri!,
            request.Headers.Authorization?.ToString(),
            request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
        Requests.Add(recorded);
        if (!_answers.TryDequeue(out var answer))
            throw new InvalidOperationException($"No answer programmed for {request.Method} {request.RequestUri}.");
        return await answer(recorded, cancellationToken);
    }

    private static HttpResponseMessage Response(HttpStatusCode status, string body)
    {
        return new HttpResponseMessage(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
    }

    internal sealed record RecordedRequest(HttpMethod Method, Uri Uri, string? Authorization, string Body)
    {
        public JsonNode Json => JsonNode.Parse(Body)!;
    }
}
