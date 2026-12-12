using Expedition.Simulation.Content;
using Expedition.Simulation.History;
using Expedition.Simulation.Scenarios;
using Expedition.Simulation.World;

namespace Expedition.Simulation.Tests;

public class PassAsternTests
{
    private static readonly GameContent Shipped = ContentLoader.LoadFromDirectory(Path.Combine(AppContext.BaseDirectory, "data"));

    // A fair wind with the given weather foreseen to come in a minute: what comes, and whether it was said to pass.
    private static (string Weather, bool Passed) Arrives(ulong seed, string foreseen)
    {
        var runner = TestDeckScenario.Create(Shipped, seed);
        var ship = runner.Campaign.Voyage!;
        ship.WeatherId = "weather.fair";
        ship.NextWeatherId = foreseen;
        ship.WeatherUntilTick = runner.Campaign.Clock.Tick + 1;
        runner.Advance(2);
        return (ship.WeatherId, runner.Campaign.Chronicle.Entries.Any(e => e.Kind == ChronicleEntryKind.PassedAstern));
    }

    [Fact]
    public void SomeGalesPassAstern()
    {
        var results = Enumerable.Range(1, 80).Select(seed => Arrives((ulong)seed, "weather.gale")).ToList();
        var passed = results.Count(r => r.Passed);

        Assert.InRange(passed, 12, 40);
        Assert.All(results, r => Assert.Equal(r.Passed ? "weather.fresh" : "weather.gale", r.Weather));
    }

    [Fact]
    public void AStormDoesNotPass()
    {
        Assert.All(Enumerable.Range(1, 40), seed => Assert.Equal(("weather.storm", false), Arrives((ulong)seed, "weather.storm")));
    }

    [Fact]
    public void ItIsToldInTheChronicle()
    {
        var seed = Enumerable.Range(1, 80).First(s => Arrives((ulong)s, "weather.gale").Passed);
        var runner = TestDeckScenario.Create(Shipped, (ulong)seed);
        var ship = runner.Campaign.Voyage!;
        ship.WeatherId = "weather.fair";
        ship.NextWeatherId = "weather.gale";
        ship.WeatherUntilTick = runner.Campaign.Clock.Tick + 1;
        runner.Advance(2);

        var entry = runner.Campaign.Chronicle.Entries.Last(e => e.Kind == ChronicleEntryKind.PassedAstern);
        Assert.Equal("The gale passed astern: a dark line on the water, a lash of rain, and then a fresh breeze.", new ChronicleFormatter(runner.Campaign, Shipped).Format(entry));
    }
}
