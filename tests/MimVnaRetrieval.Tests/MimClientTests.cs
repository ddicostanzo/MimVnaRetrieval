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

    [Theory]
    [InlineData(HttpStatusCode.OK, "{\"patientId\":\"SYNTH_PID\",\"startTime\":")]
    [InlineData(HttpStatusCode.BadRequest, "{\"machineParsableError\":\"BAD_FILTER\",\"userFriendlyMessage\":\"No match for SYNTH_PID\"}")]
    public async Task A_failed_get_never_puts_body_text_in_the_exception_message(HttpStatusCode status, string body)
    {
        var mim = Client(_ => Respond(status, body));

        var ex = await Assert.ThrowsAsync<MimApiException>(() => mim.GetJobHistoryAsync("job-1", CancellationToken.None));
        Assert.DoesNotContain("SYNTH_PID", ex.Message);
    }

    [Fact]
    public async Task A_failed_get_without_a_mim_error_reports_the_body_length()
    {
        var mim = Client(_ => Respond(HttpStatusCode.BadGateway, "<html>Bad gateway</html>"));

        var ex = await Assert.ThrowsAsync<MimApiException>(() => mim.GetJobHistoryAsync("job-1", CancellationToken.None));
        Assert.Contains("24 chars", ex.Message);
    }

    [Fact]
    public async Task An_empty_success_body_is_classified_as_empty()
    {
        var mim = Client(_ => Respond(HttpStatusCode.OK, ""));

        var ex = await Assert.ThrowsAsync<MimApiException>(() => mim.GetJobHistoryAsync("job-1", CancellationToken.None));
        Assert.Equal("EMPTY", ex.Code);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "{\"acknowledged\":true,\"jobIds\":[\"SYNTH_PID,1\"]}", "UNEXPECTED_JOB_ID")]
    [InlineData(HttpStatusCode.OK, "<html>SYNTH_PID</html>", "UNEXPECTED_RESPONSE")]
    [InlineData(HttpStatusCode.BadRequest, "<html>SYNTH_PID</html>", "HTTP_400")]
    [InlineData(HttpStatusCode.BadRequest, "{\"machineParsableError\":\"BAD_FILTER\",\"userFriendlyMessage\":\"No match for SYNTH_PID\"}", "BAD_FILTER")]
    public async Task A_transfer_result_message_never_carries_body_text(HttpStatusCode status, string body, string code)
    {
        var mim = Client(_ => Respond(status, body));

        var result = await mim.TransferAsync("{}", CancellationToken.None);
        Assert.Equal(code, result.ErrorCode);
        Assert.DoesNotContain("SYNTH_PID", result.Message);
        Assert.Contains($"{body.Length} chars", result.Message);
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

    [Theory]
    [InlineData(HttpStatusCode.RequestTimeout)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task A_no_series_body_on_an_uncertain_http_response_does_not_permit_a_retry(HttpStatusCode status)
    {
        var mim = Client(_ => Respond(status, "{\"machineParsableError\":\"NO_SERIES\"}"));
        var result = await mim.TransferAsync("{}", CancellationToken.None);
        Assert.Equal(TransferOutcome.Uncertain, result.Outcome);
    }

    [Fact]
    public async Task Duplicate_job_ids_are_not_an_acknowledgement()
    {
        var mim = Client(_ => Respond(HttpStatusCode.OK, "{\"acknowledged\":true,\"jobIds\":[\"A\",\"a\"]}"));
        Assert.Equal(TransferOutcome.Uncertain, (await mim.TransferAsync("{}", CancellationToken.None)).Outcome);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"jobs\":[null]}")]
    [InlineData("{\"jobs\":[{\"jobId\":\"A\",\"status\":\"RUNNING\"}]}")]
    public async Task A_missing_or_inconsistent_activity_list_invalidates_the_scan(string body)
    {
        var mim = Client(_ => Respond(HttpStatusCode.OK, body));
        await Assert.ThrowsAsync<MimApiException>(() =>
            mim.GetRecentActivityAsync("FINISHED", DateTimeOffset.UtcNow, CancellationToken.None));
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
