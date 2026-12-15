using BookingApi.Contracts.Constants;
using BookingApi.Contracts.Events;
using BookingApi.Notifications.Constants;
using BookingApi.Notifications.Data;
using BookingApi.Notifications.Email;
using BookingApi.Notifications.Messages;
using Microsoft.EntityFrameworkCore;
using Wolverine;
using Wolverine.EntityFrameworkCore;
using Wolverine.Postgresql;
using Wolverine.RabbitMQ;

var builder = Host.CreateApplicationBuilder(args);
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
                       ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection is not configured");
var rabbitMqUri = builder.Configuration.GetConnectionString("RabbitMq")
                  ?? throw new InvalidOperationException("ConnectionStrings:RabbitMq is not configured");

builder.Services.AddDbContextWithWolverineIntegration<NotificationsDbContext>(o =>
        o.UseNpgsql(connectionString, n => n.MigrationsHistoryTable("__EFMigrationsHistory", "notifications"))
        .UseSnakeCaseNamingConvention());

// Fail at startup, not on the first email, when the SMTP settings are missing.
builder.Services.AddOptions<SmtpSettings>()
    .Bind(builder.Configuration.GetSection(SmtpSettings.SectionName))
    .Validate(s => !string.IsNullOrWhiteSpace(s.Host) && s.Port > 0 && !string.IsNullOrWhiteSpace(s.From),
        "Smtp:Host, Smtp:Port and Smtp:From must be configured")
    .ValidateOnStart();
builder.Services.AddSingleton<IEmailSender, SmtpEmailSender>();

builder.UseWolverine(opts =>
{
    opts.PersistMessagesWithPostgresql(connectionString, "wolverine_notifications");
    opts.UseRabbitMq(new Uri(rabbitMqUri))
        .AutoProvision()
        .BindExchange(Exchanges.BookingCancelledByAdmin).ToQueue(Queues.BookingCancelledByAdmin)
        .BindExchange(Exchanges.WaitlistEntryExpired).ToQueue(Queues.WaitlistEntryExpired)
        .BindExchange(Exchanges.WaitlistEntryPromoted).ToQueue(Queues.WaitlistEntryPromoted);
    opts.ListenToRabbitQueue(Queues.BookingCancelledByAdmin).UseDurableInbox();
    opts.ListenToRabbitQueue(Queues.WaitlistEntryExpired).UseDurableInbox();
    opts.ListenToRabbitQueue(Queues.WaitlistEntryPromoted).UseDurableInbox();
    opts.UseEntityFrameworkCoreTransactions();
    opts.Policies.AutoApplyTransactions();
    opts.PublishMessage<SendNotificationEmail>().ToLocalQueue("notification-emails");
    opts.LocalQueue("notification-emails").UseDurableInbox();
    opts.PublishMessage<NotificationCreated>().ToRabbitExchange(Exchanges.NotificationCreated)
        .UseDurableOutbox();
});

var host = builder.Build();
host.Run();
