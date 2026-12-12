using System.Globalization;
using Expedition.Simulation.Characters;
using Expedition.Simulation.Core;
using Expedition.Simulation.History;
using Expedition.Simulation.Items;
using Expedition.Simulation.Port;

namespace Expedition.Simulation.World;

/// <summary>
/// Passengers who bring their own (CREW_PROPOSAL §3): settlers for the colony, signed on apart from the crew's
/// berths. They pay for the passage, take a place in the hold (room the stores would have had), and bring their
/// own food and water in their own chests, which they eat before the ship's. They stand no watch and work no
/// ship. Ashore they are settlers like anyone, and what is left of their stores goes into the camp's.
/// </summary>
public sealed partial class SimulationRunner
{
    /// <summary>What a passenger brings to eat, and to drink.</summary>
    public const string PassengerFood = "item.biscuit", PassengerWater = "item.water";

    /// <summary>Hands signed on in port, passengers left out: what the berths and the minimum crew count.</summary>
    public int HandsSignedOn => Campaign.Port is { } port ? port.Hired.Count(id => !Campaign.Passengers.Contains(id)) : 0;

    /// <summary>Whether someone is aboard as a passenger.</summary>
    public bool IsPassenger(CharacterId id) => Campaign.Passengers.Contains(id);

    /// <summary>Who comes with a passenger, on the same terms, if they are still in port; or null.</summary>
    public Character? CompanionOf(CharacterId id) =>
        PersonOf(id)?.Seeking?.Together is { } together && CharacterFor(together) is { } other && Campaign.Port is { } port
            && !port.Hired.Contains(other.Id) && !port.Gone.Contains(other.Id) && other.SurvivalState == SurvivalState.Alive
            ? other
            : null;

    /// <summary>Why someone cannot take passage now (the places taken, or no room in the hold), or null.</summary>
    public string? WhyNoPassage(CharacterId id)
    {
        if (Content.Port is not { } rules)
        {
            return "Only in port.";
        }

        var party = CompanionOf(id) is null ? 1 : 2;
        if (Campaign.Passengers.Count + party > rules.MostPassengers)
        {
            return Campaign.Passengers.Count >= rules.MostPassengers
                ? $"The passengers' places are taken: the Garza carries {rules.MostPassengers}."
                : $"There is a place for one more passenger, and {Campaign.Characters[id].Name} would bring {CompanionOf(id)!.Name}.";
        }

        if (HoldRoom() is { } room && room.Total - room.Used < party * rules.BerthLitres - 1e-9)
        {
            return $"No room in the hold for {(party == 1 ? "a passenger's place" : "two passengers' places")}: it is {room.Used / room.Total:P0} full. Stow less first.";
        }

        return null;
    }

    /// <summary>Days of their own food and of their own water a passenger has left.</summary>
    public (double Food, double Water) OwnStores(CharacterId id)
    {
        if (!Campaign.Inventories.TryGetValue(InventoryId.ForCharacter(id), out var chest))
        {
            return (0, 0);
        }

        return (Content.Foods.Sum(f => DaysOf(f.Id, chest.Count(f.Id), 1)), Content.Drinks.Sum(d => DaysOf(d.Id, chest.Count(d.Id), 1)));
    }

    // Signs a passenger on, and whoever comes with them: a place in the hold each, their own stores in their chest.
    private void Embark(PortState port, PortRules rules, CharacterId id, int fare)
    {
        var companion = CompanionOf(id);
        Board(port, rules, id, fare);
        if (companion is not null)
        {
            Board(port, rules, companion.Id, 0);
        }
    }

    private void Board(PortState port, PortRules rules, CharacterId id, int fare)
    {
        var character = Campaign.Characters[id];
        port.MarkHired(id);
        Campaign.AddPassenger(id);
        character.Membership = Membership.Crew;
        Campaign.AbandonTask(id);
        Campaign.SetDuties(id, []);
        var deck = Location(rules.ShipLocation);
        SetCell(id, deck.Id, FreeCell(deck));

        var hold = Campaign.SharedStore;
        if (hold.Capacity.MaxVolumeLitres is { } total)
        {
            // Their place and their chest take room from the stores'.
            hold.Capacity = hold.Capacity with { MaxVolumeLitres = total - rules.BerthLitres };
        }

        // Their own stores, in their own chest: enough for the passage, if it is not a long one.
        var chest = Campaign.Inventories[character.InventoryId];
        chest.Capacity = InventoryCapacity.Unlimited;
        foreach (var item in new[] { PassengerFood, PassengerWater })
        {
            if (Content.Items.ContainsKey(item))
            {
                chest.TryAdd(item, (int)Math.Ceiling(rules.PassengerDays / DaysOf(item, 1, 1)), Content.Items);
            }
        }

        Campaign.Record(ChronicleEntryKind.CrewHired, [new(ChronicleParameters.Level, fare.ToString(CultureInfo.InvariantCulture))], id);
    }

