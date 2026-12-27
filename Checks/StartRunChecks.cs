namespace Nrtk;

static class StartRunChecks
{
    public static void Run()
    {
        StartRun profile = new(100, 2, 1, 10);
        RunSpan Span(double speed, double watts) => RunSpan.Advance(speed,
            profile.Drive(speed, watts).Acceleration, 25_000_000, profile.Limit);
        Check.That(Span(0, 100) == new RunSpan(25, 10, 5_000_000) &&
            Span(0, 50) == new RunSpan(100, 10, 20_000_000) &&
            Span(6, 0) == new RunSpan(18, 0, 6_000_000) &&
            RunSpan.Advance(6, -1, 10_000_000, 10, 10) == new RunSpan(10, 4, 2_000_000) &&
            profile.Drive(10, 100) == (100d / 3, 0) && Span(10, 100).Distance == 250,
            "Clip paid acceleration at the limit, keep moving at holding power and stop without reversing.");
    }
}
