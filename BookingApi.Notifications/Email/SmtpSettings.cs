namespace BookingApi.Notifications.Email;

/// <summary>Bound from the "Smtp" configuration section (Smtp__Host etc. as environment variables).</summary>
public sealed class SmtpSettings
{
    public const string SectionName = "Smtp";

    public string Host { get; init; } = string.Empty;
    public int Port { get; init; }
    public string From { get; init; } = string.Empty;
    public string FromName { get; init; } = "BookingApi";

    /// <summary>Per-operation timeout for connect / send, so a hung server cannot block the queue for minutes.</summary>
    public int TimeoutSeconds { get; init; } = 10;
}
