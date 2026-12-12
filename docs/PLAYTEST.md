# Playtest guide: the settlement, its people, its buildings, the ship

This guide is for checking the latest work in the running game: the menus and port fixes, the building kit trial, workplaces (step W), the community (C),
people (P), the new buildings, and the ship (S). Set up Git, .NET and Godot first, as `TESTING_ON_MAC.md`
describes.

You can test two ways:
1. **Play it through:** Godot's ▶ Run button, from the port, over the sea, to the landing. That is the real
   game, but the later parts come weeks of game time in. Even at 240× a game day takes about six minutes.
2. **Jump straight to a moment** with launch shortcuts (below). This is the way to test the later parts:
   the relief ship's settlers, the privateer, the buildings.

## Launching with shortcuts

Build once, then launch from the Terminal. Everything after the lone `--` is a shortcut:

```bash
cd ~/Documents/ship
git pull
cd game
dotnet build
/Applications/Godot_mono.app/Contents/MacOS/Godot --path . -- --testdeck --ashore=coast.punta_ceniza --camphours=30 --meeting=none
```

If your Godot app has another name, type the start of the line, `/Applications/`, and drag the Godot app
from Finder into the Terminal window: it fills in the path. Then add `/Contents/MacOS/Godot`.

| Shortcut | What it does |
|---|---|
| `--testdeck` | The test captain's ship and company (six people), at sea. |
| `--ashore=coast.punta_ceniza` | Landed at Punta Ceniza, the ship at anchor, camp made. |
| `--camphours=N` | N hours of camp life run before you see it (720 is 30 days). |
| `--meeting=none` | No delegation waiting when it opens. |
| `--meeting=privateer` | The privateer comes now. |
| `--raise=house,smokehouse` | Buildings already standing. Names: `hut`, `house`, `storehouse`, `cookhouse`, `infirmary`, `workshop`, `smokehouse`, `forge`, `salt_pans`, `chapel`, `trading_house`, `lookout`, `boat_shed`, `magazine`, `battery`, `garden`, `well`, `landing`. |
| `--give=item.powder:20,item.shot:20` | Put in the camp's stores. |
| `--charter=kept` | The charter judged now (`kept`, `in_part`, `revoked`), and the relief ship's settlers ashore. |
| `--learn=know.salt` | Something the coast's peoples know, as if told. |
| `--trust=people.mahenu:60` | A people's trust set. |
| `--panel=ship` | The Camp drawer open (People: `--panel=people`). |

Save with **Cmd + S** and load with **Cmd + L** at any point, or from the menu (**Esc**). Launched with shortcuts, the game skips the title screen.

## Retest: walking and pausing (fixed 2026-10-31)

```
-- --menu=none
```

- [ ] **Clicking around:** no stutter steps. Click again ahead of the captain and he carries on; click behind him and he
      slows, turns and walks back.
- [ ] **Feet:** the planted foot stays put; no gliding. People walk at different paces.
- [ ] **Pause:** paused mid-walk, he stays exactly where he is, and on resume carries on without a jump.
- [ ] **Walks of their own** (Meshy, 2026-10-31): people walk differently. Women, the young, the old, officers and
      anyone with a limp each have their own gait (`docs/WALKS.md`). To see one walk on the captain, add
      `--walkclip=walk_proud` (or `walk_casual`, `walk_limp`, `walk_unsteady`, `walk_quick`…).
- [ ] **Each at their own pace** (2026-11-01): the old walk slower, with the old walk. Simón the sailmaker (66) shuffles,
      and Bartolo (61) walks carefully. The sick and the hurt slow down too, and so do people carrying planks or crates.

## Retest: the recruiting screens (reworked 2026-10-31)

```
-- --menu=none
```

- [ ] **Talking:** right-click someone and Talk (gold). What they say is on parchment; the questions are clearly
      buttons; questions already asked are quieter and listed last.
- [ ] **Terms:** once you ask what they want, the "A berth aboard the Garza" box appears with a gold offer button.
- [ ] **Signing on:** make an offer they take. A card comes up with SIGNED stamped on their portrait, a bell and
      coins, and how many hands she still wants. "Welcome aboard" closes it.

## Retest: hats, shadows and the chapel (fixed 2026-11-01)

