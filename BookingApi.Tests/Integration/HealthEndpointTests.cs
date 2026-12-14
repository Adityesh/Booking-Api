using System.Net;
using BookingApi.Data;
using BookingApi.Tests.Fixtures;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BookingApi.Tests.Integration;

// /health/live and /health/ready through the real pipeline. Docker calls them without a token, so they must be
// anonymous; they are public, so they must say only Healthy/Unhealthy; and readiness must actually depend on Postgres.
[Collection("Postgres")]
public class HealthEndpointTests(PostgresFixture fixture) : ApiTestBase(fixture)
{
    private const string Live = "/health/live";
    private const string Ready = "/health/ready";

    // Nothing listens on port 1, so the readiness check's connection attempt fails at once.
    private const string UnreachableDatabase = "Host=127.0.0.1;Port=1;Database=none;Username=none;Password=none;Timeout=3";

    [Theory]
    [InlineData(Live)]
    [InlineData(Ready)]
    public async Task Anonymous_GetsHealthy_AsPlainTextThatIsNeverCached(string route)
    {
        using var client = CreateClient(); // no token: Docker has none

        var response = await client.GetAsync(route);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync()); // no per-check details on a public route
        Assert.Equal("text/plain", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public async Task DatabaseDown_ReadyIs503_ButLiveStays200()
    {
        // A database outage makes the API "not ready" (stop routing to it), not "dead" (restart it).
        // Only AppDbContext is swapped, so the rest of the host, Wolverine's storage included, still starts normally.
        using var factory = Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddScoped(_ => new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(UnreachableDatabase)
                .UseSnakeCaseNamingConvention()
                .Options))));
        using var client = factory.CreateClient();

        var ready = await client.GetAsync(Ready);
        var live = await client.GetAsync(Live);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        Assert.Equal("Unhealthy", await ready.Content.ReadAsStringAsync()); // the failure reason is not leaked
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
    }
}
