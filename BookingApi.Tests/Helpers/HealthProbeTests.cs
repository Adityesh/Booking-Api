using System.Net;
using BookingApi.Helpers;

namespace BookingApi.Tests.Helpers;

// The `healthcheck` verb's logic, without a server: a stub handler plays the API. Its exit code is what Docker reads,
// so "unhealthy" must come back as false, never as an exception that could be mistaken for something else.
public class HealthProbeTests
{
    private static readonly Uri Uri = new("http://localhost:8080/health/ready");

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        : HttpMessageHandler
    {
        public List<Uri?> Requested { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requested.Add(request.RequestUri);
            return respond(request, token);
        }
    }

    private static StubHandler Returning(HttpStatusCode status) =>
        new((_, _) => Task.FromResult(new HttpResponseMessage(status)));

    // ======================= ReadyUri =======================

    [Theory]
    [InlineData(null, 8080)]          // not set (dotnet run): Kestrel's container default
    [InlineData("", 8080)]
    [InlineData("5000", 5000)]
    [InlineData(" 5000 ", 5000)]
    [InlineData("5000;6000", 5000)]   // a list: the first port is enough
    [InlineData(";5000", 5000)]
    [InlineData("abc", 8080)]         // unreadable: fall back rather than build a broken URL
    [InlineData("0", 8080)]
    [InlineData("70000", 8080)]
    public void ReadyUri_UsesTheFirstValidPort_OrFallsBackTo8080(string? httpPorts, int expectedPort)
    {
        var uri = HealthProbe.ReadyUri(httpPorts);

        Assert.Equal(new Uri($"http://localhost:{expectedPort}/health/ready"), uri);
    }

    // ======================= CheckAsync =======================

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.NoContent)]
    public async Task Check_2xx_IsHealthy_AndCallsTheGivenUri(HttpStatusCode status)
    {
        var handler = Returning(status);
        using var http = new HttpClient(handler);

        Assert.True(await HealthProbe.CheckAsync(http, Uri));
        Assert.Equal([Uri], handler.Requested);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)] // what /health/ready answers when Postgres is down
    [InlineData(HttpStatusCode.NotFound)]           // a wrong path must not look healthy
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.TemporaryRedirect)]  // a redirect is not "ready" either
    public async Task Check_AnyOtherStatus_IsUnhealthy(HttpStatusCode status)
    {
        using var http = new HttpClient(Returning(status));

        Assert.False(await HealthProbe.CheckAsync(http, Uri));
    }

    [Fact]
    public async Task Check_ConnectionRefused_IsUnhealthy_NotAnException()
    {
        // The API isn't listening yet (still booting) or has died.
        using var http = new HttpClient(new StubHandler((_, _) =>
            throw new HttpRequestException("Connection refused", null, HttpStatusCode.ServiceUnavailable)));

        Assert.False(await HealthProbe.CheckAsync(http, Uri));
    }

    [Fact]
    public async Task Check_Timeout_IsUnhealthy()
    {
        // A hung API: HttpClient.Timeout fires and surfaces as a TaskCanceledException.
        using var http = new HttpClient(new StubHandler(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }))
        {
            Timeout = TimeSpan.FromMilliseconds(50)
        };

        Assert.False(await HealthProbe.CheckAsync(http, Uri));
    }

    [Fact]
    public async Task Check_CancelledByTheCaller_Throws_InsteadOfReportingUnhealthy()
    {
        // The timeout catch is filtered: a caller's cancellation is not swallowed as "unhealthy".
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        using var http = new HttpClient(Returning(HttpStatusCode.OK));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => HealthProbe.CheckAsync(http, Uri, cts.Token));
    }
}
