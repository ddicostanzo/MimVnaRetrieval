using System.Net;
using System.Text.Json;

namespace MimVnaRetrieval.Tests;

/// <summary>
/// A fake MIM Assistant API for tests: routes GET requests by relative path and records POSTs. A GET whose path has no
/// entry answers 404. A <see cref="Get"/> entry may throw, to act as a network failure or a client timeout.
/// <see cref="Post"/> and <see cref="BeforeRecentActivity"/> run while the engine waits for MIM, so a test can act as another writer there.
/// </summary>
internal sealed class FakeMim : IHttpClientFactory
{
    public Dictionary<string, Func<(HttpStatusCode, string)>> Get { get; } = new();
    public Dictionary<string, object[]> RecentActivity { get; } = new();
    public Func<(HttpStatusCode, string)> Post { get; set; } = () => (HttpStatusCode.InternalServerError, "");
    public int PostCount;

    /// <summary>Runs before each recent-activity answer, so a test can change the database while a reconciliation pass is under way.</summary>
    public Action? BeforeRecentActivity { get; set; }

    public HttpClient CreateClient(string name) => new(new Handler(this)) { BaseAddress = new Uri("https://mim.test/api/") };

    private sealed class Handler(FakeMim mim) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath["/api/".Length..];
            (HttpStatusCode Status, string Body) r;
            if (request.Method == HttpMethod.Post) { Interlocked.Increment(ref mim.PostCount); r = mim.Post(); }
            else if (path.StartsWith("recent-activity/", StringComparison.Ordinal))
            {
                mim.BeforeRecentActivity?.Invoke();
                var status = path["recent-activity/".Length..];
                r = (HttpStatusCode.OK, JsonSerializer.Serialize(new { jobs = mim.RecentActivity.GetValueOrDefault(status, Array.Empty<object>()) }));
            }
            else if (mim.Get.TryGetValue(Uri.UnescapeDataString(path), out var f)) r = f();
            else r = (HttpStatusCode.NotFound, "");
            return Task.FromResult(new HttpResponseMessage(r.Status) { Content = new StringContent(r.Body) });
        }
    }
}
