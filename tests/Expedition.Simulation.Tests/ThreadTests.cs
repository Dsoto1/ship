using Expedition.Simulation.Campaign;
using Expedition.Simulation.Content;
using Expedition.Simulation.Core;
using Expedition.Simulation.History;
using Expedition.Simulation.Scenarios;
using Expedition.Simulation.World;

namespace Expedition.Simulation.Tests;

/// <summary>The hands' threads: who they were in port comes back at sea, ashore and at the relief ship.</summary>
public class ThreadTests
{
    private static readonly GameContent Shipped = ContentLoader.LoadFromDirectory(Path.Combine(AppContext.BaseDirectory, "data"));

    private static SimulationRunner Port() => ExpeditionScenario.Create(Shipped, CampaignState.DefaultSeed);

    private static CharacterId Id(SimulationRunner runner, string person) => runner.CharacterFor(person)!.Id;

    private static SimulationRunner Sailed(params (string Person, int Advance)[] hires)
    {
        var runner = Port();
        foreach (var (person, advance) in hires)
        {
            PortTests.HearTerms(runner, person);
            Assert.True(runner.Offer(Id(runner, person), advance).Succeeded, person);
        }

        Assert.True(ExpeditionScenario.SetSail(runner).Succeeded);
        return runner;
    }

    private static readonly (string, int)[] FourHands = [("person.tome", 150), ("person.gil", 900), ("person.pascual", 500), ("person.wat", 700)];

    private static List<ChronicleEntry> Told(SimulationRunner runner, string stage) =>
        runner.Campaign.Chronicle.Entries.Where(e => e.Kind == ChronicleEntryKind.Confided && e.Get(ChronicleParameters.To) == stage).ToList();

    [Fact]
    public void EveryoneWhoCanSignOnHasAThread()
    {
        foreach (var person in Shipped.Port!.People.Where(p => p.Seeking is not null))
        {
            Assert.NotNull(person.Thread?.Sea);
            Assert.NotNull(person.Thread?.Landfall);
            Assert.NotNull(person.Thread?.Relief);
        }
    }

    [Fact]
    public void OnEveningsAtSeaEachHandsLineComesUpOnceAndOneAnEvening()
    {
        var runner = Sailed(FourHands);
        runner.Advance(8 * 24 * 60);

        var told = Told(runner, SimulationRunner.ThreadSea);
        Assert.Equal(4, told.Count);
        Assert.Equal(4, told.Select(e => e.Characters[0]).Distinct().Count());
        Assert.All(told, e => Assert.Equal(SimulationRunner.ThreadHour * SimulationClock.TicksPerHour, e.Tick % SimulationClock.TicksPerDay));
        Assert.Equal(4, told.Select(e => e.Tick / SimulationClock.TicksPerDay).Distinct().Count());
        Assert.All(told, e => Assert.Equal(runner.ThreadLine(e.Characters[0], SimulationRunner.ThreadSea), e.Get(ChronicleParameters.Reason)));
    }

    [Fact]
    public void WhatTheCaptainLearnedInPortDeepensTheLine()
    {
        var runner = Port();
        var gil = Id(runner, "person.gil");
        var person = Shipped.Port!.People.Single(p => p.Id == "person.gil");
        Assert.Equal(person.Thread!.Sea!.Text, runner.ThreadLine(gil, SimulationRunner.ThreadSea));

        PortTests.HearTerms(runner, "person.gil");
        Assert.True(runner.Discuss(gil, "topic.gil.family").Result.Succeeded);

        Assert.Equal(person.Thread.Sea.Deeper, runner.ThreadLine(gil, SimulationRunner.ThreadSea));
        Assert.Equal(person.Thread.Landfall!.Text, runner.ThreadLine(gil, SimulationRunner.ThreadLandfall));
    }

    [Fact]
    public void TwoOfThemRememberTheLanding()
    {
        var runner = Sailed(FourHands);
        Assert.True(runner.DeveloperLand().Succeeded);

        var told = Told(runner, SimulationRunner.ThreadLandfall);
        Assert.Equal(SimulationRunner.LandfallLines, told.Count);
        Assert.Equal(runner.WithThread(SimulationRunner.ThreadLandfall).Take(SimulationRunner.LandfallLines), told.Select(e => e.Characters[0]));
    }

    [Fact]
    public void TheDeadSayNothing()
    {
        var runner = Sailed(FourHands);
        var gil = Id(runner, "person.gil");
        runner.Campaign.ChangeSurvivalState(gil, Characters.SurvivalState.Dead, "fell from the yard");

        Assert.DoesNotContain(gil, runner.WithThread(SimulationRunner.ThreadSea));
        runner.Advance(8 * 24 * 60);
        Assert.DoesNotContain(Told(runner, SimulationRunner.ThreadSea), e => e.Characters.Contains(gil));
    }
}
