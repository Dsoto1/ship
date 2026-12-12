using Expedition.Simulation.Campaign;
using Expedition.Simulation.Content;
using Expedition.Simulation.Core;
using Expedition.Simulation.History;
using Expedition.Simulation.Scenarios;
using Expedition.Simulation.World;

namespace Expedition.Simulation.Tests;

/// <summary>What the port's preparation bought: the hold as she sailed, the stores ten days out, the landing's tally.</summary>
public class ProvisionsTests
{
    private static readonly GameContent Shipped = ContentLoader.LoadFromDirectory(Path.Combine(AppContext.BaseDirectory, "data"));

    private static int Lot(string item) => Shipped.Port!.Goods.Select((g, i) => (g, i)).First(p => p.g.Item == item).i;

    private static SimulationRunner Sailed(params string[] buy)
    {
        var runner = ExpeditionScenario.Create(Shipped, CampaignState.DefaultSeed);
        foreach (var item in buy)
        {
            Assert.True(runner.Buy(Lot(item)).Succeeded, item);
        }

        foreach (var (person, advance) in new[] { ("person.tome", 150), ("person.gil", 900), ("person.pascual", 500), ("person.wat", 700) })
        {
            PortTests.HearTerms(runner, person);
            Assert.True(runner.Offer(runner.CharacterFor(person)!.Id, advance).Succeeded, person);
        }

        Assert.True(ExpeditionScenario.SetSail(runner).Succeeded);
        return runner;
    }

    [Fact]
    public void TheHoldIsCountedAsSheSails()
    {
        var runner = Sailed("item.water_gil", "item.axe");
        Assert.Equal(runner.Campaign.SharedStore.Quantities.Where(p => p.Value > 0).ToDictionary(p => p.Key, p => p.Value), runner.SailedWith);
        Assert.Equal(20, runner.SailedWith!["item.water_gil"]);
    }

    [Fact]
    public void TenDaysOutTheStoresAreCountedOnce()
    {
        var runner = Sailed("item.water_gil");
        var sailed = runner.Campaign.Chronicle.Entries.Last(e => e.Kind == ChronicleEntryKind.Provisioned).Tick;
        runner.Advance(12 * 24 * 60);

        var reports = runner.Campaign.Chronicle.Entries.Where(e => e.Kind == ChronicleEntryKind.StoresReported).ToList();
        Assert.Single(reports);
        Assert.Equal(sailed + SimulationRunner.StoresReportDays * SimulationClock.TicksPerDay, reports[0].Tick);
        Assert.Contains("Gil's casks", reports[0].Get(ChronicleParameters.Reason));
    }

    [Fact]
    public void TheReportNamesWhatMadeThemIll()
    {
        var runner = Sailed("item.water_hob");
        var tome = runner.CharacterFor("person.tome")!.Id;
        Assert.Contains("Hob's casks: it smells of the river, though no one is ill of it yet.", runner.StoresReport());
        runner.Campaign.Record(ChronicleEntryKind.SickenedByRation, [new(ChronicleParameters.Condition, "condition.flux"), new(ChronicleParameters.To, "item.water_hob")], tome);

        Assert.Contains("Hob's casks: one down with the flux from it.", runner.StoresReport());
        Assert.Contains(runner.PreparationReport(), l => l.Topic == "Stores" && !l.Good && l.Text.Contains("Hob's casks"));
    }

    [Fact]
    public void TheLandingSaysWhatWasBoughtAndWhatWasNot()
    {
        var skimped = Sailed();
        Assert.True(skimped.DeveloperLand().Succeeded);
        var bare = skimped.PreparationReport();
        Assert.Contains(bare, l => l.Topic == "Tools" && !l.Good);
        Assert.Contains(bare, l => l.Topic == "Seed" && !l.Good);
        Assert.DoesNotContain(bare, l => l.Topic == "Stores" && l.Text.Contains("biscuit"));

        var fitted = Sailed("item.axe", "item.saw", "item.seed_wheat", "item.oakum", "item.water_gil");
        Assert.True(fitted.DeveloperLand().Succeeded);
        var report = fitted.PreparationReport();
        Assert.Contains(report, l => l.Topic == "Tools" && l.Good && l.Text.Contains("an axe") && l.Text.Contains("a saw"));
        Assert.Contains(report, l => l.Topic == "Seed" && l.Good && l.Text.Contains("wheat"));
        Assert.Contains(report, l => l.Topic == "Stores" && l.Good && l.Text == "Gil's casks: sweet the whole passage.");
        Assert.DoesNotContain(report, l => l.Topic == "Spares" && !l.Good);
    }

    [Fact]
    public void WithoutAPortThereIsNoTally()
    {
        var runner = TestDeckScenario.Create(Shipped, CampaignState.DefaultSeed);
        Assert.Null(runner.SailedWith);
        Assert.Empty(runner.PreparationReport());
    }
}
