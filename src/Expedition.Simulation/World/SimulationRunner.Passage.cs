using System.Globalization;
using Expedition.Simulation.Characters;
using Expedition.Simulation.Core;
using Expedition.Simulation.History;
using Expedition.Simulation.Voyage;

namespace Expedition.Simulation.World;

/// <summary>
/// A passage with a shape (docs/VOYAGE_PROPOSAL.md §4): three acts, each opened by a beat in the chronicle.
/// I, clearing the land: the headland astern the first evening, the convoy parting company. II, the middle
/// passage: an island called at, or passed and talked over at supper. III, the coast: weed, birds, the
/// colour of the water, the smell of the land, each noticed by a hand at the rail. Nothing is saved: each beat
/// is told once, and the chronicle is what remembers it.
/// </summary>
public sealed partial class SimulationRunner
{
    /// <summary>The beats of the passage, in order, with the act each opens (0 if none) and when it comes.</summary>
    public static class PassageBeats
    {
        /// <summary>The first evening: the port's headland drops astern. Opens act I.</summary>
        public const string Headland = "headland";

        /// <summary>The third morning: the convoy parts company (or, sailing after it, she is alone). Opens act II.</summary>
        public const string Alone = "alone";

        /// <summary>At supper after an island was passed without calling: the crew talk of it.</summary>
        public const string PassedIsland = "passed";

        /// <summary>The coast's signs, nearest last: the first of them opens act III.</summary>
        public static readonly IReadOnlyList<(string Key, double LeaguesBelow)> Signs =
            [("weed", 70), ("birds", 45), ("water", 25), ("smell", 14)];
    }

    private const int HeadlandHour = 19;
    private const int AloneHour = 10;
    private const int SupperHour = 19;

    // Leagues within which an island passed is near enough to be talked of.
    private const double IslandTalkLeagues = 90;

    /// <summary>The passage's beats told so far, by key (with the island for a passed one: "passed:island.x").</summary>
    public IReadOnlySet<string> PassageBeatsTold => Campaign.Chronicle.Entries
        .Where(e => e.Kind == ChronicleEntryKind.PassageBeat).Select(e => e.Get(ChronicleParameters.Reason) ?? "").ToHashSet(StringComparer.Ordinal);

    // On the hour at sea.
    private void StepPassage()
    {
        if (Campaign.Clock.Tick % SimulationClock.TicksPerHour != 0
            || Campaign.Voyage is not { Outcome: VoyageOutcome.UnderWay } ship || Content.Voyage is null)
        {
            return;
        }

        var told = PassageBeatsTold;
        var hour = Campaign.Clock.Tick % SimulationClock.TicksPerDay / SimulationClock.TicksPerHour;
        var days = (Campaign.Clock.Tick - SailedTick()) / (double)SimulationClock.TicksPerDay;
        if (!told.Contains(PassageBeats.Headland) && hour == HeadlandHour && days < 1.5 && Content.Port is not null)
        {
            TellBeat(PassageBeats.Headland, 1, Watcher());
            return;
        }

        if (!told.Contains(PassageBeats.Alone) && hour == AloneHour && days >= 1.5 && days < 4)
        {
            TellBeat(PassageBeats.Alone, 2, null, SailedWithConvoy ? "convoy" : "after");
            return;
        }

        foreach (var (key, below) in PassageBeats.Signs)
        {
            if (!told.Contains(key) && ship.LeaguesRemaining < below && (key == "smell" ? hour <= 4 : hour is >= 7 and <= 18))
            {
                var first = !PassageBeats.Signs.Any(s => told.Contains(s.Key));
                TellBeat(key, first ? 3 : 0, Watcher());
                return;
            }
        }

        if (hour == SupperHour && ship.Navigation is { Call: null } navigation)
        {
            foreach (var island in Islands.Where(i => !i.Reported && !told.Contains($"{PassageBeats.PassedIsland}:{i.Id}")))
            {
                var at = new ChartPoint(island.X, island.Y);
                var called = Campaign.Chronicle.Entries.Any(e => e.Kind == ChronicleEntryKind.MakingForIsland && e.Get(ChronicleParameters.To) == island.Id);
                if (!called && navigation.True.DistanceTo(at) < IslandTalkLeagues
                    && navigation.True.DistanceTo(navigation.Destination) < at.DistanceTo(navigation.Destination) - 5)
                {
                    TellBeat($"{PassageBeats.PassedIsland}:{island.Id}", 0, Watcher(), island.Name);
                    return;
                }
            }
        }
    }

    private void TellBeat(string key, int act, CharacterId? who, string? detail = null)
    {
        List<KeyValuePair<string, string?>> parameters = [new(ChronicleParameters.Reason, key), new(ChronicleParameters.Level, act.ToString(CultureInfo.InvariantCulture))];
        if (detail is not null)
        {
            parameters.Add(new(ChronicleParameters.To, detail));
        }

        Campaign.Record(ChronicleEntryKind.PassageBeat, parameters, who is { } id ? [id] : []);
    }

    /// <summary>True if she sailed with the convoy, not after it.</summary>
    public bool SailedWithConvoy => Campaign.Chronicle.Entries
        .Any(e => e.Kind == ChronicleEntryKind.PhaseChanged && e.Get(ChronicleParameters.Cause)?.Contains("with the convoy", StringComparison.Ordinal) == true);

    private long SailedTick() => Campaign.Chronicle.Entries
        .LastOrDefault(e => e.Kind == ChronicleEntryKind.PhaseChanged && e.Get(ChronicleParameters.To) == nameof(Expedition.Simulation.Campaign.CampaignPhase.Voyage))?.Tick ?? 0;

    // Who sees it from the rail: the pilot (Velho) or the woman who knows the coast (Ximena) if they sailed,
    // else the best seaman on deck. Not the captain.
    private CharacterId? Watcher()
    {
        var able = Campaign.Crew.Where(c => c.CanWork && c.Id != Campaign.CaptainId).ToList();
        return (able.FirstOrDefault(c => c.PersonId == "person.velho") ?? able.FirstOrDefault(c => c.PersonId == "person.ximena")
                ?? able.OrderByDescending(c => OnDeck(c.Id)).ThenByDescending(c => c.Skills.Get("skill.seamanship")).ThenBy(c => c.Id).FirstOrDefault())?.Id;
    }
}
