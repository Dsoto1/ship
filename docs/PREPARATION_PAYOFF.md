# What the preparation bought

The port's choices (whose water, which tools, how much seed and spare gear) now come back by name at sea and
on the beach. Built 2026-12-12, the last of the proposals from the owner's note that the game felt disjointed.

## At sea

- **As she sails** the hold is counted into the chronicle (`Provisioned`), so it can be compared later. Nothing
  new is saved: it is a chronicle entry.
- **Ten days out** the stores are counted (`StoresReported`, a card "The stores counted"): each named seller's lot
  is told for what it is. Gil's casks are "sweet still". Hob's casks "smell of the river, though no one is ill of
  it yet", and later "one down with the flux from it". Hob's sacks lose "a ration over the side to weevils and
  rot". The chandler's plain stores are mentioned only if they turn or make someone ill.
- The moments that were already there (falling ill from Hob's water, stores spoiling) still name the lot.

## On the beach

The landing card ends with **What La Bocana bought you**, the credit first (+) and then what is wanting (−):

| Line | From |
|---|---|
| Stores | each named lot: kept the whole passage, or what turned and who it made ill |
| Spares | oakum, planks, rope and sailcloth used at sea, of how many carried |
| Tools | what was bought besides the ship's own chest (three axes, one saw): more hands at work at once, spares when one breaks |
| Seed | more than the ship's seed chest: more garden beds |

The lines are true to the simulation: tools limit how many work at once and break in use; seed limits beds.

## Code

`SimulationRunner.Provisions.cs` (`SailedWith`, `StoresReport`, `PreparationReport`), the card in `Main`
(`StoresReported`), the landing card in `Main.ShowLanded`. Tests: `ProvisionsTests.cs`.
