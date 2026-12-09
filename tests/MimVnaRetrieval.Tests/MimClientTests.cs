using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MimVnaRetrieval.Tests;

/// <summary>M-a, M-b, L (status mapping): MIM client failures must surface as classified, retryable errors.</summary>
public sealed class MimClientTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("mvr-test-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private MimAssistantClient Client(Func<HttpRequestMessage, HttpResponseMessage> respond, bool withToken = true)
    {
        var tokenFile = Path.Combine(_root, "token.bin");
        if (withToken) TokenStore.Save(tokenFile, "synthetic-test-token-" + new string('x', 20));
        var opt = Options.Create(new MimApiOptions { TokenFile = tokenFile, BaseUrl = "https://mim.test/api/" });
        return new MimAssistantClient(new FakeFactory(respond), new TokenProvider(opt), opt, NullLogger<MimAssistantClient>.Instance);
    }

    private static HttpResponseMessage Respond(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body) };

    [Fact]
    public async Task A_non_json_success_body_is_a_classified_api_error()
    {
        var mim = Client(_ => Respond(HttpStatusCode.OK, "<html>Sign in</html>"));

        var ex = await Assert.ThrowsAsync<MimApiException>(() => mim.GetJobHistoryAsync("job-1", CancellationToken.None));
        Assert.Equal("BAD_JSON", ex.Code);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "[{\"patientId\":\"SYNTH_PID\",\"patientName\":\"SYNTH^NAME\"")]
    [InlineData(HttpStatusCode.InternalServerError, "[{\"patientId\":\"SYNTH_PID\",\"patientName\":\"SYNTH^NAME\"}]")]
    public async Task A_failed_response_body_never_reaches_the_exception_message(HttpStatusCode status, string body)
    {
        var mim = Client(_ => Respond(status, body));

        var ex = await Assert.ThrowsAsync<MimApiException>(() => mim.GetJobHistoryAsync("job-1", CancellationToken.None));
        Assert.DoesNotContain("SYNTH_PID", ex.Message);
        Assert.DoesNotContain("SYNTH^NAME", ex.Message);
    }

    [Fact]
    public async Task A_missing_token_while_polling_is_a_classified_api_error()
    {
        var mim = Client(_ => Respond(HttpStatusCode.OK, "{}"), withToken: false);

        var ex = await Assert.ThrowsAsync<MimApiException>(() => mim.GetJobHistoryAsync("job-1", CancellationToken.None));
        Assert.Equal("TOKEN_UNAVAILABLE", ex.Code);
    }

    [Fact]
    public async Task A_missing_token_on_submit_is_not_sent()
    {
        var mim = Client(_ => throw new InvalidOperationException("must not be called"), withToken: false);

        var result = await mim.TransferAsync("{}", CancellationToken.None);
        Assert.Equal(TransferOutcome.NotSent, result.Outcome);
    }

    [Theory]
    [InlineData(HttpStatusCode.RequestTimeout, TransferOutcome.Uncertain)]      // 408: may or may not have been processed
    [InlineData(HttpStatusCode.TooManyRequests, TransferOutcome.NotSent)]       // 429: not processed; back off
    [InlineData(HttpStatusCode.BadRequest, TransferOutcome.Rejected)]
    [InlineData(HttpStatusCode.ServiceUnavailable, TransferOutcome.Uncertain)]
    public async Task Submit_status_codes_without_a_mim_code_are_classified(HttpStatusCode status, TransferOutcome expected)
    {
        var mim = Client(_ => Respond(status, "not json"));

        var result = await mim.TransferAsync("{}", CancellationToken.None);
        Assert.Equal(expected, result.Outcome);
    }

    private sealed class FakeFactory(Func<HttpRequestMessage, HttpResponseMessage> respond) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) =>
            new(new Handler(respond)) { BaseAddress = new Uri("https://mim.test/api/") };

        private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
                Task.FromResult(respond(request));
        }
    }
}
