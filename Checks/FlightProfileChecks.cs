namespace Nrtk;

static class FlightProfileChecks
{
    public static void Run()
    {
        var aircraft = FlightProfile.Heavy;
        aircraft.Validate(460);
        var wing = aircraft.Wing!;
        // At half load the lower edge is (3.25,135), reference (5,87.5), fast (8.5,152.5).
        Check.That(wing.Limit(.5, 2, 1, 111.25, 100) == (4.125, 0, 111.25) &&
            wing.Limit(.5, 6.75, 1, 130, 100) == (6.75, .1, 130) &&
            wing.Limit(.5, 6.75, -1, 130, 100) == (6.75, -1, 120),
            "Interpolate loaded nodes first, pay for horizontal flight before climb and never credit a descent.");
        try
        {
            aircraft.Validate(180);
            throw new Exception("Full-load transition would stall even with an unlimited source.");
        }
        catch (ArgumentException) { }
    }
}
