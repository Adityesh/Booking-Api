using BookingApi.Contracts.Constants;
using BookingApi.Notifications.Constants;
using Wolverine;
using Wolverine.Postgresql;
using Wolverine.RabbitMQ;

var builder = Host.CreateApplicationBuilder(args);
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
var rabbitMqUri = builder.Configuration.GetConnectionString("RabbitMq");

builder.UseWolverine(opts =>
{
    opts.PersistMessagesWithPostgresql(connectionString ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection is not configured"), "wolverine_notifications");
    opts.UseRabbitMq(new Uri(rabbitMqUri ?? throw new InvalidOperationException("ConnectionStrings:RabbitMq is not configured")))
        .AutoProvision()
        .BindExchange(Exchanges.BookingCancelledByAdmin).ToQueue(Queues.BookingCancelledByAdmin)
        .BindExchange(Exchanges.WaitlistEntryExpired).ToQueue(Queues.WaitlistEntryExpired)
        .BindExchange(Exchanges.WaitlistEntryPromoted).ToQueue(Queues.WaitlistEntryPromoted);
    opts.ListenToRabbitQueue(Queues.BookingCancelledByAdmin).UseDurableInbox();
    opts.ListenToRabbitQueue(Queues.WaitlistEntryExpired).UseDurableInbox();
    opts.ListenToRabbitQueue(Queues.WaitlistEntryPromoted).UseDurableInbox();
});

var host = builder.Build();
host.Run();
