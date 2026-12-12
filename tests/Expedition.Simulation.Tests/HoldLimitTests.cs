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

    // Buys the lot until the chandler or the hold refuses; returns how many and the refusal.
    private static (int Bought, string Reason) BuyUntilRefused(SimulationRunner runner, int lot)
    {
        runner.Campaign.Port!.Funds = 100_000;
        for (var bought = 0; ; bought++)
        {
            if (runner.Buy(lot) is { Succeeded: false } refused)
            {
                return (bought, refused.Reason);
            }
        }
    }

    [Fact]
    public void TheHoldFillsBeforeTheChandlerRunsOut()
    {
        var runner = Port();
        var (bought, reason) = BuyUntilRefused(runner, WaterLot);

        Assert.InRange(bought, 10, Shipped.Port!.Goods[WaterLot].Stock - 1);
        Assert.Contains("No room in the hold", reason);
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
        BuyUntilRefused(runner, WaterLot);
        while (runner.HoldRoom() is { } room && room.Total - room.Used >= Shipped.Port!.BerthLitres)
        {
            Assert.True(runner.Buy(1).Succeeded);
        }

        var refused = runner.SlingHammock();

        Assert.False(refused.Succeeded);
        Assert.Contains("too full", refused.Reason);
    }
}
