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

    // Sails with four hands and Marta, her own food gone; runs the days, answering anything else with its first
    // choice, until the officer asks about the passengers' stores.
    private static (SimulationRunner Runner, CharacterId Marta) OutOfHerOwn()
    {
        var runner = Port();
        Hire(runner, Hands);
        Hire(runner, "person.marta");
        var marta = runner.Campaign.Characters[Id(runner, "person.marta")];
        Assert.True(ExpeditionScenario.SetSail(runner).Succeeded);
        var chest = runner.Campaign.Inventories[marta.InventoryId];
        chest.TryRemove(SimulationRunner.PassengerFood, chest.Count(SimulationRunner.PassengerFood));
        for (var hour = 0; hour < 5 * 24; hour++)
        {
            runner.Advance(60);
            if (runner.Campaign.PendingEvent is { } pending)
            {
                if (pending.DefinitionId == "event.morning_passenger_stores")
                {
                    Assert.Equal(marta.Id, pending.Other);
                    return (runner, marta.Id);
                }

                Assert.True(runner.ResolveEvent(runner.OfferedChoices().First(o => o.Available).Choice.Id).Result.Succeeded);
            }
        }

        Assert.Fail("The officer never asked about the passengers' stores.");
        return default;
    }

    [Fact]
    public void WhenAPassengersOwnFoodIsGoneTheOfficerAsks()
    {
        var (runner, _) = OutOfHerOwn();

        Assert.Equal(["as_is", "short", "pay"], runner.OfferedChoices().Select(o => o.Choice.Id));
        Assert.True(runner.ResolveEvent("as_is").Result.Succeeded);
        Assert.Null(runner.Campaign.PassengerShare);
    }

    [Fact]
    public void OnHalfRationsAPassengerDrawsOnceADay()
    {
        var (runner, marta) = OutOfHerOwn();
        Assert.True(runner.ResolveEvent("short").Result.Succeeded);
        var hands = runner.Campaign.Characters[Id(runner, "person.tome")];

        runner.Advance((int)(3 * SimulationClock.TicksPerDay));

        var meals = runner.Campaign.Characters[marta];
        Assert.Equal("short", runner.Campaign.PassengerShare);
        // Fed once a day, she is hungrier than a hand fed whenever hungry.
        Assert.True(meals.Needs.Hunger > hands.Needs.Hunger, $"{meals.Needs.Hunger} vs {hands.Needs.Hunger}");
    }

    [Fact]
    public void APassengerWhoPaysPutsCoinInThePurse()
    {
        var (runner, _) = OutOfHerOwn();
        Assert.True(runner.ResolveEvent("pay").Result.Succeeded);
        var purse = runner.Campaign.Voyage!.Funds;

        runner.Advance((int)(2 * SimulationClock.TicksPerDay));

        Assert.True(runner.Campaign.Voyage!.Funds >= purse + SimulationRunner.PassengerFoodPrice);
    }

    [Fact]
    public void ThePassengersShareIsKeptInTheSave()
    {
        var (runner, _) = OutOfHerOwn();
        Assert.True(runner.ResolveEvent("short").Result.Succeeded);

        var loaded = SaveSerializer.Deserialize(SaveSerializer.Serialize(runner.Campaign), Shipped);

        Assert.Equal("short", loaded.PassengerShare);
    }

    [Theory]
    [InlineData("event.varzi_ledger", "person.varzi")]
    [InlineData("event.anselmo_sunday", "person.anselmo")]
    [InlineData("event.anselmo_rebuke", "person.anselmo")]
    [InlineData("event.ulloa_orders", "person.ulloa")]
    [InlineData("event.catalina_water", "person.paco")]
    [InlineData("event.marta_splice", "person.marta")]
    public void EachPassengersTroubleIsAboutThemAndEveryChoiceWorks(string eventId, string passenger)
    {
        foreach (var choice in Shipped.Events[eventId].Choices)
        {
            var runner = Port();
            Hire(runner, Hands);
            Hire(runner, passenger);
            runner.Campaign.Port!.Funds = 100_000;
            for (var i = 0; i < 4; i++)
            {
                Assert.True(runner.Buy(0).Succeeded);
            }

            Assert.True(ExpeditionScenario.SetSail(runner).Succeeded);
            Assert.True(runner.DeveloperRaiseEvent(eventId).Succeeded, eventId);
            var subject = runner.Campaign.Characters[runner.Campaign.PendingEvent!.Subject!.Value];
            Assert.True(runner.IsPassenger(subject.Id));
            Assert.Equal(Shipped.Events[eventId].Trigger.Subject!.Person, subject.PersonId);

            Assert.True(runner.ResolveEvent(choice.Id).Result.Succeeded, choice.Id);
        }
    }

    [Fact]
    public void ThePassengersTroublesHaveDiceOfTheirOwn() =>
        Assert.All(Shipped.Events.Values.Where(e => e.Trigger.Subject?.Person is { } person
                && Shipped.Port!.People.Any(p => (p.Id == person && p.Seeking?.Passenger == true) || p.Seeking?.Together == person)),
            e => Assert.True(e.Trigger.OwnDice, e.Id));
}
