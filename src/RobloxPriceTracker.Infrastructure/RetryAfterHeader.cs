namespace RobloxPriceTracker.Infrastructure;

/// <summary>
/// Reads both forms of the HTTP Retry-After header: delay-seconds and an HTTP-date.
/// </summary>
public static class RetryAfterHeader
{
    public static TimeSpan? GetDelay(HttpResponseMessage response, DateTimeOffset now)
    {
        var retry = response.Headers.RetryAfter;
        if (retry is null) return null;

        if (retry.Delta is { } delta)
            return delta > TimeSpan.Zero ? delta : TimeSpan.Zero;

        if (retry.Date is { } date)
        {
            var remaining = date - now;
            return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }

        return null;
    }
}
