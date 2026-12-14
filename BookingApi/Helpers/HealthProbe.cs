namespace BookingApi.Helpers;

public static class HealthProbe
{
    public const string ReadyPath = "/health/ready";
    private const int DefaultPort = 8080;

    public static Uri ReadyUri(string? httpPorts)
    {
        var first = httpPorts?.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault();
        var port = int.TryParse(first, out var parsed) && parsed is > 0 and <= 65535 ? parsed : DefaultPort;
        return new Uri($"http://localhost:{port}{ReadyPath}");
    }

    public static async Task<bool> CheckAsync(HttpClient http, Uri uri, CancellationToken token = default)
    {
        try
        {
            using var response = await http.GetAsync(uri, token);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (TaskCanceledException) when (!token.IsCancellationRequested)
        {
            return false;
        }
    }
}
