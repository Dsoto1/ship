using Expedition.Simulation.Campaign;
using Expedition.Simulation.Content;
using Expedition.Simulation.Scenarios;
using Expedition.Simulation.World;

namespace Expedition.Simulation.Tests;

public class MorningQuestionTests
{
    private static readonly GameContent Shipped = ContentLoader.LoadFromDirectory(Path.Combine(AppContext.BaseDirectory, "data"));

    // The shipped content without the morning questions: a copy of data/ less events/morning.json.
    private static GameContent WithoutMorning()
    {
        var source = Path.Combine(AppContext.BaseDirectory, "data");
        var copy = Path.Combine(Path.GetTempPath(), $"expedition-nomorning-{Guid.NewGuid():N}");
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(copy, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        File.Delete(Path.Combine(copy, "events", "morning.json"));
        try
        {
            return ContentLoader.LoadFromDirectory(copy);
        }
        finally
        {
            Directory.Delete(copy, true);
        }
    }

    private static SimulationRunner Setup(ulong seed = CampaignState.DefaultSeed) => TestDeckScenario.Create(Shipped, seed);

    // Plays hour by hour, answering everything with its first choice, and notes what was asked and when.
    private static List<(long Tick, string Id)> Play(SimulationRunner runner, int days)
    {
        var seen = new List<(long, string)>();
        for (var hour = 0; hour < days * 24; hour++)
        {
            runner.Advance(60);
            if (runner.Campaign.PendingEvent is { } pending)
            {
                seen.Add((pending.Tick, pending.DefinitionId));
                runner.ResolveEvent(runner.OfferedChoices().First(c => c.Available).Choice.Id);
            }
        }

        return seen;
    }

    [Fact]
    public void MorningQuestionsAreAskedAtEightByTheOfficerAndOnlyOnce()
    {
        var runner = Setup();
        var asked = Play(runner, 12).Where(e => Shipped.Events[e.Id].Trigger.Morning).ToList();

        Assert.NotEmpty(asked);
        Assert.All(asked, e => Assert.Equal(SimulationRunner.MorningHour * SimulationClock.TicksPerHour, e.Tick % SimulationClock.TicksPerDay));
        Assert.Equal(asked.Count, asked.Select(e => e.Tick / SimulationClock.TicksPerDay).Distinct().Count());
    }

    [Fact]
    public void TheOfficerAsksAndIsNotTheCaptain()
    {
        var runner = Setup();
        for (var hour = 0; hour < 12 * 24; hour++)
        {
            runner.Advance(60);
            if (runner.Campaign.PendingEvent is { } pending)
            {
                if (Shipped.Events[pending.DefinitionId].Trigger.Morning)
                {
                    Assert.NotNull(pending.Subject);
                    Assert.NotEqual(runner.Campaign.CaptainId, pending.Subject);
                    Assert.NotEqual(pending.Subject, pending.Other);
                    return;
                }

                runner.ResolveEvent(runner.OfferedChoices().First(c => c.Available).Choice.Id);
            }
        }

        Assert.Fail("No morning question in twelve days.");
    }

    [Fact]
    public void EveryMorningQuestionLeadsWithLeavingThingsAsTheyAre()
    {
        foreach (var question in Shipped.Events.Values.Where(e => e.Trigger.Morning))
        {
            var first = question.Choices[0];
            Assert.Equal("as_is", first.Id);
            Assert.Empty(first.Success.Effects);
            Assert.Null(first.Check);
        }
    }

    [Fact]
    public void MorningQuestionsDoNotChangeTheOtherEvents()
    {
        // The other events fire at the same hours whether or not the morning question is answered: it
        // is not rolled for, and it does not hold the others off.
        string Others(SimulationRunner runner) => string.Join(",",
            Play(runner, 15).Where(e => !Shipped.Events[e.Id].Trigger.Morning).Select(e => $"{e.Tick}:{e.Id}"));

        var plain = WithoutMorning();
        Assert.Equal(Others(TestDeckScenario.Create(plain, 7)), Others(TestDeckScenario.Create(Shipped, 7)));
    }

    [Fact]
    public void ScrubbingBelowCleansTheShip()
    {
        var runner = Setup();
        runner.Campaign.Life.Cleanliness = 50;
        Assert.True(runner.DeveloperRaiseEvent("event.morning_fair").Succeeded);
        runner.ResolveEvent("scrub");

        Assert.Equal(62, runner.Campaign.Life.Cleanliness, 3);
    }
}
