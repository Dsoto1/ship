using Expedition.Simulation.Content;
using Expedition.Simulation.History;
using Expedition.Simulation.Scenarios;
using Expedition.Simulation.Voyage;
using Expedition.Simulation.World;

namespace Expedition.Simulation.Tests;

public class PassageTests
{
    private static readonly GameContent Shipped = ContentLoader.LoadFromDirectory(Path.Combine(AppContext.BaseDirectory, "data"));

    // Plays the test deck's voyage to its end (or the day limit), answering everything with its first choice.
    private static SimulationRunner Sail(int days, ulong seed = 3)
    {
        var runner = TestDeckScenario.Create(Shipped, seed);
        for (var hour = 0; hour < days * 24 && runner.Campaign.Voyage!.Outcome == VoyageOutcome.UnderWay; hour++)
        {
            runner.Advance(60);
            if (runner.Campaign.PendingEvent is not null)
            {
                runner.ResolveEvent(runner.OfferedChoices().First(c => c.Available).Choice.Id);
            }
        }

        return runner;
    }

    private static List<ChronicleEntry> Beats(SimulationRunner runner) =>
        runner.Campaign.Chronicle.Entries.Where(e => e.Kind == ChronicleEntryKind.PassageBeat).ToList();

    [Fact]
    public void TheFirstDaysClearTheLand()
    {
        var beats = Beats(Sail(4));

        var headland = Assert.Single(beats, b => b.Get(ChronicleParameters.Reason) == SimulationRunner.PassageBeats.Headland);
        Assert.Equal("1", headland.Get(ChronicleParameters.Level));
        var alone = Assert.Single(beats, b => b.Get(ChronicleParameters.Reason) == SimulationRunner.PassageBeats.Alone);
        Assert.Equal("2", alone.Get(ChronicleParameters.Level));
        Assert.True(alone.Tick > headland.Tick);
    }

    [Fact]
    public void TheCoastShowsItsSignsInOrderAndOpensTheLastAct()
    {
        var runner = Sail(45);
        var signs = Beats(runner).Where(b => SimulationRunner.PassageBeats.Signs.Any(s => s.Key == b.Get(ChronicleParameters.Reason))).ToList();

        Assert.True(signs.Count >= 3, $"Only {signs.Count} signs of the coast.");
        Assert.Equal("3", signs[0].Get(ChronicleParameters.Level));
        Assert.All(signs.Skip(1), s => Assert.Equal("0", s.Get(ChronicleParameters.Level)));
        var order = SimulationRunner.PassageBeats.Signs.Select(s => s.Key).ToList();
        var seen = signs.Select(s => order.IndexOf(s.Get(ChronicleParameters.Reason)!)).ToList();
        Assert.Equal(seen.Order(), seen);
        Assert.Equal(seen.Count, seen.Distinct().Count());
    }

    [Fact]
    public void EveryBeatReadsAsALine()
    {
        var runner = Sail(45);
        var formatter = new ChronicleFormatter(runner.Campaign, Shipped);
        foreach (var beat in Beats(runner))
        {
            var text = formatter.Format(beat);
            Assert.DoesNotContain("sails on.", text);
            Assert.DoesNotContain("{", text);
            Assert.True(char.IsUpper(text[0]), text);
        }
    }
}
