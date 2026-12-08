using BookingApi.Data;
using BookingApi.Jobs;
using BookingApi.Notifications.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wolverine;

namespace BookingApi.Tests.Fixtures;

// The JWT settings the test host runs with. Tests that craft their own tokens sign them with these.
public static class TestJwt
{
    public const string Key = "integration-test-signing-key-that-is-comfortably-longer-than-32-bytes";
    public const string Issuer = "booking-api-integration-tests";
    public const string Audience = "booking-api-integration-tests-clients";
}

// The real application, in memory, wired to the Testcontainers Postgres instead of the dev database.
public class ApiFactory : WebApplicationFactory<Program>
{
    private readonly string _connectionString;

    // The built host, for Wolverine's message tracking (TrackActivity is an IHost extension).
    public IHost AppHost { get; private set; } = null!;

    static ApiFactory()
    {
        // Environment variables are loaded by WebApplication.CreateBuilder before any line of Program.cs runs,
        // so they win over user-secrets and appsettings files AND are visible to code that reads configuration
        // eagerly while registering services (such as the JWT validation parameters). They also mean the tests
        // never depend on a developer's user-secrets being present.
        Environment.SetEnvironmentVariable("JwtSettings__Key", TestJwt.Key);
        Environment.SetEnvironmentVariable("JwtSettings__Issuer", TestJwt.Issuer);
        Environment.SetEnvironmentVariable("JwtSettings__Audience", TestJwt.Audience);
        Environment.SetEnvironmentVariable("JwtSettings__ExpiryMinutes", "60");

        // Program.cs requires a RabbitMQ connection string; it is never used, because ConfigureWebHost disables
        // every external Wolverine transport.
        Environment.SetEnvironmentVariable("ConnectionStrings__RabbitMq", "amqp://localhost");
    }

    public ApiFactory(string connectionString)
    {
        _connectionString = connectionString;

        // Wolverine's message storage reads this connection string while Program.cs registers services, before
        // ConfigureWebHost runs, so it has to arrive the same way as the JWT settings. Every factory uses the one
        // shared test container, so the process-wide value is the same for all of them.
        Environment.SetEnvironmentVariable("ConnectionStrings__DefaultConnection", connectionString);
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        AppHost = base.CreateHost(builder);
        return AppHost;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureServices(services =>
        {
            // 1. Point the app at the test container. EF Core registers more than just DbContextOptions<T>;
            //    leaving the options-configuration descriptor behind makes two providers collide at runtime.
            //    It is matched by name so this file does not depend on the type's (internal-ish) namespace.
            //    Both contexts: the API also reads the worker's notifications schema (NotificationsDbContext).
            Type[] contexts = [typeof(AppDbContext), typeof(NotificationsDbContext)];
            var databaseDescriptors = services.Where(d =>
                    (d.ServiceType.IsGenericType
                     && d.ServiceType.GetGenericTypeDefinition() == typeof(DbContextOptions<>)
                     && contexts.Contains(d.ServiceType.GenericTypeArguments[0])) ||
                    (d.ServiceType.IsGenericType
                     && d.ServiceType.GetGenericTypeDefinition().Name.StartsWith("IDbContextOptionsConfiguration")
                     && contexts.Contains(d.ServiceType.GenericTypeArguments[0])))
                .ToList();
            foreach (var descriptor in databaseDescriptors) services.Remove(descriptor);

            services.AddDbContext<AppDbContext>(options =>
                options.UseNpgsql(_connectionString).UseSnakeCaseNamingConvention());
            services.AddDbContext<NotificationsDbContext>(options =>
                options.UseNpgsql(_connectionString).UseSnakeCaseNamingConvention());

            // 2. No expiration job. It sweeps once at startup using the real clock, against a database shared
            //    with every other test class, and could expire rows those tests are relying on.
            var jobDescriptors = services.Where(d =>
                    d.ServiceType == typeof(IHostedService)
                    && d.ImplementationType == typeof(WaitlistExpirationService))
                .ToList();
            foreach (var descriptor in jobDescriptors) services.Remove(descriptor);

            // 3. No RabbitMQ. Published messages are still written to the outbox tables in the test database, but
            //    nothing is sent, so the tests need no broker (and never reach a developer's local one).
            services.DisableAllExternalWolverineTransports();
        });
    }
}