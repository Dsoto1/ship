using Expedition.Simulation.World;
using Godot;

namespace Expedition.Game;

/// <summary>
/// The opening (the owner's question "the game feels disjointed": the charter from the first minute). A new
/// voyage begins with the Company's factor, Micer Lorenzo Varzi, handing the captain his commission on the quay: a
/// letter on parchment under the Company's seal saying why he is sailing (the factory at Punta Ceniza has gone
/// silent), what he is to do, by when, with what, and what the relief ship will judge when it comes. Every figure is
/// read from the game's own rules (the port's, the charter's), so the letter and the game never disagree. The game
/// stands still while it is open; "Take the charter" (or Enter) starts the clock.
/// </summary>
public partial class CharterView : Control
{
    private PanelContainer _letter = null!;
    private Label _to = null!, _story = null!, _terms = null!, _judged = null!;
    private TextureRect _portrait = null!;

    /// <summary>The charter has been taken: the voyage begins.</summary>
    public event Action? Taken;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        Theme = Ui.BuildTheme();
        Visible = false;
        MouseFilter = MouseFilterEnum.Stop;
        var dim = new ColorRect { Color = new Color(0.02f, 0.05f, 0.08f, 0.55f), MouseFilter = MouseFilterEnum.Ignore };
        AddChild(dim);
        dim.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var centre = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore };
        AddChild(centre);
        centre.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        _letter = Ui.ParchmentPanel(Ui.SpaceXl, Ui.SpaceL);
        _letter.CustomMinimumSize = new Vector2(860, 0);
        centre.AddChild(_letter);
        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", Ui.SpaceS);
        Ui.ContentOf(_letter).AddChild(column);

        var banner = Ui.Title("The Company's Charter", Ui.TextDisplay + 2, Ui.InkDark);
        banner.HorizontalAlignment = HorizontalAlignment.Center;
        column.AddChild(banner);
        var under = Ui.Text("The Ledra–Varzi Company, holders of the Crown's lease on embrawood", Ui.TextMeta + 1, Ui.InkDarkSoft);
        under.HorizontalAlignment = HorizontalAlignment.Center;
        column.AddChild(under);
        column.AddChild(new ColorRect { Color = new Color(Ui.InkDark, 0.5f), CustomMinimumSize = new Vector2(0, 2), MouseFilter = MouseFilterEnum.Ignore });

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", Ui.SpaceL);
        column.AddChild(row);
        var frame = Ui.PanelOf(Ui.InkDark, Ui.Gold, 3, 3);
        frame.SizeFlagsVertical = SizeFlags.ShrinkBegin;
        row.AddChild(frame);
        _portrait = new TextureRect
        {
            CustomMinimumSize = new Vector2(104, 130),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
        };
        frame.AddChild(_portrait);
        var words = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        words.AddThemeConstantOverride("separation", Ui.SpaceS);
        row.AddChild(words);
        _to = Ui.Text("", Ui.TextMeta + 1, Ui.InkDarkSoft, 680);
        words.AddChild(_to);
        _story = Ui.Prose("", Ui.TextBody, Ui.InkDark, 680);
        words.AddChild(_story);

        column.AddChild(Ui.Text("The terms", Ui.TextBody, Ui.InkDark));
        _terms = Ui.Prose("", Ui.TextMeta + 1, Ui.InkDark, 800);
        column.AddChild(_terms);
        column.AddChild(Ui.Text("What the relief ship will judge", Ui.TextBody, Ui.InkDark));
        _judged = Ui.Prose("", Ui.TextMeta + 1, Ui.InkDark, 800);
        column.AddChild(_judged);

        var foot = new HBoxContainer();
        foot.AddThemeConstantOverride("separation", Ui.SpaceL);
        column.AddChild(foot);
        var seal = Ui.Title("Varzi", Ui.TextHeading + 2, new Color("#7A2E1E"));
        seal.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        seal.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        foot.AddChild(seal);
        var keep = Ui.Text("Kept with the ship's papers: Expedition (X).", Ui.TextMeta, Ui.InkDarkSoft);
        keep.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        foot.AddChild(keep);
        var take = Ui.Button(Ui.ButtonKind.Primary, "Take the charter", "Begin: hire the crew, buy the stores, and sail with the convoy  (Enter)", Close);
        take.CustomMinimumSize = new Vector2(210, Ui.MinHit + 10);
        foot.AddChild(take);
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (Visible && (@event.IsActionPressed("ui_accept") || @event.IsActionPressed("ui_cancel")))
        {
            Close();
            GetViewport().SetInputAsHandled();
        }
    }

    /// <summary>Shows the charter for the voyage about to begin.</summary>
    public void Open(SimulationRunner runner)
    {
        var portrait = "res://Assets/Characters/person.varzi/portraits/neutral.png";
        _portrait.Texture = ResourceLoader.Exists(portrait) ? GD.Load<Texture2D>(portrait) : null;
        _portrait.GetParent<Control>().Visible = _portrait.Texture is not null;
        _story.Text = Story(runner);
        _to.Text = To(runner);
        _terms.Text = Terms(runner);
        _judged.Text = Judged(runner);
        Visible = true;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        Ui.FadeIn(_letter);
    }

    private void Close()
    {
        if (!Visible)
        {
            return;
        }

        Visible = false;
        Taken?.Invoke();
    }

    private static string To(SimulationRunner runner)
    {
        var captain = runner.Campaign.CaptainId is { } id ? runner.Campaign.Characters[id].Name : "the captain";
        var day = runner.Campaign.Clock.Tick / Expedition.Simulation.World.SimulationClock.TicksPerDay + 1;
        return $"Micer Lorenzo Varzi, the Company's factor at La Bocana, to {captain}, master of the Garza. Given at La Bocana, {Ui.DateOf(day)}.";
    }

    private static string Story(SimulationRunner runner) =>
        "Two years past, the Company left a garrison at Punta Ceniza on the Ember Coast, to keep its factory and cut "
        + "embrawood. Last season's ship found the post burned, and no one there who would say what became of them. "
        + "You are to sail for Punta Ceniza, learn what befell the factory, raise it again, and hold it for the Company.";

    private static string Terms(SimulationRunner runner)
    {
        if (runner.Content.Port is not { } rules)
        {
            return "";
        }

        var hours = (rules.Departure.Tick - runner.Campaign.Clock.Tick) / (double)Expedition.Simulation.World.SimulationClock.TicksPerHour;
        return string.Join("\n", new[]
        {
            $"{Ui.IconLead}  Sail with this season's convoy, at dawn on {Ui.DateOf(rules.Departure.Day)}: {Math.Floor(hours / 24):0} days and {Math.Floor(hours % 24):0} hours from now. A ship that stays after it pays {rules.LateFeePerHalfDay} sueldos for every half day in port.",
            $"{Ui.IconLead}  Sign on at least {rules.MinimumCrew} hands. The Garza berths {rules.Berths}. No one aboard has been to the Ember Coast: find someone who knows the way.",
            $"{Ui.IconLead}  The Company advances {rules.Funds} sueldos for wages and stores. Feed the company for a passage of three to four weeks.",
        });
    }

    private static string Judged(SimulationRunner runner)
    {
        if (runner.Content.Shore?.Region?.Charter is not { } charter)
        {
            return "";
        }

        var lines = new List<string>
        {
            $"The relief ship comes {charter.ReliefDay} days after you land. Her master will read these terms against what he finds:",
            $"{Ui.IconLead}  the factory standing again on the Ceniza headland{(charter.Palisade ? ", behind a palisade" : "")};",
            $"{Ui.IconLead}  {charter.Logs} logs of embrawood, cut and stacked for her hold;",
            $"{Ui.IconLead}  at least half of those who landed alive, and never fewer than {charter.AliveAtLeast};",
            $"{Ui.IconLead}  the trade peace kept with the coast's people. Raid them, take them, or sell the wood to interlopers, and the charter is void.",
        };
        return string.Join("\n", lines);
    }
}
