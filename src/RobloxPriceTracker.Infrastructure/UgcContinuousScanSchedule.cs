namespace RobloxPriceTracker.Infrastructure;

/// <summary>Single dispatcher-owned scan gate shared by startup, timer and manual refresh.</summary>
public sealed class UgcContinuousScanSchedule
{
    public enum Outcome { Complete, Partial, Failed }

    private DateTimeOffset _startedAt = DateTimeOffset.MinValue;
    private DateTimeOffset _nextAttemptAt = DateTimeOffset.MinValue;
    private int _consecutiveFailures;
    public bool IsRunning { get; private set; }
    public bool IsStopped { get; private set; }
    public DateTimeOffset NextAttemptAtUtc => _nextAttemptAt;

    public bool TryBegin(DateTimeOffset now)
    {
        if (IsStopped || IsRunning || now < _nextAttemptAt) return false;
        _startedAt = now;
        IsRunning = true;
        return true;
    }

    public void Finish(DateTimeOffset now, Outcome outcome)
    {
        if (!IsRunning) return;
        IsRunning = false;
        if (IsStopped) return;

        if (outcome == Outcome.Complete)
        {
            _consecutiveFailures = 0;
            // Preserve the ordinary one-minute request budget, even after a slow scan.
            var ordinary = _startedAt.AddMinutes(1);
            var minimumGap = now.AddSeconds(15);
            _nextAttemptAt = ordinary > minimumGap ? ordinary : minimumGap;
        }
        else if (outcome == Outcome.Partial)
        {
            _consecutiveFailures = 0;
            _nextAttemptAt = now.AddSeconds(90);
        }
        else
        {
            _consecutiveFailures = Math.Min(3, _consecutiveFailures + 1);
            _nextAttemptAt = now.AddMinutes(_consecutiveFailures switch { 1 => 2, 2 => 4, _ => 5 });
        }
    }

    public void Stop() => IsStopped = true;
}