    // Puts a passenger (and whoever came with them) ashore again in port: the fare given back, their place in the hold
    // freed, their chest taken off.
    private int Disembark(PortState port, PortRules rules, CharacterId id)
    {
        var fare = Campaign.Chronicle.Entries.LastOrDefault(e => e.Kind == ChronicleEntryKind.CrewHired && e.Characters.Contains(id))
            ?.Get(ChronicleParameters.Level) is { } paid && int.TryParse(paid, CultureInfo.InvariantCulture, out var level) ? Math.Max(0, -level) : 0;
        Campaign.RemovePassenger(id);
        var hold = Campaign.SharedStore;
        if (hold.Capacity.MaxVolumeLitres is { } total)
        {
            hold.Capacity = hold.Capacity with { MaxVolumeLitres = total + rules.BerthLitres };
        }

        var chest = Campaign.Inventories[InventoryId.ForCharacter(id)];
        foreach (var item in new[] { PassengerFood, PassengerWater })
        {
            chest.TryRemove(item, chest.Count(item));
        }

        chest.Capacity = Content.Rules.PersonalCarryCapacity;
        // They take back what they paid, if the purse still has it.
        var back = Math.Min(fare, port.Funds);
        port.Funds -= back;
        return back;
    }

    /// <summary>What a passenger pays into the purse for a ration of the ship's food, or of its water, when they pay.</summary>
    public const int PassengerFoodPrice = 3, PassengerWaterPrice = 1;

    // A passenger at sea with none of their own left of these (food or drink): they draw on the ship's.
    private bool OnShipsStores(Character character, IReadOnlyList<ItemDefinition> kinds) =>
        Campaign.Passengers.Contains(character.Id) && Campaign.Camp is null
        && !kinds.Any(k => Campaign.Inventories[character.InventoryId].Count(k.Id) > 0);

    // A passenger fed from the ship's pays for it, if that was the captain's order.
    private void ChargePassenger(int price)
    {
        if (Campaign.PassengerShare == "pay" && Campaign.Voyage is { } voyage)
        {
            voyage.Funds += price;
        }
    }

    /// <summary>Developer tool for screenshots and testing: empties every passenger's own food. Never called by the game itself.</summary>
    public void DeveloperEmptyOwnStores()
    {
        foreach (var id in Campaign.Passengers)
        {
            var chest = Campaign.Inventories[InventoryId.ForCharacter(id)];
            foreach (var food in Content.Foods)
            {
                chest.TryRemove(food.Id, chest.Count(food.Id));
            }
        }
    }

    // Once a passenger's own food is gone, they eat the ship's: noted once.
    private void NoteOwnStores(Character character)
    {
        if (!Campaign.Passengers.Contains(character.Id) || Campaign.Camp is not null
            || Content.Foods.Any(f => Campaign.Inventories[character.InventoryId].Count(f.Id) > 0)
            || Campaign.Chronicle.Entries.Any(e => e.Kind == ChronicleEntryKind.OwnStoresEaten && e.Characters.Contains(character.Id)))
        {
            return;
        }

        Campaign.Record(ChronicleEntryKind.OwnStoresEaten, [], character.Id);
    }

    // Ashore, what is left in the passengers' chests goes into the camp's stores.
    private void LandPassengersStores()
    {
        foreach (var id in Campaign.Passengers.Order())
        {
            if (!Campaign.Inventories.TryGetValue(InventoryId.ForCharacter(id), out var chest))
            {
                continue;
            }

            foreach (var item in Content.Foods.Concat(Content.Drinks).Select(i => i.Id).Distinct())
            {
                var count = chest.Count(item);
                if (count > 0 && chest.TryRemove(item, count))
                {
                    Campaign.SharedStore.TryAdd(item, count, Content.Items);
                }
            }

            chest.Capacity = Content.Rules.PersonalCarryCapacity;
        }
    }
}
