using BookingApi.Contracts.Constants;
using Wolverine;
using Wolverine.Postgresql;
using Wolverine.RabbitMQ;

var builder = Host.CreateApplicationBuilder(args);
builder.UseWolverine(opts =>
{
    var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
    var rabbitMqUri = builder.Configuration.GetConnectionString("RabbitMq");
    opts.PersistMessagesWithPostgresql(connectionString ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection is not configured"), "wolverine_notifications");
    opts.UseRabbitMq()
        .AutoProvision()
        .BindExchange(Exchanges.BookingCancelledByAdmin).ToQueue($"notifications.{Exchanges.BookingCancelledByAdmin}")
        .BindExchange(Exchanges.WaitlistEntryExpired).ToQueue($"notifications.{Exchanges.WaitlistEntryExpired}")
        .BindExchange(Exchanges.WaitlistEntryPromoted).ToQueue($"notifications.{Exchanges.WaitlistEntryPromoted}");
    opts.ListenToRabbitQueue($"notifications.{Exchanges.BookingCancelledByAdmin}").UseDurableInbox();
    opts.ListenToRabbitQueue($"notifications.{Exchanges.WaitlistEntryExpired}").UseDurableInbox();
    opts.ListenToRabbitQueue($"notifications.{Exchanges.WaitlistEntryPromoted}").UseDurableInbox();


});

var host = builder.Build();
host.Run();
