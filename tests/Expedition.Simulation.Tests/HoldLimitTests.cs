using Expedition.Simulation.Campaign;
using Expedition.Simulation.Content;
using Expedition.Simulation.Scenarios;
using Expedition.Simulation.World;

namespace Expedition.Simulation.Tests;

public class HoldLimitTests
{
    private static readonly GameContent Shipped = ContentLoader.LoadFromDirectory(Path.Combine(AppContext.BaseDirectory, "data"));

    private const int WaterLot = 0;

    private static SimulationRunner Port() => ExpeditionScenario.Create(Shipped, CampaignState.DefaultSeed);

    // Water lots, both chandlers', until the hold refuses one; returns the refusal.
    private static string BuyUntilRefused(SimulationRunner runner)
    {
        runner.Campaign.Port!.Funds = 100_000;
        foreach (var lot in new[] { WaterLot, 22, 23 })
        {
            while (runner.Buy(lot) is var result && result.Succeeded)
            {
            }

            if (runner.Buy(lot) is { Succeeded: false } refused && refused.Reason.Contains("No room", StringComparison.Ordinal))
            {
                return refused.Reason;
            }
        }

        return "";
    }

    [Fact]
    public void TheHoldFillsBeforeTheChandlersRunOut()
    {
        var runner = Port();
        var reason = BuyUntilRefused(runner);

        Assert.StartsWith("No room in the hold", reason);
        var room = runner.HoldRoom()!.Value;
        Assert.True(room.Total - room.Used < runner.LotLitres(WaterLot));
    }

    [Fact]
    public void AHammockTakesRoomFromTheStores()
    {
        var runner = Port();
        var before = runner.HoldRoom()!.Value.Total;

        Assert.True(runner.SlingHammock().Succeeded);

        Assert.Equal(before - Shipped.Port!.BerthLitres, runner.HoldRoom()!.Value.Total);
    }

    [Fact]
    public void AFullHoldTakesNoHammock()
    {
        var runner = Port();
        BuyUntilRefused(runner);
        while (runner.HoldRoom() is { } room && room.Total - room.Used >= Shipped.Port!.BerthLitres)
        {
            Assert.True(runner.Buy(1).Succeeded);
        }

        var refused = runner.SlingHammock();

        Assert.False(refused.Succeeded);
        Assert.Contains("too full", refused.Reason);
    }
}
