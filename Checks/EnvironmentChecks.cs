namespace Nrtk;

static class EnvironmentChecks
{
    public static void Run()
    {
        string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", name));
        var weather = new EnvironmentProfile
        {
            StartSecond = 64_797, DayLight = .75, NightLight = 0,
            Weather = [new(2_500_000, .4, .8, 10), new(5_000_000, 0, 0, 10)]
        };
        var scenario = Scenario.Read<Scenario>(Read("pass.json")) with
        {
            Environment = weather, GridPowerAvailable = true
        };
        var battle = Episode.Load(Read("catalog.json"), Scenario.Write(scenario));
        battle.Advance(3);
        var saved = Episode.Resume(battle.Snapshot());
        var sky = saved.Scenario.Environment;
        var night = sky.At(saved.NowUs);
        Check.That(weather.At(2_499_999).Fog == 0 && weather.At(2_500_000).Fog == .4 &&
            weather.At(2_999_999).Daylight == .75 && night.Daylight == 0 &&
            night.CloudLoss(0, 9) == 0 && night.CloudLoss(10, 1) == .8 &&
            saved.Scenario.GridPowerAvailable && sky.At(5_000_000).Fog == 0 &&
            sky.At(43_203_000_000).Daylight == .75 && sky.At(259_200_000_000).SecondOfDay == 64_797,
            "Model time, independent grid availability and altitude-specific weather survive a decision boundary save.");
        foreach (var invalid in new[]
        {
            weather with { Weather = [weather.Weather[0], weather.Weather[0]] },
            weather with { NightLight = -.1 }, weather with { DayLight = 1.1 }
        })
        {
            try
            {
                invalid.Validate();
                throw new Exception("Duplicate weather changes and out-of-range light levels must be rejected.");
            }
            catch (InvalidDataException) { }
        }
    }
}
