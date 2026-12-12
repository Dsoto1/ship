using Expedition.Simulation.Campaign;
using Expedition.Simulation.Content;
using Expedition.Simulation.Core;
using Expedition.Simulation.History;
using Expedition.Simulation.Persistence;
using Expedition.Simulation.Scenarios;
using Expedition.Simulation.Voyage;
using Expedition.Simulation.World;

namespace Expedition.Simulation.Tests;

/// <summary>Passengers who bring their own (CREW_PROPOSAL §3): apart from the berths, fed from their own chests.</summary>
public sealed class PassengerTests
{
    private static readonly GameContent Shipped = ContentLoader.LoadFromDirectory(Path.Combine(AppContext.BaseDirectory, "data"));

    private static readonly string[] Hands = ["person.tome", "person.rodrigo", "person.gil", "person.wat"];

    private static SimulationRunner Port() => ExpeditionScenario.Create(Shipped, CampaignState.DefaultSeed);

    private static CharacterId Id(SimulationRunner runner, string person) => runner.CharacterFor(person)!.Id;

    private static void Hire(SimulationRunner runner, params string[] people)
    {
        foreach (var person in people)
        {
            Assert.True(runner.DeveloperHire(Id(runner, person)).Succeeded, person);
        }
    }

    [Fact]
    public void APassengerTakesAPlaceInTheHoldNotABerth()
    {
        var runner = Port();
        var hold = runner.HoldRoom()!.Value.Total;
        Hire(runner, "person.ulloa");

        var ulloa = Id(runner, "person.ulloa");
        Assert.True(runner.IsPassenger(ulloa));
        Assert.Equal(0, runner.HandsSignedOn);
        Assert.Empty(runner.Campaign.DutiesOf(ulloa));
        Assert.Equal(hold - Shipped.Port!.BerthLitres, runner.HoldRoom()!.Value.Total);
        var (food, water) = runner.OwnStores(ulloa);
        Assert.InRange(food, Shipped.Port.PassengerDays, Shipped.Port.PassengerDays + 1);
        Assert.InRange(water, Shipped.Port.PassengerDays, Shipped.Port.PassengerDays + 1);
    }

    [Fact]
    public void ACoupleComesTogetherForOneFare()
    {
        var runner = Port();
        var funds = runner.Campaign.Port!.Funds;
        PortTests.HearTerms(runner, "person.paco");

        var paco = Id(runner, "person.paco");
        Assert.Equal(Id(runner, "person.catalina"), runner.CompanionOf(paco)!.Id);
        Assert.True(runner.Offer(paco, -200).Succeeded);

        Assert.True(runner.IsPassenger(Id(runner, "person.catalina")));
        Assert.Equal(2, runner.Campaign.Passengers.Count);
        Assert.Equal(funds + 200, runner.Campaign.Port!.Funds);
    }

    [Fact]
    public void ThePassengersPlacesAreFew()
    {
        var runner = Port();
        Hire(runner, "person.ulloa", "person.marta", "person.varzi");

        // One place left, and Paco would bring Catalina.
        Assert.Contains("Catalina", runner.WhyNoPassage(Id(runner, "person.paco")));
        Hire(runner, "person.anselmo");
        Assert.Contains("taken", runner.WhyNoPassage(Id(runner, "person.paco")));
    }

    [Fact]
    public void PassengersStandNoWatchAndEatTheirOwnFirst()
    {
        var runner = Port();
        Hire(runner, Hands);
        Hire(runner, "person.marta");
        var marta = Id(runner, "person.marta");
        var biscuit = runner.Campaign.SharedStore.Count(SimulationRunner.PassengerFood);
        Assert.True(ExpeditionScenario.SetSail(runner).Succeeded);

        Assert.Equal(Watch.None, runner.Campaign.Voyage!.WatchOf(marta));
        Assert.All(Hands, h => Assert.NotEqual(Watch.None, runner.Campaign.Voyage!.WatchOf(Id(runner, h))));
        var before = runner.OwnStores(marta);
        runner.Advance((int)(3 * SimulationClock.TicksPerDay));

        var after = runner.OwnStores(marta);
        Assert.True(after.Food < before.Food && after.Water < before.Water);
        // The hands eat what the ship has; Marta eats nothing of it while her own lasts.
        Assert.True(runner.Campaign.SharedStore.Count(SimulationRunner.PassengerFood) <= biscuit);
        Assert.DoesNotContain(runner.Campaign.Chronicle.Entries, e => e.Kind == ChronicleEntryKind.OwnStoresEaten);
    }

    [Fact]
    public void WhenTheirOwnIsGoneTheyEatTheShips()
    {
        var runner = Port();
        Hire(runner, Hands);
        Hire(runner, "person.marta");
        var marta = runner.Campaign.Characters[Id(runner, "person.marta")];
        Assert.True(ExpeditionScenario.SetSail(runner).Succeeded);
        var chest = runner.Campaign.Inventories[marta.InventoryId];
        chest.TryRemove(SimulationRunner.PassengerFood, chest.Count(SimulationRunner.PassengerFood) - 1);

        runner.Advance((int)(5 * SimulationClock.TicksPerDay));

        var eaten = Assert.Single(runner.Campaign.Chronicle.Entries, e => e.Kind == ChronicleEntryKind.OwnStoresEaten);
        Assert.Equal(marta.Id, Assert.Single(eaten.Characters));
        Assert.Contains("eat from the ship's", new ChronicleFormatter(runner.Campaign, Shipped).Format(eaten));
    }

    [Fact]
    public void PuttingAPassengerAshoreGivesBackTheFareAndTheRoom()
    {
        var runner = Port();
        var hold = runner.HoldRoom()!.Value.Total;
        PortTests.HearTerms(runner, "person.paco");
        var funds = runner.Campaign.Port!.Funds;
        Assert.True(runner.Offer(Id(runner, "person.paco"), -200).Succeeded);

        Assert.True(runner.PayOff(Id(runner, "person.paco")).Succeeded);

        Assert.Empty(runner.Campaign.Passengers);
        Assert.Equal(funds, runner.Campaign.Port!.Funds);
        Assert.Equal(hold, runner.HoldRoom()!.Value.Total, 6);
        Assert.False(runner.TalkedOfForPayingOff);
    }

    [Fact]
    public void PassengersAreKeptInTheSave()
    {
        var runner = Port();
        Hire(runner, "person.ulloa");

        var loaded = SaveSerializer.Deserialize(SaveSerializer.Serialize(runner.Campaign), Shipped);

        Assert.Contains(Id(runner, "person.ulloa"), loaded.Passengers);
    }
}
