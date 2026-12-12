using System.Globalization;
using Expedition.Simulation.History;
using Expedition.Simulation.Voyage;

namespace Expedition.Simulation.World;

/// <summary>
/// What the port's preparation bought (docs/PREPARATION_PAYOFF.md): the hold is counted as she sails; ten
/// days out the stores are counted again and the good and the bad named (Gil's casks sweet, Hob's biscuit
/// gone to weevils); and the landing card says what La Bocana bought them: the water, the spares used at
/// sea, the tools and seed landed, and what was never bought. Kept in the chronicle, so no new save data.
/// </summary>
public sealed partial class SimulationRunner
{
    /// <summary>Days out of port when the stores are counted.</summary>
    public const int StoresReportDays = 10;

    // Spares for the ship at sea, and what is landed for the work, in the order they are told.
    private static readonly string[] Spares = ["item.oakum", "item.plank", "item.rope", "item.sailcloth"];
    private static readonly string[] Tools = ["item.axe", "item.saw", "item.adze", "item.auger", "item.spade", "item.mattock", "item.fishing_net", "item.cutlass"];
    private static readonly string[] Seeds = ["item.seed_wheat", "item.seed_chickpea", "item.seed_onion", "item.seed_cabbage"];

    private void RecordProvisioned()
    {
        var hold = Campaign.SharedStore.Quantities.Where(p => p.Value > 0).OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => $"{p.Key}={p.Value.ToString(CultureInfo.InvariantCulture)}");
        Campaign.Record(ChronicleEntryKind.Provisioned, [new(ChronicleParameters.Reason, string.Join(",", hold))]);
    }

    private ChronicleEntry? ProvisionedEntry => Campaign.Chronicle.Entries.LastOrDefault(e => e.Kind == ChronicleEntryKind.Provisioned);

    /// <summary>What she sailed from port with, item to count; null if she did not sail from port.</summary>
    public IReadOnlyDictionary<string, int>? SailedWith => ProvisionedEntry?.Get(ChronicleParameters.Reason) is { } hold
        ? hold.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('='))
            .Where(p => p.Length == 2 && int.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            .ToDictionary(p => p[0], p => int.Parse(p[1], CultureInfo.InvariantCulture), StringComparer.Ordinal)
        : null;

    // How many of something there are now: in the stores, and still aboard her when the camp is made.
    private int Holding(string item) => Campaign.SharedStore.Count(item) + (Campaign.Camp?.Afloat.GetValueOrDefault(item) ?? 0);

    // Who it made ill, and how much of it went over the side.
    private int SickenedBy(string item) => Campaign.Chronicle.Entries.Count(e => e.Kind == ChronicleEntryKind.SickenedByRation && e.Get(ChronicleParameters.To) == item);

    private int SpoiledOf(string item) => Campaign.Chronicle.Entries
        .Where(e => e.Kind == ChronicleEntryKind.StoresSpoiled && e.Get(ChronicleParameters.To) == item)
        .Sum(e => int.TryParse(e.Get(ChronicleParameters.Level), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0);

    // A lot from a named seller ("Gil's casks"), not the chandler's plain stores.
    private bool Named(string item) => !SourceOf(item).StartsWith("the ", StringComparison.Ordinal);

    /// <summary>Where a lot came from, as the crew would say it ("Gil's casks"), or its plain name ("the biscuit").</summary>
    public string SourceOf(string item)
    {
        var name = ItemName(item);
        var open = name.IndexOf('(');
        if (open > 0 && name.IndexOf(')', open) is var close and > 0)
        {
            var inside = name[(open + 1)..close].Split(',')[0].Trim();
            if (inside.Contains('\''))
            {
                return inside;
            }
        }

        var plain = (open > 0 ? name[..open] : name).Trim().ToLowerInvariant();
        return "the " + plain;
    }

    // One line on a store that eats or drinks: sound, turning, or making them ill.
    private string? KeepingLine(string item)
    {
        if (!Content.Items.TryGetValue(item, out var definition) || (definition.HungerRelief <= 0 && definition.ThirstRelief <= 0))
        {
            return null;
        }

        var source = SourceOf(item);
        var named = Named(item);
        var sick = SickenedBy(item);
        var lost = SpoiledOf(item);
        var water = definition.Category == "water";
        if (sick == 0 && lost == 0)
        {
            // Only a named lot (a seller's) is worth praising; the chandler's plain stores are expected to keep.
            // A bad lot is known for what it is before it does harm; a good one is praised.
            return !named ? null
                : definition.Sickens is not null ? Capitalise($"{source}: {(water ? "it smells of the river" : "some of it on the turn")}, though no one is ill of it yet.")
                : definition.SpoilsPerDay > 0.02 ? Capitalise($"{source}: holding, so far.")
                : Capitalise($"{source}: {(water ? "sweet still" : "keeping well")}.");
        }

        var parts = new List<string>();
        if (lost > 0)
        {
            parts.Add(definition.ThirstRelief > 0 && definition.HungerRelief <= 0
                ? (lost == 1 ? "a measure poured away" : $"{lost} measures poured away")
                : (lost == 1 ? "a ration over the side to weevils and rot" : $"{lost} rations over the side to weevils and rot"));
        }

        if (sick > 0)
        {
            parts.Add(sick == 1 ? "one down with the flux from it" : $"{sick} down with the flux from it");
        }

        return Capitalise($"{source}: {string.Join("; ", parts)}.");
    }

    /// <summary>The stores counted, ten days out: what is keeping, what is not. Null if there is nothing to say.</summary>
    public string StoresReport()
    {
        var lines = (SailedWith?.Keys ?? Campaign.SharedStore.Quantities.Keys).OrderBy(i => i, StringComparer.Ordinal)
            .Select(KeepingLine).OfType<string>().ToList();
        return lines.Count == 0
            ? $"{StoresReportDays} days out, and the stores are counted: the water sweet, the biscuit dry, nothing turned."
            : $"{StoresReportDays} days out, and the stores are counted. " + string.Join(" ", lines);
    }

    // Ten days out of port, once: the stores counted.
    private void StepStoresReport()
    {
        if (Campaign.Voyage is not { Outcome: VoyageOutcome.UnderWay } || ProvisionedEntry is not { } sailed
            || Campaign.Clock.Tick != sailed.Tick + StoresReportDays * SimulationClock.TicksPerDay)
        {
            return;
        }

        Campaign.Record(ChronicleEntryKind.StoresReported, [
            new(ChronicleParameters.Reason, StoresReport()),
            new(ChronicleParameters.Level, StoresReportDays.ToString(CultureInfo.InvariantCulture)),
        ]);
    }

    /// <summary>
    /// What La Bocana bought them, for the landing card: the water and food, the spares used at sea, the tools
    /// and seed landed, and what was never bought. Good is true when the line is to the preparation's credit.
    /// Empty if she did not sail from port.
    /// </summary>
    public IReadOnlyList<(string Topic, string Text, bool Good)> PreparationReport()
    {
        var lines = new List<(string, string, bool)>();
        if (SailedWith is not { } sailed)
        {
            return lines;
        }

        // The stores: each lot that turned or made them ill, and the named lots that held.
        var stores = sailed.Keys.OrderBy(i => i, StringComparer.Ordinal).ToList();
        var bad = stores.Where(i => SickenedBy(i) > 0 || SpoiledOf(i) > 0).ToList();
        foreach (var item in stores.Where(i => KeepingLine(i) is not null))
        {
            var good = !bad.Contains(item) && Content.Items[item].Sickens is null && Content.Items[item].SpoilsPerDay <= 0.02;
            var text = KeepingLine(item)!;
            lines.Add(("Stores", good ? text.Replace("sweet still", "sweet the whole passage", StringComparison.Ordinal).Replace("keeping well", "kept the whole passage", StringComparison.Ordinal) : text, good));
        }

        if (!lines.Any() )
        {
            lines.Add(("Stores", "Nothing turned and no one was made ill by what they ate or drank.", true));
        }

        // Spares: what was used at sea, or that none was carried.
        var used = Spares.Where(i => sailed.GetValueOrDefault(i) > Holding(i))
            .Select(i => $"{sailed[i] - Holding(i)} of {sailed[i]} {ItemWord(i, sailed[i])}").ToList();
        if (used.Count > 0)
        {
            lines.Add(("Spares", $"Used at sea: {string.Join(", ", used)}.", true));
        }
        else if (Spares.All(i => sailed.GetValueOrDefault(i) == 0))
        {
            lines.Add(("Spares", "No spare oakum, plank or rope was bought: a leak or a parted line would have been mended with whatever came to hand.", false));
        }

        // Tools beyond the ship's own chest, and seed.
        var bought = Tools.Where(i => sailed.GetValueOrDefault(i) > 0).Select(i => Counted(sailed[i], ItemWord(i, sailed[i]))).ToList();
        lines.Add(("Tools", bought.Count > 0
            ? $"Besides the ship's chest, bought at La Bocana: {string.Join(", ", bought)}. More hands at work at once, and spares when one breaks."
            : "Only the ship's own chest: three axes, one saw. When a tool breaks there is no other.", bought.Count > 0));
        var seed = Seeds.Where(i => sailed.GetValueOrDefault(i) > 0).Select(i => ItemWord(i, 2)).ToList();
        lines.Add(("Seed", seed.Count > 0
            ? $"More seed than the ship's chest holds: {string.Join(", ", seed)}. More beds in the garden."
            : "Only the ship's seed chest: the garden will be small.", seed.Count > 0));
        return lines;
    }

    private static string Counted(int n, string word) =>
        n != 1 ? $"{n.ToString(CultureInfo.InvariantCulture)} {word}" : ("aeiou".Contains(word[0]) ? "an " : "a ") + word;

    // An item, plainly ("bundles of oakum", "an axe"), in the plural unless there is one.
    private string ItemWord(string item, int count) => count == 1 ? item switch
    {
        "item.oakum" => "bundle of oakum",
        "item.plank" => "plank",
        "item.rope" => "coil of rope",
        "item.sailcloth" => "bolt of sailcloth",
        "item.axe" => "axe",
        "item.saw" => "saw",
        "item.adze" => "adze",
        "item.auger" => "auger",
        "item.spade" => "spade",
        "item.mattock" => "mattock",
        "item.fishing_net" => "net",
        "item.cutlass" => "cutlass",
        _ => ItemWord(item, 2),
    } : item switch
    {
        "item.oakum" => "bundles of oakum",
        "item.plank" => "planks",
        "item.rope" => "coils of rope",
        "item.sailcloth" => "bolts of sailcloth",
        "item.axe" => "axes",
        "item.saw" => "saws",
        "item.adze" => "adzes",
        "item.auger" => "augers",
        "item.spade" => "spades",
        "item.mattock" => "mattocks",
        "item.fishing_net" => "nets",
        "item.cutlass" => "cutlasses",
        "item.seed_wheat" => "wheat",
        "item.seed_chickpea" => "chickpeas",
        "item.seed_onion" => "onions",
        "item.seed_cabbage" => "cabbage",
        _ => ItemName(item).ToLowerInvariant(),
    };
}
