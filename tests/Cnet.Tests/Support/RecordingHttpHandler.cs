using System.Net;
using System.Text;

namespace Cnet.Tests;

/// <summary>
/// Serves checked-in Bot API fixtures and records what the client actually sent, so request bodies
/// and response parsing can both be asserted against the same golden bytes.
/// </summary>
internal sealed class RecordingHttpHandler : HttpMessageHandler
{
    private readonly Dictionary<string, (string File, HttpStatusCode Status)> _routes =
        new(StringComparer.Ordinal);

    private readonly List<CapturedRequest> _requests = [];

    public IReadOnlyList<CapturedRequest> Requests => _requests;

    public static RecordingHttpHandler Serving(params (string Method, string Fixture)[] routes)
        => Build(routes, HttpStatusCode.OK);

    public static RecordingHttpHandler ServingWithStatus(HttpStatusCode status, params (string Method, string Fixture)[] routes)
        => Build(routes, status);

    private static RecordingHttpHandler Build((string Method, string Fixture)[] routes, HttpStatusCode status)
    {
        var handler = new RecordingHttpHandler();
        foreach (var (method, fixture) in routes)
        {
            handler._routes[method] = (fixture, status);
        }

        return handler;
    }

    public CapturedRequest Single(string method)
        => Assert.Single(_requests, request => request.Method == method);

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var method = MethodOf(request.RequestUri!);
        var body = request.Content is null
            ? null
            : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        _requests.Add(new CapturedRequest(method, body, request.Content?.Headers.ContentType?.MediaType));

        if (!_routes.TryGetValue(method, out var route))
        {
            return Json(HttpStatusCode.NotImplemented, """{"ok":false,"error_code":404,"description":"no fixture for this method"}""");
        }

        return Json(route.Status, Fixtures.Read(route.File));
    }

    private static string MethodOf(Uri uri)
    {
        var path = uri.AbsolutePath.TrimEnd('/');
        var slash = path.LastIndexOf('/');
        return slash < 0 ? path : path[(slash + 1)..];
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}

internal sealed record CapturedRequest(string Method, string? Body, string? ContentType);

internal static class Fixtures
{
    private static readonly string Root =
        Path.Combine(AppContext.BaseDirectory, "Fixtures");

    public static string Read(string relativePath)
    {
        var path = Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Fixture '{relativePath}' is missing. Add it under tests/Cnet.Tests/Fixtures/.", path);
        }

        return File.ReadAllText(path);
    }
}
