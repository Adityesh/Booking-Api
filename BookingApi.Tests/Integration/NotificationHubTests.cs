using System.Net;
using System.Text.Json;
using System.Threading.Channels;
using BookingApi.Contracts.Events;
using BookingApi.Data;
using BookingApi.Tests.Fixtures;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Wolverine;

namespace BookingApi.Tests.Integration;

// The SignalR hub through the real pipeline: who may connect, and who receives a push. RabbitMQ is disabled in tests,
// so NotificationCreated is handed to Wolverine in process; everything after the queue is the real code.
[Collection("Postgres")]
public class NotificationHubTests(PostgresFixture fixture) : ApiTestBase(fixture)
{
    private const string Hub = "/api/hubs/notifications";
    private const string Negotiate = Hub + "/negotiate?negotiateVersion=1";

    // Literal on purpose, not NotificationHub.NotificationCreated: the web app listens for this exact string, so
    // renaming the constant must fail a test.
    private const string EventName = "notificationCreated";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    // ---------- helpers ----------

    private static string WithQueryToken(string url, string token) =>
        $"{url}{(url.Contains('?') ? '&' : '?')}access_token={Uri.EscapeDataString(token)}";

    // Connects the way a browser does: a WebSocket with the token in the query string and no Authorization header.
    private HubConnection BuildConnection(string token) => new HubConnectionBuilder()
        .WithUrl(WithQueryToken($"https://localhost{Hub}", token), options =>
        {
            options.SkipNegotiation = true;
            options.Transports = HttpTransportType.WebSockets;
            options.WebSocketFactory = async (context, ct) =>
                await Factory.Server.CreateWebSocketClient().ConnectAsync(context.Uri, ct);
        })
        .Build();

    // Connects, and returns everything the connection receives, in order.
    private static async Task<ChannelReader<int>> ListenAsync(HubConnection connection)
    {
        var received = Channel.CreateUnbounded<int>();
        connection.On<JsonElement>(EventName,
            payload => received.Writer.TryWrite(payload.GetProperty("notificationId").GetInt32()));
        await connection.StartAsync();

        // StartAsync returns on the handshake response, which the server sends just BEFORE it registers the connection
        // for its user, so an immediate push could miss it. An answer to any call, even an error for a method that
        // doesn't exist, means the registration is done.
        await Assert.ThrowsAsync<HubException>(() => connection.InvokeAsync("NoSuchMethod"));
        return received.Reader;
    }

    private static async Task<int> NextAsync(ChannelReader<int> received)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        return await received.ReadAsync(timeout.Token);
    }

    private async Task HandleAsync(NotificationCreated message)
    {
        using var scope = Factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IMessageBus>().InvokeAsync(message);
    }

    // ---------- who may connect ----------

    [Fact]
    public async Task Negotiate_WithoutToken_Returns401()
    {
        var user = await CreateUserWithTokenAsync();

        // Control: the same request with a token is accepted.
        using var signedIn = CreateClient(user.Token);
        Assert.Equal(HttpStatusCode.OK, (await signedIn.PostAsync(Negotiate, null)).StatusCode);

        using var anonymous = CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync(Negotiate, null)).StatusCode);
    }

    [Fact]
    public async Task QueryStringToken_WorksOnTheHub_ButNotOnTheRestOfTheApi()
    {
        var user = await CreateUserWithTokenAsync();
        using var client = CreateClient();

        var hub = await client.PostAsync(WithQueryToken(Negotiate, user.Token), null);
        var api = await client.GetAsync(WithQueryToken($"{Routes.Booking}/me", user.Token));

        Assert.Equal(HttpStatusCode.OK, hub.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, api.StatusCode);

        // Control: that 401 is about where the token was, not about the token or the route.
        using var withHeader = CreateClient(user.Token);
        Assert.Equal(HttpStatusCode.OK, (await withHeader.GetAsync($"{Routes.Booking}/me")).StatusCode);
    }

    [Fact]
    public async Task QueryStringToken_IsFullyValidated()
    {
        var user = await SeedUserAsync();
        using var client = CreateClient();

        async Task<HttpStatusCode> ConnectWith(string token) =>
            (await client.PostAsync(WithQueryToken(Negotiate, token), null)).StatusCode;

        // Control: a crafted token with the right key and expiry is accepted.
        Assert.Equal(HttpStatusCode.OK, await ConnectWith(CreateToken(user.Id, UserRole.User)));

        Assert.Equal(HttpStatusCode.Unauthorized, await ConnectWith(
            CreateToken(user.Id, UserRole.User, signingKey: "a-different-signing-key-that-is-also-longer-than-32-bytes")));
        // Further back than the 5 minutes of clock skew the JWT handler allows.
        Assert.Equal(HttpStatusCode.Unauthorized, await ConnectWith(
            CreateToken(user.Id, UserRole.User, expires: DateTime.UtcNow.AddMinutes(-10))));
    }

    // ---------- who receives a push ----------

    [Fact]
    public async Task NotificationCreated_ReachesEveryConnectionOfThatUser_AndNobodyElse()
    {
        var target = await SeedUserAsync();
        var other = await SeedUserAsync();
        var targetToken = CreateToken(target.Id, UserRole.User);
        await using var firstTab = BuildConnection(targetToken);
        await using var secondTab = BuildConnection(targetToken);
        await using var otherUser = BuildConnection(CreateToken(other.Id, UserRole.User));
        var firstTabReceived = await ListenAsync(firstTab);
        var secondTabReceived = await ListenAsync(secondTab);
        var otherReceived = await ListenAsync(otherUser);

        await HandleAsync(new NotificationCreated(target.Id, NotificationId: 101));
        // Sent second, so if the first push had also gone to this user, 101 would arrive before 202. That proves
        // "received nothing" without waiting for a timeout.
        await HandleAsync(new NotificationCreated(other.Id, NotificationId: 202));

        Assert.Equal(101, await NextAsync(firstTabReceived));
        Assert.Equal(101, await NextAsync(secondTabReceived));
        Assert.Equal(202, await NextAsync(otherReceived));
    }

    [Fact]
    public async Task NotificationCreated_ForAUserWhoIsNotConnected_DoesNotFail()
    {
        var offline = await SeedUserAsync();

        // Throws if the handler does. An exception here would mean retries and a dead letter for every offline user.
        await HandleAsync(new NotificationCreated(offline.Id, NotificationId: 303));
    }

    // ---------- token expiry ----------

    [Fact]
    public async Task Connection_IsClosedWhenItsTokenExpires()
    {
        var user = await SeedUserAsync();
        await using var shortLived = BuildConnection(
            CreateToken(user.Id, UserRole.User, expires: DateTime.UtcNow.AddSeconds(3)));
        await using var longLived = BuildConnection(CreateToken(user.Id, UserRole.User));
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        shortLived.Closed += _ =>
        {
            closed.TrySetResult();
            return Task.CompletedTask;
        };
        await ListenAsync(shortLived);
        await ListenAsync(longLived);

        await closed.Task.WaitAsync(Timeout);

        // Control: only the expired one was closed.
        Assert.Equal(HubConnectionState.Connected, longLived.State);
    }
}
