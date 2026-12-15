using System.Net;
using System.Text;

namespace Hogsmeade.Tests.Auth;

internal sealed record RecordedHttpRequest(
    HttpMethod Method,
    Uri? Uri,
    string? Body,
    string? ContentType);

internal sealed class FakeHttpMessageHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, string?, HttpResponseMessage>> _responses = new();

    public List<RecordedHttpRequest> Requests { get; } = [];

    public void EnqueueJson(string json, HttpStatusCode statusCode = HttpStatusCode.OK) =>
        _responses.Enqueue((_, _) => new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        });

    public void Enqueue(Func<HttpRequestMessage, string?, HttpResponseMessage> responder) =>
        _responses.Enqueue(responder);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add(new RecordedHttpRequest(request.Method, request.RequestUri, body, request.Content?.Headers.ContentType?.ToString()));
        if (_responses.Count == 0)
        {
            throw new InvalidOperationException($"Unexpected HTTP call to {request.RequestUri}.");
        }

        return _responses.Dequeue()(request, body);
    }
}
