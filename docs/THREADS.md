# The hands' threads

Who people were in port comes back at the voyage's turning points, so the twelve who can sign on stay the
same people from the quay to the relief ship. Built 2026-12-11, from the owner's note that the game felt
disjointed.

## What happens

| Stage | When | Shown |
|---|---|---|
| `sea` | An evening at sea (20:00), once the Garza has run 15 leagues: one hand a night, in the company's order, each once | A card at sea ("Gil, of an evening") and the chronicle |
| `landfall` | Going ashore: the first two of the company with a line | Beats of the arrival scene, after the boat is run up |
| `relief` | When the relief ship judges the charter: everyone alive | Lines on the relief ship's card |

The dead say nothing; the incapacitated are not chosen at sea.

## The deeper line

Each line can have a `known` fact and a `deeper` text. If the captain learned that fact in port (from the
person's own topic), the deeper line is said instead: Gil talks of the fifth child, Ximena of her son, Don
Fernán of his. Facts outlast the port in the knowledge book, so no new save data is needed; what has been
told is read back from the chronicle (`Confided` entries).

## Data

In `data/port/bocana.json`, on a person:

```json
"thread": {
  "sea": {"text": "…", "known": "fact.gil_family", "deeper": "…"},
  "landfall": {"text": "…"},
  "relief": {"text": "…", "known": "fact.gil_family", "deeper": "…"}
}
```

The content check refuses a line without text, and a `known` fact that isn't the person's own and told by one
of their topics. Seven new facts were added for this (`fact.bartolo_alone`, `fact.leonor_copy`,
`fact.gil_family`, `fact.nuno_sea`, `fact.rodrigo_uncle`, `fact.wat_taken`, `fact.pascual_father`), each told by
an existing topic. Lines must stand on their own: they never name another hand, who might not be aboard.

## Code

- `SimulationRunner.Threads.cs`: `ThreadLine`, `TellThread`, `WithThread`, the evening at sea (`StepThreads`).
- Landing lines in `GoAshore`; relief lines after `CharterJudged`.
- Game: the alert in `Main` (chronicle kind `Confided`, stage `sea`), the `voice` beats in `ArrivalSequence`, the
  relief card in `Main.ShowCharterJudged`.
- Tests: `ThreadTests.cs`.