- [ ] **Hats:** look at the captain (and Hob, Paco, Pons, Simón) from behind. The hat covers the head, with no scalp
      showing between the brim and the crown.
- [ ] **Shadows:** under the shutters and window frames, the shadows on the walls have clean edges, not stair-steps.
      Watching a wall at 10× or 60×, the shadows hold still between small steps instead of shimmering.
- [ ] **The chapel:** walk to it (north of the market). The gable faces the street with a bell-cote and bell on the
      peak, a round window in the gable, and a stone doorway with oak doors. Nothing floats.

## Retest: paying a hand off (new 2026-11-01)

```
-- --menu=none --hire=7
```

- [ ] **Pay off:** click a signed-on hand. Their card has a quiet "Pay off…" button; the first press asks if you are
      sure, and the second turns them off. They walk down the gangway, the berth is free, and the purse is unchanged.
- [ ] **They won't come back:** their card says "Paid off. Will not sail with you now", and an offer is refused.
- [ ] **The crew notice:** the chronicle records it; the others' respect for you drops (more for their friends).
- [ ] **The port talks:** for a day, someone seeking a berth asks a tenth more ("They say you turn men off…").

## Retest: hammocks in the hold (new 2026-11-01)

```
-- --menu=none --hire=7 --panel=cargo
```

- [ ] **Room in the hold:** the Cargo drawer has it at the top. "Sling a hammock" costs 150 sueldos and gives one more
      berth, up to three (10 in all).
- [ ] **More hands:** with every berth full, an offer is refused with "the chandler can sling hammocks". With a hammock
      slung, it is taken.
- [ ] **Crowded:** with more than 7 hands, the crew chip in the top bar turns amber ("Crowded: 8 in a hold built for 7"),
      and the stores line feeds the extra mouths.
- [ ] **At sea:** a crowded ship has more fever and flux, and the chronicle gives "crowded below decks" as a reason.

## New: the charter, start to finish (2026-12-11)

```
-- --menu=none --opening
-- --testdeck --arrive --goashore
```

- [ ] **The letter:** a new voyage opens on the Company's charter, Micer Varzi's portrait at its head: who it is to, the
      terms (sail by, the late fee, the hands, the berths, the purse) and what the relief ship will judge. "Take the
      charter" (or Enter) starts the clock, and Varzi points you to Hernando the docker.
- [ ] **The charter card:** the top-left card is now "The charter" in every phase, with four stages (Fit out · Cross ·
      Land · Hold), the current one in gold. In port it has the old checks; at sea the leagues, the company alive and
      the stores against the days left; ashore the relief ship's terms, ticked as they are met, and the days until she comes.
- [ ] **The arrival:** going ashore plays a short scene with time stopped: the ship at anchor, the boat coming in
      through the surf, the company on the sand around her, then the ground. Esc or "Skip" cuts it short. Then the
      "Landfall at …" card.

## New: the hands' threads (2026-12-11)

```
-- --menu=none --hire=6 --sea --seadays=3 --panel=chronicle
-- --menu=none --hire=6 --sea --seadays=3 --arrive --goashore
```

- [ ] **Evenings at sea:** at 20:00 most evenings one hand says or does something that goes back to who they were in
      port: a card ("Pons, of an evening") and a chronicle line. Each hand once.
- [ ] **Deeper if you listened:** talk to Gil about his family (or Ximena about Mahenu, Don Fernán about Corvera)
      before sailing, and their line at sea is a different, deeper one.
- [ ] **The landing:** in the arrival scene two of the company are remembered coming ashore (Velho in the wash with
      his chart case, Nuño lighting the first fire).
- [ ] **The relief ship:** her card has a line for each of the company still alive.
- [ ] **The boat:** the company sits in the boat on the way in, the captain in the stern.
- [ ] **Long cards scroll:** the landfall and relief cards scroll inside the frame; the buttons stay on it.

## New: what the preparation bought (2026-12-12)

```
-- --menu=none --hire=6 --buy=22,23,24,10,11,18,5 --sea --seadays=11 --panel=chronicle
-- --menu=none --hire=6 --buy=22,23,24,10,11,18,5 --sea --seadays=11 --arrive --goashore
```

