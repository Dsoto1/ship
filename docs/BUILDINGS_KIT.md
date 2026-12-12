# Trial: houses from the Medieval Village MegaKit

The port's ordinary houses can be built from the modular pieces of Quaternius's Medieval Village MegaKit
(CC0, credited in `game/Assets/CREDITS.md`) instead of from boxes. It is a trial, off by default.

- `--kit`: every ordinary house (two storeys or more, not a room you can enter, not the sail loft) is a kit house.
- `--kit=alternate`: every other house, to compare the two side by side.

`game/Scripts/KitBuilding.cs` assembles a house from 2 m wall pieces (a 3 m storey). Each wall is laid out in
whole pieces at their own width, centred, with a narrow plain strip at either end for what is left over, so
doors and windows are never stretched (a wall within 30 cm of whole pieces stretches them that little
instead). A round street door in the middle of the ground floor, windows with open shutters above, an
occasional balcony, dressed corners. The kit's nearest roof is turned a quarter so the ridge runs along the
street and the brick gable ends are at the sides, as on the code-built houses; a chimney stands through the
ridge. The pieces are fetched by `tools/fetch_assets.py` (source `itch-kit`), which copies only the 35
pieces listed in `game/Assets/assets.json` and scales the textures to 1024 px. It also tones the wood, tile,
plaster and stone colours down (`tone`: saturation, brightness) to sit with the rest of the port. About 15 MB.

Known limits: the kit is a storybook style; storeys taller than 3 m stretch the pieces upward a little;
eaves of neighbouring houses overlap where the row is tight; rooms you enter, the chapel and the sail loft
stay code-built.
