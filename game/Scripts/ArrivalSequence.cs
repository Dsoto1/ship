using Expedition.Simulation.Characters;
using Expedition.Simulation.Core;
using Expedition.Simulation.World;
using Godot;

namespace Expedition.Game;

/// <summary>
/// The arrival: the bridge from the passage to the shore, as the departure is from the port to the sea.
/// The ship at anchor off the site, the boat going in through the surf, the company on the sand, the
/// camp's ground taken in; then the first-night card. Written from the expedition as it is (her name,
/// the leagues sailed, who is left, a wreck if she was lost). The interface steps aside and time
/// stands still meanwhile; Escape or "Skip" cuts to the end.
/// </summary>
public partial class ArrivalSequence : CanvasLayer
{
    private const float BeatSeconds = 4.6f;

    private readonly List<(string Kind, string Text)> _beats = [];
    private PanelContainer _panel = null!;
    private Label _text = null!;
    private ColorRect _fade = null!;
    private int _index = -1;
    private float _clock;
    private float _closing = -1;

    /// <summary>True while the arrival is playing.</summary>
    public bool Playing { get; private set; }

    /// <summary>The kind of the beat being told: "anchor", "boat", "beach" or "ground".</summary>
    public string Kind { get; private set; } = "";

    /// <summary>How far the beat has run, 0 to 1 (the boat's way in, the camera's drift).</summary>
    public float Progress => Mathf.Clamp(_clock / BeatSeconds, 0, 1);

    /// <summary>True once the company is on the sand: their figures are shown.</summary>
    public bool Landed => Kind is "beach" or "voice" or "ground" || !Playing;

    /// <summary>The arrival is over.</summary>
    public event Action? Finished;

    public override void _Ready()
    {
        Layer = 20;
        var root = new Control { MouseFilter = Control.MouseFilterEnum.Ignore, Theme = Ui.BuildTheme() };
        root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(root);

        _fade = new ColorRect { Color = new Color(0, 0, 0, 0), MouseFilter = Control.MouseFilterEnum.Ignore };
        _fade.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        root.AddChild(_fade);

        _panel = Ui.Frame(Ui.SpaceL, Ui.SpaceM);
        _panel.AnchorLeft = 0.5f;
        _panel.AnchorRight = 0.5f;
        _panel.AnchorTop = 1;
        _panel.AnchorBottom = 1;
        _panel.OffsetLeft = -330;
        _panel.OffsetRight = 330;
        _panel.OffsetBottom = -40;
        _panel.GrowVertical = Control.GrowDirection.Begin;
        root.AddChild(_panel);
        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", Ui.SpaceM);
        _panel.AddChild(column);
        _text = Ui.Text("", Ui.TextBody + 2, Ui.Ink, 600);
        column.AddChild(_text);
        var skip = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
        column.AddChild(skip);
        skip.AddChild(Ui.Button("Skip ▸", "Straight to the beach  (Esc)", Skip));
        Visible = false;
    }

    /// <summary>Plays the arrival for the company just come ashore.</summary>
    public void Play(SimulationRunner runner)
    {
        _beats.Clear();
        _beats.AddRange(Beats(runner));
        _index = 0;
        _clock = 0;
        _closing = -1;
        Kind = _beats[0].Kind;
        _text.Text = _beats[0].Text;
        _fade.Color = new Color(0, 0, 0, 1);
        _panel.Visible = true;
        CreateTween().TweenProperty(_fade, "color", new Color(0, 0, 0, 0), 1.4f);
        Ui.FadeIn(_panel);
        Visible = true;
        Playing = true;
    }

    /// <summary>The beats, from the expedition as it stands.</summary>
    public static List<(string Kind, string Text)> Beats(SimulationRunner runner)
    {
        var campaign = runner.Campaign;
        var site = runner.CampSite?.Name ?? "the shore";
        var ship = campaign.Voyage?.ShipName ?? "the ship";
        var leagues = campaign.Voyage?.LeaguesSailed ?? 0;
        var ashore = campaign.Crew.Where(c => c.SurvivalState is SurvivalState.Alive or SurvivalState.Incapacitated).ToList();
        var captain = campaign.CaptainId is { } captainId ? campaign.Characters.GetValueOrDefault(captainId) : null;
        var first = ashore.FirstOrDefault(c => c.Id != campaign.CaptainId && c.SurvivalState == SurvivalState.Alive) ?? captain;
        var hurt = ashore.Count(c => c.SurvivalState == SurvivalState.Incapacitated);
        var wrecked = campaign.Wreck is not null;
        var beats = new List<(string, string)>
        {
            ("anchor", wrecked
                ? $"What is left of {ship} lies on the rocks off {site}, the sea working in her. The boat is all that can still swim."
                : $"{Capital(ship)} lets go her anchor off {site}" + (leagues >= 1 ? $", {leagues:0} leagues out of La Bocana." : ".") + " The surf runs white along the sand, and behind it the forest."),
            ("boat", $"The boat goes in through the breakers, {captain?.Name ?? "the captain"} in the stern, {Spelled(Math.Max(1, ashore.Count - 1))} at the oars and the thwarts."),
            ("beach", $"They jump over into the wash and run her up the sand. {first?.Name ?? "Someone"} is the first to stand on the Ember Coast."
                + (hurt > 0 ? $" {Capital(Spelled(hurt))} must be carried up." : "")),
        };
        // The landing as two of them remember it (their threads, told as they came ashore).
        beats.AddRange(campaign.Chronicle.Entries
            .Where(e => e.Kind == Expedition.Simulation.History.ChronicleEntryKind.Confided && e.Get(Expedition.Simulation.History.ChronicleParameters.To) == SimulationRunner.ThreadLandfall)
            .Select(e => ("voice", e.Get(Expedition.Simulation.History.ChronicleParameters.Reason) ?? "")));
        beats.Add(
            ("ground", $"{Capital(Spelled(ashore.Count))} of them, and all they have: water to find, shelter to raise, a fire to keep. The forest stands silent above the sand."));
        return beats;
    }

    private static string Spelled(int n) => n is >= 0 and <= 12
        ? ((string[])["none", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve"])[n]
        : n.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    private void Skip()
    {
        if (_closing < 0)
        {
            _closing = 0;
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (Playing && @event is InputEventKey { Pressed: true, Keycode: Key.Escape })
        {
            Skip();
            GetViewport().SetInputAsHandled();
        }
    }

    public override void _Process(double delta)
    {
        if (!Playing)
        {
            return;
        }

        var dt = (float)delta;
        if (_closing >= 0)
        {
            _closing += dt;
            _fade.Color = new Color(0, 0, 0, Mathf.Clamp(_closing / 0.9f, 0, 1));
            if (_closing >= 0.9f)
            {
                Playing = false;
                Kind = "";
                _panel.Visible = false;
                Finished?.Invoke();
                var tween = CreateTween();
                tween.TweenProperty(_fade, "color", new Color(0, 0, 0, 0), 1.0f);
                tween.TweenCallback(Callable.From(() => Visible = false));
            }

            return;
        }

        _clock += dt;
        if (_clock < BeatSeconds)
        {
            return;
        }

        _index++;
        if (_index >= _beats.Count)
        {
            _clock = BeatSeconds;
            _closing = 0;
            return;
        }

        _clock = 0;
        Kind = _beats[_index].Kind;
        _text.Text = _beats[_index].Text;
        Ui.FadeIn(_panel);
    }
}
