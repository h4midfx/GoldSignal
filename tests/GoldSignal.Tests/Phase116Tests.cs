using System.Net;
using GoldSignal.Web.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace GoldSignal.Tests;

/// <summary>Phase 116: Telegram calls are tried again when the connection could not be opened.</summary>
[Collection("ConnectRetryStatics")]
public class Phase116Tests
{
    private sealed class Flaky(int failures, HttpRequestError error) : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (++Calls <= failures) throw new HttpRequestException(error, "dropped");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }

    private static HttpClient Client(Flaky inner) =>
        new(new ConnectRetryHandler(NullLogger<ConnectRetryHandler>.Instance) { InnerHandler = inner });

    [Fact]
    public async Task Retries_ssl_and_connect_failures()
    {
        var inner = new Flaky(2, HttpRequestError.SecureConnectionError);
        var response = await Client(inner).PostAsync("https://api.telegram.org/x", new StringContent("{}"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(3, inner.Calls);
    }

    [Fact]
    public async Task Gives_up_after_three_retries()
    {
        var inner = new Flaky(10, HttpRequestError.ConnectionError);
        await Assert.ThrowsAsync<HttpRequestException>(() => Client(inner).GetAsync("https://api.telegram.org/x"));
        Assert.Equal(4, inner.Calls);
    }

    [Fact]
    public async Task Does_not_repeat_when_the_request_may_have_arrived()
    {
        var inner = new Flaky(1, HttpRequestError.ResponseEnded);
        await Assert.ThrowsAsync<HttpRequestException>(() => Client(inner).GetAsync("https://api.telegram.org/x"));
        Assert.Equal(1, inner.Calls);
    }
}