(Lots: 22 Gil's water, 23 Hob's water, 24 Hob's biscuit, 10 an axe, 11 a saw, 18 wheat seed, 5 oakum.)

- [ ] **Ten days out:** a card, "The stores counted": Gil's casks sweet, Hob's water smelling of the river (or
      someone down with the flux from it), Hob's biscuit going over the side.
- [ ] **The landing card:** scroll to the bottom for "What La Bocana bought you": the stores, spares used at sea,
      tools and seed beyond the ship's chest, the credit (+) first and what is wanting (−) after.
- [ ] **Skimp and see:** sail without buying tools or seed, and the card says so.

## New: a more active voyage (2026-12-12)

```
-- --menu=none --hire=6 --sea --seadays=6
-- --menu=none --hire=6 --sea --seadays=2 --event=event.morning_fair
```

- [ ] **Slowing for moments:** at 60× or faster, a hand's story of an evening, the stores counted or a skill
      learned drops the speed to 1× for a few seconds, then it goes back. Settings: "Slow to 1× for what happens on
      deck, then go on" turns it off. Choosing a speed yourself cancels the return.
- [ ] **The morning question:** at 08:00 at sea the officer of the watch (the best seaman on deck) asks one thing,
      low on the screen, with the camera on whoever asks: weather coming, the water low, the sick below, a hand worn out,
      or a fair morning to scrub. The first answer leaves things as they are, and Esc gives it. The reply is a
      line, and the day goes on.
- [ ] **Events acted out on deck:** an event about someone is no longer a card. They walk aft to the captain (or go
      where it happens: in the main shrouds, in the water astern, two hands squared up amidships, the sick laid on
      deck, the refusers at the mainmast), the camera finds them, and the text and choices come up low on the screen.
      Events about no one (a strange sail, dolphins) keep the card. Try `--event=event.man_overboard`,
      `--event=event.foul_water`, and with Pascual signed on `--event=event.pascual_aloft`.
- [ ] **Weather you can see coming:** once a gale or storm is foreseen ("Heavy weather coming"), the swell builds
      and the sky greys more each hour until it breaks. Hands striking the topmasts or mending rigging are seen up
      in the main shrouds (`--event=event.morning_weather --choose=reef`). About three gales in ten pass astern
      after all ("It passed astern"): then the topmasts struck early only cost her speed. A storm never passes.
- [ ] **A passage with a shape:** three acts, each with its title high on the screen. I, Clearing the land: the
      first evening a hand watches La Bocana's headland drop astern. II, The middle passage: the third morning the
      convoy parts company (or, sailing after it, she is alone). Call at an island (Chart) and anchoring plays as a
      scene: the anchorage, the boat going in for water, what there is to eat, the people if any
      (`--island=island.aguada,anchor`); next morning an unhappy hand may ask leave to stay there. Sail past one
      and the crew talk of it at supper. III, The coast: weed, land birds, the water's colour, the smell of land in
      the night, each seen by Velho or Ximena if they sailed.
- [ ] **The hold has a limit:** in Cargo, "Room in the hold" says how full it is (880 litres in all), and each
      lot says what share of the hold it takes. Water, food, timber, tools, seed and hammocks all want the same
      room: once a lot won't fit, its button greys out ("No room in the hold"), and a hammock takes room from the
      stores. A full crew can still be victualled for the long passage, but not with much else besides
      (`--menu=none --hire=6 --buy=0,1,6,10 --panel=cargo`).
- [ ] **Passengers who bring their own:** besides the hands, up to four passengers, in places of their own in the
      hold (each takes 40 litres of it). Don Fernán, Father Anselmo (the colony's priest, who pays nothing), Micer
      Varzi (the Ligurese factor), Marta the ropemaker, and Paco the carter, who brings his wife Catalina: six
      people for four places. Father Anselmo points you to Paco and Marta, the chandler to Varzi, Marta to the
      priest. Each brings 30 days of their own biscuit and water and eats it first; if the passage runs long, they
      eat the ship's (the Log says when). They stand no watch, the roster says "passenger", and ashore they are
      settlers, their leftover stores going into the camp's. "Put ashore…" on their card gives back the fare.
      (`--menu=none --hire=6 --select=person.paco --talk --topics=topic.paco.land,topic.paco.terms`;
      at sea: `--menu=none --hire=6 --passengers=person.paco,person.marta --sea --seadays=3 --panel=people`.)
- [ ] **Share or not:** the first morning a passenger's own food is gone, the officer asks whether passengers draw
      the same as the hands (Esc), half rations (once a day, like short rations; the passenger trusts you less,
      the hands think the better of you), or pay for what they eat (coin into the purse; the passenger likes you
      less). Asked once a voyage; the passenger's card says which it is
      (`--menu=none --hire=6 --passengers=person.marta --sea --seadays=2 --event=event.morning_passenger_stores`).
- [ ] **The passengers' own troubles:** each passenger has something of their own at sea, once a voyage. Varzi
      copies the stores book and the course into a Ligurese ledger; Father Anselmo asks on a Sunday that the hands
      hear Mass, and on short rations rebukes you before them all; Don Fernán gives orders in the waist in a gale;
      Catalina tells the forecastle the water is not fit to wash fish in; Marta offers to put the chafed rigging
      right. Try `--passengers=person.anselmo --sea --seadays=2 --event=event.anselmo_sunday` (and
      `event.varzi_ledger`, `event.anselmo_rebuke`, `event.ulloa_orders`, `event.catalina_water`,
      `event.marta_splice` with that passenger aboard).

## 0a. Menus and saving

Launch with nothing after the `--` (or Godot's Run button).

- [ ] **Title screen:** New voyage, Continue, Load, Settings, Quit.
- [ ] **Pause menu:** Esc (or the Menu tab) gives Resume, Save, Load, Settings, Controls, Main menu, Quit.
- [ ] **Save slots:** save under a name, save over it, delete one. The list shows day, place and when saved.
- [ ] **Loading:** a save from the list puts you back where you were; Continue loads the latest.
- [ ] **Settings:** volume, window, interface size, edge panning, what pauses the game. Kept after a restart.

## 0b. The port: moving and looking

```
-- --menu=none
```

- [ ] **Click to walk:** left-click the ground, the captain walks there, with the preparation card open.
- [ ] **Preparation card:** the – button folds it; Readiness has its own toggle.
- [ ] **Event windows:** can be tucked to a bar at the top.
- [ ] **Camera:** middle-drag, two-finger drag and pinch; edge panning if on.
- [ ] **Walking:** feet keep pace with the ground at 1×, 2× and 10×.
- [ ] **The tavern:** thin walls, framed doorway, the inside shows as you reach the door, no flicker.
- [ ] **House fronts:** no beams across windows or doors; windows set back with sills and shutters.

## 0c. Port houses from the free kit (the default)

```
-- --menu=none --kit=alternate
```

- [ ] Every other house is built from the kit; no gaps or floating pieces.
- [ ] With no flag, every ordinary house is from the kit, and the game runs smoothly; `--kit=off` gives the old ones.

## 1. Workplaces (step W)

```
-- --testdeck --ashore=coast.punta_ceniza --camphours=30 --meeting=none --panel=ship
```

- [ ] **Camp drawer:** has Build, Workplaces, The ship, Self-sufficiency.
- [ ] **Placing a hut:** choose Hut and click **Place**, then set it on the sand. A shape follows the mouse,
      and you cannot place it touching another building.
- [ ] **Workplaces card:** the hut shows, with a lead and a priority you can change.
- [ ] **Waiting reason:** when no one is at it, it says why in orange (hands, materials, night, weather…).
- [ ] **History:** once it is built, open its history: who built it, from what, when.

## 2. The community (step C)

Same launch.

- [ ] **The community card:** a word (Good, Steady…) with its reasons, minus first, plus after.
- [ ] **Policies:** change Rations to Short, and the top bar's Food reading lengthens. Change it back.
- [ ] **Working day:** Long ends the work later. Watch the clock and who is still working at 19:00.
- [ ] **Reserves:** set Keep water to 20 days, and more people fetch water.
- [ ] **Self-sufficiency:** after `--raise=storehouse`, "A storehouse" is ticked and the Chronicle says so.

## 3. People (step P)

```
-- --testdeck --ashore=coast.punta_ceniza --camphours=30 --meeting=none --charter=kept --panel=people
```

- [ ] **Roster:** fourteen people, the six and eight settlers (Andrés Pardo, Tomé Casal…).
- [ ] **Households:** two couples, e.g. "Andrés Pardo and Leonor Pardo".
- [ ] **Settler's record:** says they came with the relief ship to settle, and whom they live with.
- [ ] **Chronicle:** the settlers coming ashore, and the homes made.
- [ ] **Revoked charter:** launch with `--charter=revoked` instead. No settlers come, and anyone badly
      strained "took passage home".

Children take months to come: a woman in a household expects at about one chance in 120 a day, and a
child comes 270 days later. To see one, leave a save with settlers running at 240× for a long while.

## 4. The new buildings

Each line is its own launch. Add them after `--testdeck --ashore=coast.punta_ceniza --camphours=30 --meeting=none --panel=ship`.

| Add | Check |
|---|---|
| `--charter=kept --raise=house` | [ ] Next morning (run at 240× to 06:00) the Chronicle says a couple "moved into a house of their own". The community card has "a household with no house of its own" for the other couple. |
| `--raise=smokehouse --give=item.fish:30` | [ ] Within the day someone is at **Smoke fish**. The Cargo screen shows smoked fish. |
| *(nothing extra)* | [ ] Choose **Salt pans** and Place: it is refused, saying it is to be learned of Kessat. |
| `--learn=know.salt --raise=salt_pans --give=item.fish:20` | [ ] Someone **Boils salt**, then **Salts fish**. Salt fish shows in Cargo. |
| `--raise=forge --give=item.iron:6` | [ ] Someone **Forges a tool**. The Chronicle names the tool. The "A tool mended" milestone is ticked. |
| `--raise=chapel` | [ ] The community card shows "Sunday kept at the chapel". |
| `--raise=trading_house --trust=people.mahenu:30 --meeting=people.mahenu` | [ ] Trade with them, and their trust grows a little more than without it. That is hard to see, so this one is optional. |

## 5. The ship (step S)

```
-- --testdeck --ashore=coast.punta_ceniza --camphours=30 --meeting=none --panel=ship
```

**The ship card**, in the Camp drawer, under Workplaces:
- [ ] **Status:** "At anchor off, her hull at 100%: left alone, fouling and wearing."
- [ ] **Sending aboard:** click two names. They go aboard, leave the beach, and the line says "kept,
      and wearing slowly".
- [ ] **Fish at sea:** with three aboard it is refused (she wants four). With four aboard, she goes. Run a
      day at 240×: "back from a day's fishing", with fish in Cargo.
- [ ] **Along the coast:** with four aboard, run four days. The Chronicle lists the shore seen from the sea,
      and the Chart (M) shows more coast.
- [ ] **Bringing them ashore:** click the names again, and they are back at the fire.

**Careening:** launch with `--camphours=720 --raise=boat_shed --give=item.oakum:6,item.plank:3`. Thirty days
left alone wear her under 90%.
- [ ] Someone **Careens the ship**, and her hull goes up 10% a turn.

**Guns and privateers:**

```
-- --testdeck --ashore=coast.punta_ceniza --camphours=30 --panel=ship --raise=lookout,battery,magazine --give=item.powder:20,item.shot:20,item.trade_cloth:10 --meeting=privateer
```

- [ ] **The lookout's warning:** the Chronicle says "From the lookout: a sail to the south…". You have a day.
- [ ] **Land guns:** click it. The card says 2 on the platform.
- [ ] **Holding the ship:** send four aboard. The card says how many guns can be fought.
- [ ] **Her boat:** run to the next morning. The Gannet's boat comes, a meeting with four choices. Fight
      says "about N in 10".
- [ ] **Fight her off:** the outcome is in the Chronicle. Powder and shot are used. With four aboard, the
      ship is still at anchor whatever happened.

**Without a lookout or anyone aboard:** launch with `--meeting=privateer` alone.
- [ ] The Gannet is there at once, and Fight is greyed out.
- [ ] **Carry the stores into the forest:** the stores are plundered and the ship is cut out. The ship card
      says there is no ship.

## Reporting back

For each section, tell me which boxes worked. For anything wrong, send:
- a screenshot;
- what you did just before;
- any red lines in the Terminal.

A save that shows it helps most. It is in
`~/Library/Application Support/The Expedition/saves/quicksave.expedition.json`.
