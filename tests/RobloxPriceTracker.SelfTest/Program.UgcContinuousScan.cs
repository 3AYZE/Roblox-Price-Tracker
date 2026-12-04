using RobloxPriceTracker.Infrastructure;
using Outcome = RobloxPriceTracker.Infrastructure.UgcContinuousScanSchedule.Outcome;

internal static partial class Program
{
    static Task TestUgcContinuousScanScheduleAsync()
    {
        var start = new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
        var scan = new UgcContinuousScanSchedule();
        AssertTrue(scan.TryBegin(start));
        AssertTrue(scan.IsRunning);
        AssertTrue(!scan.TryBegin(start.AddSeconds(15))); // timer while scanning
        scan.Finish(start.AddSeconds(20), Outcome.Complete);
        AssertTrue(!scan.TryBegin(start.AddSeconds(59))); // manual refresh uses the same gate
        AssertTrue(scan.TryBegin(start.AddMinutes(1))); // next pass, no visibility input
        scan.Finish(start.AddMinutes(2), Outcome.Partial);
        AssertTrue(!scan.TryBegin(start.AddMinutes(3)));
        var next = start.AddSeconds(210);
        AssertTrue(scan.TryBegin(next));

        foreach (var minutes in new[] { 2, 4, 5, 5 })
        {
            scan.Finish(next, Outcome.Failed);
            next = next.AddMinutes(minutes);
            AssertTrue(!scan.TryBegin(next.AddSeconds(-1)));
            AssertTrue(scan.TryBegin(next));
        }

        var slowCompletion = next.AddMinutes(2);
        scan.Finish(slowCompletion, Outcome.Complete);
        AssertTrue(!scan.TryBegin(slowCompletion));
        AssertTrue(scan.TryBegin(slowCompletion.AddSeconds(15)));
        scan.Finish(slowCompletion.AddSeconds(20), Outcome.Failed);
        AssertTrue(scan.TryBegin(slowCompletion.AddSeconds(140))); // reset after recovery
        scan.Stop(); // actual exit, not minimizing or switching pages
        scan.Finish(slowCompletion.AddSeconds(141), Outcome.Complete);
        AssertTrue(!scan.IsRunning);
        AssertTrue(!scan.TryBegin(slowCompletion.AddHours(1)));
        return Task.CompletedTask;
    }
}
