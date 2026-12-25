using System.Net;
using System.Text;

namespace Molim.Core.Tests;

/// <summary>Answers requests from a function instead of the network, and keeps their addresses.</summary>
internal sealed class FakeHttp(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
{
    public List<Uri> Requests { get; } = [];

    /// <summary>The path of a request: "omdb", or the part after TMDb's version, such as "/movie/603".</summary>
    public static string PathOf(Uri address) => address.Host == "www.omdbapi.com" ? "omdb" : address.AbsolutePath["/3".Length..];

    public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    /// <summary>The parameters of a request, decoded.</summary>
    public static Dictionary<string, string> Query(Uri address) =>
        address.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2))
            .ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Requests.Add(request.RequestUri!);
        return Task.FromResult(answer(request));
    }
}
