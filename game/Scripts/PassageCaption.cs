using Godot;

namespace Expedition.Game;

/// <summary>
/// The passage's shape on screen (docs/VOYAGE_PROPOSAL.md §4). An act's title, "II · The middle passage",
/// comes up high in the middle and fades on its own while the game runs. A scene, such as calling at an
/// island, is a few lines told one after another in the low strip while the clock waits, skipped with Esc.
/// </summary>
public partial class PassageCaption : CanvasLayer
{
    private const float ActSeconds = 5.5f;
    private const float LineSeconds = 5f;

    private PanelContainer _act = null!;
    private Label _actNumber = null!;
    private Label _actTitle = null!;
    private float _actClock = -1;

    private PanelContainer _scene = null!;
    private Label _sceneTitle = null!;
    private Label _sceneText = null!;
    private readonly List<string> _lines = [];
    private int _index = -1;
    private float _clock;

    /// <summary>True while a scene is being told (the clock should wait).</summary>
    public bool Playing { get; private set; }

    /// <summary>The scene is over, told or skipped.</summary>
    public event Action? Finished;

    public override void _Ready()
    {
        Layer = 18;
        var root = new Control { MouseFilter = Control.MouseFilterEnum.Ignore, Theme = Ui.BuildTheme() };
        root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(root);

        _act = Ui.Frame(Ui.SpaceXl, Ui.SpaceM);
        _act.AnchorLeft = _act.AnchorRight = 0.5f;
        _act.AnchorTop = _act.AnchorBottom = 0;
        _act.OffsetLeft = -260;
        _act.OffsetRight = 260;
        _act.OffsetTop = 150;
        _act.MouseFilter = Control.MouseFilterEnum.Ignore;
        _act.Visible = false;
        root.AddChild(_act);
        var actColumn = new VBoxContainer();
        actColumn.AddThemeConstantOverride("separation", Ui.SpaceXs);
        _act.AddChild(actColumn);
        _actNumber = Ui.Text("", Ui.TextHeading, Ui.Brass);
        _actNumber.HorizontalAlignment = HorizontalAlignment.Center;
        actColumn.AddChild(_actNumber);
        _actTitle = Ui.Text("", Ui.TextDisplay, Ui.Ink);
        _actTitle.HorizontalAlignment = HorizontalAlignment.Center;
        actColumn.AddChild(_actTitle);

        _scene = Ui.Frame(Ui.SpaceL, Ui.SpaceM);
        _scene.AnchorLeft = _scene.AnchorRight = 0.5f;
        _scene.AnchorTop = _scene.AnchorBottom = 1;
        _scene.OffsetLeft = -330;
        _scene.OffsetRight = 330;
        _scene.OffsetBottom = -Ui.AboveTabBar - 40;
        _scene.GrowVertical = Control.GrowDirection.Begin;
        _scene.Visible = false;
        root.AddChild(_scene);
        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", Ui.SpaceM);
        _scene.AddChild(column);
        _sceneTitle = Ui.Text("", Ui.TextHeading, Ui.Brass);
        column.AddChild(_sceneTitle);
        _sceneText = Ui.Text("", Ui.TextBody + 2, Ui.Ink, 600);
        column.AddChild(_sceneText);
        var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
        column.AddChild(row);
        row.AddChild(Ui.Button("Carry on ▸", "Leave the scene  (Esc)", End));
    }

    /// <summary>An act begins: its number and title, for a few seconds.</summary>
    public void ShowAct(string number, string title)
    {
        _actNumber.Text = number;
        _actTitle.Text = title;
        _act.Modulate = Colors.White;
        _act.Visible = true;
        _actClock = 0;
        Ui.FadeIn(_act);
    }

    /// <summary>Tells a scene, a line at a time, while the clock waits.</summary>
    public void PlayScene(string title, IReadOnlyList<string> lines)
    {
        if (lines.Count == 0)
        {
            return;
        }

        _lines.Clear();
        _lines.AddRange(lines);
        _index = 0;
        _clock = 0;
        _sceneTitle.Text = title;
        _sceneText.Text = _lines[0];
        _scene.Visible = true;
        Ui.FadeIn(_scene);
        Playing = true;
    }

    private void End()
    {
        if (!Playing)
        {
            return;
        }

        Playing = false;
        _scene.Visible = false;
        Finished?.Invoke();
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (Playing && @event is InputEventKey { Pressed: true, Keycode: Key.Escape })
        {
            End();
            GetViewport().SetInputAsHandled();
        }
    }

    public override void _Process(double delta)
    {
        var dt = (float)delta;
        if (_actClock >= 0)
        {
            _actClock += dt;
            // Fade out over the last second.
            _act.Modulate = new Color(1, 1, 1, Mathf.Clamp(ActSeconds - _actClock, 0, 1));
            if (_actClock >= ActSeconds)
            {
                _actClock = -1;
                _act.Visible = false;
            }
        }

        if (!Playing)
        {
            return;
        }

        _clock += dt;
        if (_clock < LineSeconds)
        {
            return;
        }

        _clock = 0;
        _index++;
        if (_index >= _lines.Count)
        {
            End();
            return;
        }

        _sceneText.Text = _lines[_index];
        Ui.FadeIn(_scene);
    }
}
