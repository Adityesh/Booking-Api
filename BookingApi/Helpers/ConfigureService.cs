using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using BookingApi.Contracts.Constants;
using BookingApi.Contracts.Events;
using BookingApi.Data;
using BookingApi.Jobs;
using BookingApi.Notifications.Data;
using BookingApi.Service;
using FluentValidation;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Wolverine;
using Wolverine.EntityFrameworkCore;
using Wolverine.Postgresql;
using Wolverine.RabbitMQ;

namespace BookingApi.Helpers;

public static class ConfigureService
{
    extension(IServiceCollection services)
    {
        // The JSON wire format, applied to BOTH option sets: MVC's JsonOptions is what controllers serialize with,
        // while the OpenAPI generator reads the Minimal API (Http.Json) options. Setting only one makes the document
        // disagree with what the API actually sends.
        public void ConfigureJson()
        {
            services.Configure<Microsoft.AspNetCore.Mvc.JsonOptions>(o => ApplyWireFormat(o.JsonSerializerOptions));
            services.ConfigureHttpJsonOptions(o => ApplyWireFormat(o.SerializerOptions));
        }

        public void ConfigureCors()
        {
            services.AddCors(options =>
            {
                options.AddPolicy("AllowFrontend", policy =>
                {
                    policy.WithOrigins("http://localhost:3000", "http://localhost:5173")
                        .AllowAnyHeader()
                        .AllowAnyMethod();
                });
            });
        }

        public void ConfigureAuthentication(IConfiguration configuration)
        {
            services.AddAuthorization();
            services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                .AddJwtBearer(options =>
                {
                    options.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuer = true,
                        ValidateAudience = true,
                        ValidateLifetime = true,
                        ValidateIssuerSigningKey = true,
                        ValidIssuer = configuration["JwtSettings:Issuer"],
                        ValidAudience = configuration["JwtSettings:Audience"],
                        IssuerSigningKey = new SymmetricSecurityKey(
                            Encoding.UTF8.GetBytes(configuration["JwtSettings:Key"]!))
                    };
                    options.Events = new JwtBearerEvents
                    {
                        // Browsers can't set an Authorization header on a WebSocket, so the SignalR client sends the
                        // JWT as ?access_token=. Accepted for hubs only: URLs end up in logs and browser history.
                        // When no token is set here, the handler reads the Authorization header as usual.
                        OnMessageReceived = context =>
                        {
                            var accessToken = context.Request.Query["access_token"].ToString();
                            if (!string.IsNullOrEmpty(accessToken) &&
                                context.Request.Path.StartsWithSegments("/api/hubs"))
                            {
                                context.Token = accessToken;
                            }

                            return Task.CompletedTask;
                        }
                    };
                });
        }

        public void ConfigureDbContext(IConfiguration configuration)
        {
            services.AddDbContext<AppDbContext>(options =>
                options
                    .UseNpgsql(configuration.GetConnectionString("DefaultConnection"))
                    .UseSnakeCaseNamingConvention());
            
            services.AddDbContext<NotificationsDbContext>(options =>
                options
                    .UseNpgsql(configuration.GetConnectionString("DefaultConnection"), n => n.MigrationsHistoryTable("__EFMigrationsHistory", "notifications"))
                    .UseSnakeCaseNamingConvention());
        }

        public void ConfigureScopedService()
        {
            services.AddScoped<IAuthService, AuthService>();
            services.AddScoped<IResourceService, ResourceService>();
            services.AddScoped<IBookingService, BookingService>();
            services.AddScoped<IWaitlistService, WaitlistService>();
            services.AddScoped<IAuditLogService, AuditLogService>();
            services.AddScoped<IReportService, ReportService>();
            services.AddScoped<IAdminService, AdminService>();
            services.AddScoped<IRefreshTokenService, RefreshTokenService>();
            services.AddScoped<IEventOutbox, WolverineOutbox>();
            services.AddScoped<INotificationService, NotificationService>();
        }

        public void ConfigureValidation()
        {
            services.AddValidatorsFromAssemblyContaining<Program>();
        }

        public void ConfigureBackgroundServices()
        {
            services.AddHostedService<WaitlistExpirationService>();
        }

        public void ConfigureAppOptions(IConfiguration config)
        {
            services.AddOptions<RefreshTokenOptions>()
                .Bind(config.GetSection("RefreshToken"))
                .Validate(o => o.LifetimeDays > 0 && o.AbsoluteLifetimeDays >= o.LifetimeDays && o.ReuseGraceSeconds >= 0,
                    "RefreshToken settings are invalid")
                .ValidateOnStart();
        }

        public void ConfigureHealthChecks()
        {
            services.AddHealthChecks().AddDbContextCheck<AppDbContext>(tags: ["ready"]);
        }

        public void ConfigureSignalR()
        {
            services.AddSignalR();
        }


    }

    extension(WebApplicationBuilder builder)
    {
        public void ConfigureMessaging()
        {
            var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
            var rabbitMqUri = builder.Configuration.GetConnectionString("RabbitMq");
            builder.Host.UseWolverine(opts =>
            {
                opts.PersistMessagesWithPostgresql(connectionString ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection is not configured"), "wolverine");
                opts.UseEntityFrameworkCoreTransactions();
                // One queue per API instance, so every instance gets every event and the one holding the user's
                // SignalR connection can push it. A shared queue would hand each event to a single, random instance.
                var notificationCreatedQueue = $"api.notification-created.{Environment.MachineName}";
                opts.UseRabbitMq(new Uri(rabbitMqUri ?? throw new InvalidOperationException("ConnectionStrings:RabbitMq is not configured")))
                    .AutoProvision()
                    // Throwaway: a push missed while this instance is down is worthless, clients refetch on reconnect.
                    .BindExchange(Exchanges.NotificationCreated).ToQueue(notificationCreatedQueue, queue =>
                    {
                        // Deleted when this instance disconnects; x-expires (ms) also removes it if no consumer ever
                        // attached. Not IsDurable = false: RabbitMQ 4.4 refuses non-durable, non-exclusive queues.
                        queue.AutoDelete = true;
                        queue.Arguments["x-expires"] = (int)TimeSpan.FromMinutes(30).TotalMilliseconds;
                    });
                opts.ListenToRabbitQueue(notificationCreatedQueue);
                opts.PublishMessage<BookingCancelledByAdmin>().ToRabbitExchange(Exchanges.BookingCancelledByAdmin)
                    .UseDurableOutbox();
                opts.PublishMessage<WaitlistEntryExpired>().ToRabbitExchange(Exchanges.WaitlistEntryExpired)
                    .UseDurableOutbox();
                opts.PublishMessage<WaitlistEntryPromoted>().ToRabbitExchange(Exchanges.WaitlistEntryPromoted)
                    .UseDurableOutbox();
                
            });
        }
    }

    // Strict: the web defaults accept "42" for an int, so OpenAPI documents every int as integer|string.
    // String enums: "Confirmed", not 0 — readable, and the same names the database already stores.
    private static void ApplyWireFormat(JsonSerializerOptions options)
    {
        options.NumberHandling = JsonNumberHandling.Strict;
        options.Converters.Add(new JsonStringEnumConverter());
    }
}
