using Testcontainers.PostgreSql;
using Microsoft.EntityFrameworkCore;
using BookingApi.Data;
using BookingApi.Notifications.Data;

namespace BookingApi.Tests.Fixtures;

public class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder()
        .WithImage("postgres:16")
        .WithDatabase("bookingapi_test")
        .WithUsername("test")
        .WithPassword("test")
        .Build();

    public string ConnectionString => _container.GetConnectionString();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(ConnectionString)
            .UseSnakeCaseNamingConvention()
            .Options;

        await using var context = new AppDbContext(options);
        await context.Database.MigrateAsync(); // applies your real migrations

        // The worker's schema lives in the same database (schema "notifications", its own history table).
        await using var notifications = new NotificationsDbContext(new DbContextOptionsBuilder<NotificationsDbContext>()
            .UseNpgsql(ConnectionString, n => n.MigrationsHistoryTable("__EFMigrationsHistory", "notifications"))
            .UseSnakeCaseNamingConvention()
            .Options);
        await notifications.Database.MigrateAsync();
    }

    public async Task DisposeAsync() => await _container.DisposeAsync();
}