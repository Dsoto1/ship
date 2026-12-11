using Expedition.Simulation.Characters;
using Expedition.Simulation.Core;
using Expedition.Simulation.History;
using Expedition.Simulation.Port;
using Expedition.Simulation.Voyage;

namespace Expedition.Simulation.World;

/// <summary>
/// The hands' threads (docs/THREADS.md): who people were in port comes back at the voyage's turning points.
/// On an evening at sea one hand says or does something that goes back to their story; coming ashore and
/// when the relief ship comes, the same. If the captain learned their story in port (the fact), it is the
/// deeper line. Each line is told once, and kept in the chronicle.
/// </summary>
public sealed partial class SimulationRunner
{
    /// <summary>The thread stages.</summary>
    public const string ThreadSea = "sea", ThreadLandfall = "landfall", ThreadRelief = "relief";

    /// <summary>The hour of the evening at sea when a hand's line may come up.</summary>
    public const int ThreadHour = 20;

    /// <summary>Leagues the Garza must have run before the first evening's line: the port is behind her.</summary>
    public const double ThreadAfterLeagues = 15;

    /// <summary>What someone says at a stage of their thread, deeper if the captain learned their story; null if they have none.</summary>
    public string? ThreadLine(CharacterId id, string stage)
    {
        var thread = PersonOf(id)?.Thread;
        var line = stage switch
        {
            ThreadSea => thread?.Sea,
            ThreadLandfall => thread?.Landfall,
            ThreadRelief => thread?.Relief,
            _ => null,
        };
        if (line is null)
        {
            return null;
        }

        return line.Known is { } known && line.Deeper is { } deeper && Campaign.Knowledge.Assess(id, known) is not null ? deeper : line.Text;
    }

    /// <summary>True if this stage of their thread has been told.</summary>
    public bool ThreadTold(CharacterId id, string stage) => Campaign.Chronicle.Entries.Any(e =>
        e.Kind == ChronicleEntryKind.Confided && e.Characters.Contains(id) && e.Get(ChronicleParameters.To) == stage);

    /// <summary>The living company with a line at this stage, in the company's order.</summary>
    public IReadOnlyList<CharacterId> WithThread(string stage) => Campaign.Crew
        .Where(c => c.SurvivalState is SurvivalState.Alive or SurvivalState.Incapacitated && ThreadLine(c.Id, stage) is not null)
        .Select(c => c.Id)
        .ToList();

    /// <summary>Tells a stage of someone's thread (once), into the chronicle; false if there is nothing to tell.</summary>
    public bool TellThread(CharacterId id, string stage)
    {
        if (ThreadTold(id, stage) || ThreadLine(id, stage) is not { } line)
        {
            return false;
        }

        Campaign.Record(ChronicleEntryKind.Confided, [new(ChronicleParameters.To, stage), new(ChronicleParameters.Reason, line)], id);
        return true;
    }

    // At sea, on the evening hour, one hand whose sea line is untold says it, in the company's order.
    private void StepThreads()
    {
        if (Campaign.Voyage is not { Outcome: VoyageOutcome.UnderWay } voyage || voyage.LeaguesSailed < ThreadAfterLeagues
            || Campaign.Clock.Tick % SimulationClock.TicksPerDay != ThreadHour * SimulationClock.TicksPerHour)
        {
            return;
        }

        foreach (var id in WithThread(ThreadSea))
        {
            if (Campaign.Characters[id].SurvivalState == SurvivalState.Alive && TellThread(id, ThreadSea))
            {
                return;
            }
        }
    }
}
