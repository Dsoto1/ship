using Expedition.Simulation.Characters;
using Expedition.Simulation.Content;
using Expedition.Simulation.Core;
using Expedition.Simulation.History;
using Expedition.Simulation.Persistence;
using Expedition.Simulation.Scenarios;
using Expedition.Simulation.Tasks;
using Expedition.Simulation.World;
using Godot;

namespace Expedition.Game;

/// <summary>
/// Entry point of the game scene. Loads content, starts a campaign in port (or the test deck), steps
/// simulated time, draws the state and turns player input into simulation commands. In port the
/// waterfront and the moored Garza are drawn together and the captain walks the town (R2a); at sea the
/// Garza is drawn alone on the ocean.
/// The simulation is the only source of truth: this node holds view state only (selection, speed,
/// camera), so saving never needs anything from the scene.
/// </summary>
public partial class Main : Node3D
{
    /// <summary>Simulation ticks (in-game minutes) per real second for each speed; index 0 is paused (D-007).</summary>
    private static readonly double[] VoyageSpeeds = [0, 1, 10, 60, 240, 720];

    /// <summary>Slower in port, so people can be watched going about their day (D-023).</summary>
    private static readonly double[] PortSpeeds = [0, 0.5, 2, 10, 60, 240];

    private static readonly string[] VoyageSpeedNames = ["Pause", "1×", "10×", "60×", "240×", "720×"];
    private static readonly string[] PortSpeedNames = ["Pause", "Watch", "2×", "10×", "60×", "240×"];

    private static readonly string[] VoyageSpeedTips =
    [
        "Paused: give orders, read, plan", "One game minute a second: watch the work", "Ten minutes a second",
        "An hour a second: routine sailing", "Four hours a second", "Twelve hours a second: open ocean, nothing near",
    ];

    private static readonly string[] PortSpeedTips =
    [
        "Paused: give orders, read, plan", "Watch: half a game minute a second, people at walking pace", "Two minutes a second",
        "Ten minutes a second", "An hour a second", "Four hours a second",
    ];

    // After an interruption the game never resumes faster than this (UI_UX §16).
    private const int SafeResumeSpeed = 2;

    private double[] TicksPerSecond => _runner?.Campaign.Port is not null ? PortSpeeds : VoyageSpeeds;

    // Never simulate more than this many ticks in one frame, so a slow frame cannot snowball.
    private const int MaxTicksPerFrame = 600;
    private const string QuickSaveSlot = GameMenu.QuickSaveSlot;
    // How far in from the anchorage the camp's water's edge lies, metres.
    private const float CampOffshore = 26f;

    private readonly Dictionary<CharacterId, CrewFigure> _figures = [];
    private GameContent _content = null!;
    private SimulationRunner _runner = null!;
    private SaveStore _saves = null!;
    private CameraRig _camera = null!;
    private Node3D _ship = null!;
    private Node3D _shipContents = null!;
    private ShipView _deck = null!;
    private SeaAndSky _world = null!;
    private CoastView _coastView = null!;
    private IslandView _islandView = null!;
    private PassageCaption _passage = null!;
    private readonly List<SeaBird> _birds = [];
    private float _seaState = 1f;
    private long _lastWetTick = long.MinValue / 2;
    private float _seaFog;
    private float _gloom;
    private float _portFog;
    private float _portWind;
    private string? _weatherShown;
    private float _portWet;
    private float _sink;
    private int _chronicleSeen;
    private bool _endingShown;
    private ChronicleFormatter _formatter = null!;
    private readonly System.Random _flicker = new();
    private Hud _hud = null!;
    private PortHud _portHud = null!;
    private PortView _port = null!;
    private PortSound _portSound = null!;
    private ShipSound _shipSound = null!;
    private CampSound _campSound = null!;
    private RegionView _region = null!;
    private string? _developerMeeting;
    private string? _developerLearn;
    private string? _developerTrust;
    private string? _developerGive;
    private string? _developerRaise;
    private string? _developerMenu;
    private string? _developerCharter;
    private string? _developerMapSelect;
    private Node3D _portFigures = null!;
    // Ashore (R6): the beach of the first camp, with its people, laid on the coast in front of the anchorage.
    private CampView _camp = null!;
    private Node3D _campFigures = null!;
    // The camp ground drawn, by site and seed: drawn again for a new campaign or a new site.
    private string? _campBuilt;
    private bool _reportShown;
    private PortCrowd _crowd = null!;
    private HarbourView _harbour = null!;
    private AmbientScenes _ambient = null!;
    private DepartureSequence _departure = null!;
    private ArrivalSequence _arrival = null!;
    private int _speedBeforeArrival = 1;
    private FrameProfiler _profiler = null!;
    private string? _stageShown;
    private Vector3 _profileCentre;

    // The four validation scenes of PORT_EXPERIENCE §21 (R3), each staged the same way every time: a
    // fixed seed, the hour, the weather, the hands and stores, and where the camera looks.
    // Hire: person IDs signed on; Depart: play the departure once staged (scene D is the departure).
    private sealed record Stage(string Id, string Title, int Minutes, string Weather, Vector2 Look, float Zoom, string Hire, string Buy, bool Depart = false);

    private static readonly Stage[] Stages =
    [
        new("dawn-quay", "Scene A: the quay at dawn", 1335, "mist", new Vector2(42, 34), 22f, "", ""),
        // Late morning, not noon: at noon everyone named goes indoors to eat and drink.
        new("midday-market", "Scene B: the market at midday", 195, "fair", new Vector2(40, 23), 22f, "person.leonor,person.tome", "0,1"),
        new("rainy-workshops", "Scene C: the workshop street in rain", 450, "rain", new Vector2(65, 17), 18f, "", ""),
        new("departure-morning", "Scene D: departure morning", 5620, "fair", new Vector2(32, 33), 14f,
            "person.velho,person.pons,person.bartolo,person.rodrigo,person.gil,person.wat,person.pascual", "0,0,0,0,0,1,1,1,1,2,2,3,3,4,5,6", Depart: true),
    ];
    private PreparationView _preparation = null!;
    private bool _farewells;
    private bool _portBuilt;
    private bool _follow = true;
    private CharacterId? _hovered;

    // A building being set down on the beach (R7): which, turned or not, and the cell under the mouse.
    private string? _placingBuilding;
    private bool _placeTurned;
    private GridPosition? _placeAt;
    private bool _placePinned;
    private string? _ghostOrder;

    // A developer's building order: hut, or hut@12:13 to set it down there, hut@12:13t turned.
    private static (string Id, int? X, int? Y, bool Turned) ParseBuildOrder(string order)
    {
        var parts = order.Split('@');
        var id = "building." + parts[0];
        if (parts.Length < 2 || parts[1].TrimEnd('t').Split(':') is not [var xs, var ys] || !int.TryParse(xs, out var x) || !int.TryParse(ys, out var y))
        {
            return (id, null, null, false);
        }

        return (id, x, y, parts[1].EndsWith('t'));
    }
    private PendingAction? _pending;
    private int _crewSeen;

    // Something the captain walks over to do: talk, ask, test or offer; or, with no target, read the
    // notice board at a fixed cell.
    private sealed record PendingAction(CharacterId? Target, string Description, Action Act, long GiveUpTick, GridPosition? Place = null)
    {
        public GridPosition? Heading { get; set; }
    }
    private CharacterId? _selected;
    private int _speedIndex = 1;
    private ConversationView _conversation = null!;
    private SignedOnView _signedOn = null!;
    private CharterView _charterView = null!;

    // Opens the charter at the start of a voyage: the port stands still and the camera finds Micer Varzi.
    private void OpenCharter()
    {
        SetSpeed(0);
        if (_runner.CharacterFor("person.varzi") is { } varzi && _runner.Campaign.Placements.TryGetValue(varzi.Id, out var at))
        {
            _camera.Target = new Vector3(at.Cell.X, 0, at.Cell.Y);
            _follow = false;
        }

        _charterView.Open(_runner);
    }
    private int? _speedBeforeSigning;

    // Shows the signing on, pausing the port if the conversation has not already.
    private void SignedOn(CharacterId id, int advance)
    {
        if (_conversation.With is null && _speedIndex != 0)
        {
            _speedBeforeSigning = _speedIndex;
            SetSpeed(0);
        }

        _signedOn.Open(_runner, id, advance);
    }
    private ChartView _chart = null!;
    private AstrolabeView _astrolabe = null!;
    private int? _speedBeforeChart;
    private CharacterId? _singerHeard;
    private int? _speedBeforeTalk;
    private int _lastRunningSpeed = 1;
    private double _tickFraction;
    private double _elapsed;
    private Vector3 _shipCentre;
    private float _shipYaw;
    private float _heel;

    public override void _Ready()
    {
        try
        {
            _content = ContentLoader.LoadFromDirectory(DataDirectory());
        }
        catch (ContentValidationException ex)
        {
            ShowFatalError(ex.Message);
            return;
        }

        _saves = new SaveStore(ProjectSettings.GlobalizePath("user://saves"));
        GameSettings.Load();
        GameSettings.Apply(GetTree().Root);
        BuildWorld();

        _hud = new Hud();
        AddChild(_hud);
        _hud.SpeedChosen += index => { _slowedFrom = null; SetSpeed(index); };
        _hud.SaveRequested += Save;
        _hud.LoadRequested += Load;
        _hud.MenuRequested += OpenMenu;

        // The game's menus: the title screen, the pause menu, saves and settings.
        _gameMenu = new GameMenu { Name = "GameMenu" };
        AddChild(_gameMenu);
        _gameMenu.Attach(_saves);
        _gameMenu.CanSave = () => _runner is not null && !_departure.Playing && !_arrival.Playing;
        _gameMenu.NewVoyage += () =>
        {
            _hud.HideEnding();
            StartCampaign(ExpeditionScenario.Create(_content, (ulong)System.Random.Shared.NextInt64()), "A new voyage. Click the ground to walk; click anyone to look at them, right-click them to talk.");
            OpenCharter();
        };
        _gameMenu.LoadSlot += slot => { _gameMenu.Close(); if (Load(slot)) { _speedBeforeMenu = null; SetSpeed(1); } };
        _gameMenu.SaveSlot += Save;
        _gameMenu.Closed += () =>
        {
            if (_speedBeforeMenu is { } before)
            {
                SetSpeed(before);
                _speedBeforeMenu = null;
            }
        };
        _gameMenu.ControlsRequested += () => _hud.ToggleControls();
        _hud.CharacterChosen += id => _selected = id;
        _hud.TaskOrdered += OrderTask;
        _hud.StopOrdered += () => { if (_selected is { } id) _hud.ShowResult(_runner.CancelTask(id)); };
        _hud.DutyToggled += (taskId, on) =>
        {
            if (_selected is not { } id) return;
            var duties = _runner.Campaign.DutiesOf(id).Where(d => d != taskId).ToList();
            if (on) duties.Add(taskId);
            _hud.ShowResult(_runner.SetDuties(id, duties));
        };
        _hud.ContinueRequested += CarryOn;
        _hud.EventChoiceMade += choice =>
        {
            var (result, resolution) = _runner.Campaign.World?.Meeting is not null ? _runner.ResolveMeeting(choice) : _runner.ResolveEvent(choice);
            if (resolution is null)
            {
                _hud.ShowResult(result);
                return;
            }

            // The decision's own consequences are in the outcome text; do not repeat them as alerts.
            _chronicleSeen = _runner.Campaign.Chronicle.Entries.Count;
            if (_morningAsked)
            {
                // A morning question is answered and done: the reply is a line, and the day goes on.
                _morningAsked = false;
                ClearStage();
                _hud.HideEvent();
                _hud.Toast(resolution.Text);
                CarryOn();
                return;
            }

            _hud.ShowEventOutcome(resolution.Choice, resolution.Succeeded, resolution.Text);
        };
        _hud.EventClosed += () =>
        {
            ClearStage();
            _hud.HideEvent();
            CarryOn();
        };
        _hud.SailPlanChosen += plan => _hud.ShowResult(_runner.SetSailPlan(plan), plan switch
        {
            Expedition.Simulation.Voyage.SailPlan.PressOn => "Every sail set: press on.",
            Expedition.Simulation.Voyage.SailPlan.HoveTo => "Hove to: riding it out.",
            _ => "Sail set for the weather.",
        });
        _hud.RationingToggled += on => _hud.ShowResult(_runner.SetRationing(on), on ? "Short rations ordered." : "Full rations restored.");
        _hud.NewVoyageRequested += () =>
        {
            _hud.HideEnding();
            StartCampaign(ExpeditionScenario.Create(_content, (ulong)System.Random.Shared.NextInt64()), "A new voyage. Choose your crew.");
        };
        _hud.QueueCleared += () => { if (_selected is { } id) _hud.ShowResult(_runner.ClearQueue(id), "Queued orders cleared."); };

        _portHud = new PortHud();
        AddChild(_portHud);
        _portHud.Attach(_hud);
        _hud.FocusRequested += Focus;
        _portHud.CardClosed += () => _selected = _runner.Campaign.CaptainId;
        // Talking: walk over, then the conversation, with the port standing still until it is done.
        _conversation = new ConversationView { Name = "Conversation" };
        var talkLayer = new CanvasLayer { Name = "ConversationLayer", Layer = 6 };
        AddChild(talkLayer);
        talkLayer.AddChild(_conversation);
        // The opening: the Company's factor hands the captain his charter, with the port standing still.
        _charterView = new CharterView { Name = "Charter" };
        talkLayer.AddChild(_charterView);
        _charterView.Taken += () =>
        {
            SetSpeed(1);
            _portHud.Say("Micer Varzi: \"Hernando the docker was on the last ship. Begin with him, if you want to know what you are sailing into.\"");
        };
        // Someone signed on: a moment of its own, over everything, with the port standing still.
        _signedOn = new SignedOnView { Name = "SignedOn" };
        talkLayer.AddChild(_signedOn);
        _signedOn.Closed += () =>
        {
            if (_speedBeforeSigning is { } before)
            {
                SetSpeed(before);
                _speedBeforeSigning = null;
            }
        };
        // The chart and the noon sight: time stands still while the captain is at the chart.
        _chart = new ChartView { Name = "Chart" };
        talkLayer.AddChild(_chart);
        _astrolabe = new AstrolabeView { Name = "Astrolabe" };
        talkLayer.AddChild(_astrolabe);
        // Ashore, the chart is the coast as it is known (R8).
        _region = new RegionView { Name = "Region" };
        talkLayer.AddChild(_region);
        _region.Closed += CloseChart;
        _region.Said += (result, message) => _hud.ShowResult(result, message);
        _hud.ChartRequested += ToggleChart;
        _hud.BelowRequested += ToggleBelow;
        _hud.PlaceRequested += StartPlacing;
        _chart.Closed += CloseChart;
        _chart.SightRequested += () =>
        {
            var weather = _content.Voyage?.Weathers.FirstOrDefault(w => w.Id == _runner.Campaign.Voyage?.WeatherId);
            _chart.Visible = false;
            _astrolabe.Open((float)(weather?.SeaState ?? 1));
        };
        _astrolabe.Taken += care =>
        {
            if (_runner.Campaign.CaptainId is { } captain)
            {
                var (result, sight) = _runner.TakeNoonSight(captain, care);
                _hud.Toast(result.Succeeded && sight is not null
                    ? $"Noon sight: {_runner.Latitude(sight.Y)}. The reckoning is put right by it."
                    : result.Reason, result.Succeeded ? Severity.Positive : Severity.Attention);
            }

            _chart.Open(_runner);
        };
        _portHud.TalkRequested += id => WalkOverTo(id, "talk", () =>
        {
            var (result, said) = _runner.BeginConversation(id);
            if (!result.Succeeded)
            {
                _portHud.Say(result.Reason);
                return;
            }

            _portHud.Say("");
            _speedBeforeTalk ??= _speedIndex;
            SetSpeed(0);
            _conversation.Open(_runner, id, said);
        });
        _conversation.TopicChosen += (id, topic, asked) =>
        {
            var (result, said, ends) = _runner.Discuss(id, topic);
            _conversation.Add(_runner, asked, result.Succeeded ? said : result.Reason, ends);
        };
        _conversation.AskAboutChosen += (informant, about) =>
        {
            var (result, said) = _runner.AskAbout(informant, about);
            _conversation.Add(_runner, $"What do you know of {_runner.Campaign.Characters[about].Name}?", result.Succeeded ? said : result.Reason);
        };
        _conversation.OfferChosen += (id, advance) =>
        {
            var name = _runner.Campaign.Characters[id].Name;
            var result = _runner.Offer(id, advance);
            _conversation.Add(_runner, _runner.PersonOf(id)?.Seeking?.Passenger == true ? $"Passage, for {Math.Max(0, -advance)} sueldos." : advance < 0 ? $"Passage for {-advance} sueldos." : $"A berth, for {advance} sueldos in advance.",
                result.Succeeded ? Shaken(id) : result.Reason, result.Succeeded);
            if (result.Succeeded)
            {
                SignedOn(id, advance);
            }
        };
        _conversation.Closed += () =>
        {
            SetSpeed(_speedBeforeTalk ?? 1);
            _speedBeforeTalk = null;
        };
        _portHud.AskRequested += (informant, about) => WalkOverTo(informant, $"ask about {_runner.Campaign.Characters[about].Name}", () =>
        {
            var (result, said) = _runner.AskAbout(informant, about);
            _portHud.Say(result.Succeeded ? said : result.Reason);
        });
        _portHud.DemonstrationRequested += (id, skill) => WalkOverTo(id, $"ask for a show of {_content.Skills[skill].Name.ToLowerInvariant()}", () =>
        {
            var result = _runner.RequestDemonstration(id, skill);
            _portHud.Say(result.Succeeded ? $"{_runner.Campaign.Characters[id].Name} nods and goes to show you. Stay and watch it done." : result.Reason);
        });
        _portHud.OfferRequested += (id, advance) => WalkOverTo(id, $"offer a berth for {advance} sueldos", () =>
        {
            var name = _runner.Campaign.Characters[id].Name;
            var result = _runner.Offer(id, advance);
            _portHud.Say(result.Succeeded ? Shaken(id) : result.Reason);
            if (result.Succeeded)
            {
                SignedOn(id, advance);
            }
        });
        _portHud.HammockRequested += () =>
        {
            var result = _runner.SlingHammock();
            _portHud.Say(result.Succeeded ? $"The chandler's man slings a hammock in the hold and battens it. Berths for {_runner.BerthsAboard} now." : result.Reason);
        };
        _portHud.PayOffRequested += id =>
        {
            var name = _runner.Campaign.Characters[id].Name;
            var result = _runner.PayOff(id);
            _portHud.Say(result.Succeeded ? $"{name} is paid off, and carries a sea chest back down the gangway. The crew watch it go." : result.Reason);
        };
        _portHud.DiceRequested += stake =>
        {
            var (result, said) = _runner.PlayDice(stake);
            _portHud.Say(result.Succeeded ? said : result.Reason);
        };
        _portHud.SongRequested += () =>
        {
            var (result, said) = _runner.CallForSong();
            _portHud.Say(result.Succeeded ? said : result.Reason);
        };
        _portHud.RoundRequested += () =>
        {
            var (result, said) = _runner.BuyRound();
            _portHud.Say(result.Succeeded ? said : result.Reason);
        };
        _portHud.NoticesRequested += () =>
        {
            if (_content.Port?.NoticeBoard is not { } board || _content.Locations[_content.Port.Location].FindSpot(board) is not { } spot)
            {
                return;
            }

            _pending = new PendingAction(null, "read the Chamber's notices", () =>
            {
                var (result, said) = _runner.ReadNotices();
                _portHud.Say(result.Succeeded ? said : result.Reason);
            }, _runner.Campaign.Clock.Tick + 3 * SimulationClock.TicksPerHour, spot.Cell);
            _follow = true;
            _hud.ShowStatus("Walking to the Chamber's notice board…");
            CarryOutPending();
        };
        _portHud.BuyRequested += lot => _hud.ShowResult(_runner.Buy(lot, _portHud.OnCredit),
            _portHud.OnCredit ? "Bought on the account. It will be carried aboard." : "Bought. It will be carried aboard.");
        _portHud.SettleRequested += seller => _hud.ShowResult(_runner.PayDebt(seller), "Account settled.");
        _portHud.InspectRequested += seller =>
        {
            var (result, seen) = _runner.Inspect(seller);
            if (result.Succeeded)
            {
                _portHud.Say(seen);
            }
            else
            {
                _hud.ShowResult(result, "");
            }
        };
        _portHud.ClaimAnswered += (creditor, pay) =>
        {
            var result = pay ? _runner.PayClaim(creditor) : _runner.RefuseClaim(creditor);
            _portHud.Say(!result.Succeeded ? result.Reason
                : pay ? $"{_runner.Campaign.Characters[creditor].Name} counts the coins twice and goes off satisfied."
                : $"{_runner.Campaign.Characters[creditor].Name} says the Chamber will hear of this.");
        };

        // Sailing plays the departure first (R2e): the real crew, cargo and claims, then the lines cast off.
        _departure = new DepartureSequence { Name = "Departure" };
        AddChild(_departure);
        _profiler = new FrameProfiler { Name = "Profiler", Crowd = () => _crowd.Count };
        AddChild(_profiler);
        _profiler.Finished += (_, saved) =>
        {
            _hud.Toast($"Profile saved: {saved}");
            if (_developerProfile && _screenshotPath is null)
            {
                GetTree().Quit();
            }
        };
        _departure.Beat += kind =>
        {
            // Those in the crowd who wave to this hand step to the edge; for anyone else, none do.
            _crowd.Wave(kind == "farewell" ? _departure.Current?.Wavers ?? 0 : 0, new Vector2(0, 1));
            switch (kind)
            {
                case "deadline":
                    _portSound.Cue("bell", 0.5f);
                    break;
                case "gangway":
                    _port.Gangway.Visible = false;
                    _portSound.Cue("mallet", 0.45f);
                    break;
                case "lines":
                    _port.Lines.Visible = false;
                    _portSound.Cue("creak", 0.6f);
                    break;
            }
        };
        _departure.Finished += SailNow;

        // Going ashore plays the arrival first: the anchorage, the boat through the surf, the beach.
        _arrival = new ArrivalSequence { Name = "Arrival" };
        AddChild(_arrival);
        _arrival.Finished += () =>
        {
            _camp.BoatComing = null;
            _hud.Visible = true;
            _selected = _runner.Campaign.CaptainId;
            SetSpeed(_speedBeforeArrival);
            ShowLanded();
        };
        _portHud.SetSailRequested += BeginDeparture;
        void SailNow()
        {
            var result = ExpeditionScenario.SetSail(_runner);
            _hud.Visible = true;
            _portHud.Visible = true;
            _port.Gangway.Visible = true;
            _port.Lines.Visible = true;
            if (!result.Succeeded)
            {
                _portHud.Say(result.Reason);
                return;
            }

            ShowWorld();
            _hud.Bind(_runner);
            _hud.SetSpeedNames(VoyageSpeedNames, VoyageSpeedTips);
            _hud.ClosePanel();
            _hud.ShowStatus("Lines cast off. La Bocana falls astern.");
        }

        _sailNow = SailNow;

        // Each new voyage gets its own seed; the seed is saved, so a reported problem can be replayed.
        var seed = (ulong)System.Random.Shared.NextInt64();
        ReadDeveloperArguments(ref seed);
        // --load=PATH: a save written elsewhere (a long run played out by the tests' captain), for staging scenes.
        StartCampaign(_loadPath is { } path ? new SimulationRunner(SaveSerializer.Deserialize(System.IO.File.ReadAllText(path), _content), _content)
            : _testDeck ? WithWatches(TestDeckScenario.Create(_content, seed)) : ExpeditionScenario.Create(_content, seed),
            _loadPath is not null ? "Loaded." : _testDeck ? "At sea. Left-click a crew member, right-click to send them." : "La Bocana. Click the ground to walk; click anyone to look at them, right-click them to talk.");
        if (_startZoom is { } size)
        {
            _camera.Size = size;
        }

        if (_advanceOnStart > 0)
        {
            _runner.Advance(_advanceOnStart);
        }

        DeveloperPort();

        DeveloperForceVoyage();

        // Started as a player starts it (no developer options): the title screen, over the port, paused.
        // --menu=title, pause or settings: that menu open, for screenshots.
        if (OS.GetCmdlineUserArgs().Length == 0 || _developerMenu == "title")
        {
            SetSpeed(0);
            _gameMenu.ShowTitle();
        }
        else if (_developerMenu is "pause" or "settings")
        {
            OpenMenu();
            if (_developerMenu == "settings")
            {
                _gameMenu.DeveloperOpenSettings();
            }
        }

        if (!string.IsNullOrEmpty(_screenshotPath))
        {
            TakeScreenshotAndQuit();
        }
    }

    public override void _Process(double delta)
    {
        if (_runner is null)
        {
            return;
        }

        _elapsed += delta;
        EndMoment();
        WalkTest();
        var speed = TicksPerSecond[_speedIndex];
        if (speed > 0)
        {
            _tickFraction += delta * speed;
            var ticks = (int)Math.Min(Math.Floor(_tickFraction), MaxTicksPerFrame);
            if (ticks > 0)
            {
                _runner.Advance(ticks);
                _tickFraction = Math.Min(_tickFraction - ticks, 0.999);
            }
        }

        CheckAlerts();
        CheckEvent();
        CheckMeeting();
        if (_runner.Campaign.Port is not null)
        {
            // What people say to the captain of their own accord (R2e): greetings in passing are a
            // passing line; someone who has come looking for him is shown and selected.
            foreach (var line in _runner.TakeLines())
            {
                if (line.Approach)
                {
                    _selected = line.Who;
                    _portHud.Say(line.Text);
                }
                else if (!_departure.Playing)
                {
                    _hud.Toast(line.Text);
                }
            }
        }
        CarryOutPending();
        if (_runner.Campaign.Crew.Count() != _crewSeen)
        {
            _crewSeen = _runner.Campaign.Crew.Count();
            _hud.Bind(_runner);
        }

        SyncFigures();
        var inPort = _runner.Campaign.Port is not null;
        // Weather sets the sea and sky; a filling bilge makes her ride lower (ART_BIBLE.md 6.3, 7.2).
        var voyage = _runner.Campaign.Voyage;
        var weather = voyage is null ? null : _content.Voyage?.Weathers.FirstOrDefault(w => w.Id == voyage.WeatherId);
        var step = Mathf.Clamp((float)delta * 0.6f, 0, 1);
        // The signs of a blow coming (VOYAGE §20): a long swell gets up and the sky greys ahead of it,
        // once the hands have read them.
        // They build as it nears (VOYAGE_PROPOSAL §3): faint when first read, heavy in the last hour or two.
        var omen = voyage?.NextWeatherId is { } coming && _content.Voyage?.Weathers.FirstOrDefault(w => w.Id == coming) is { SeaState: >= 2 } foreseen
                   && weather is not null && foreseen.SeaState > weather.SeaState + 0.3
            ? Mathf.Clamp(1f - (voyage.WeatherUntilTick - _runner.Campaign.Clock.Tick) / (float)SimulationClock.TicksPerHour / 8f, 0.3f, 1f) : 0f;
        _seaState = Mathf.Lerp(_seaState, (float)(weather?.SeaState ?? 0.8) + 0.5f * omen, step);
        _seaFog = Mathf.Lerp(_seaFog, (float)(weather?.Fog ?? 0), step * 0.5f);
        // The port's weather (R2d): stone wets quickly in rain and dries slowly, fog and wind come and go.
        var portWeather = _runner.PortWeather;
        var raining = (float)(portWeather?.Rain ?? 0);
        _portWet = Mathf.MoveToward(_portWet, raining, (float)delta * (raining > _portWet ? 0.25f : 0.03f));
        _portFog = Mathf.MoveToward(_portFog, (float)(portWeather?.Fog ?? 0), (float)delta * 0.08f);
        _portWind = Mathf.MoveToward(_portWind, (float)(portWeather?.Wind ?? 0), (float)delta * 0.2f);
        // A shower greys the sky a little, even in fair weather.
        _gloom = Mathf.Lerp(_gloom, _runner.Campaign.Port is not null ? (float)(portWeather?.Gloom ?? 0) : Mathf.Max((float)(weather?.Gloom ?? 0) + 0.4f * omen, _runner.Raining ? 0.35f : 0f), step);
        var targetSink = voyage is null ? 0f : voyage.Outcome == Expedition.Simulation.Voyage.VoyageOutcome.Foundered ? 3.2f : (float)voyage.Bilge / 100f * 0.8f;
        _sink = Mathf.Lerp(_sink, targetSink, Mathf.Clamp((float)delta * 0.4f, 0, 1));
        if (_gloom > 0.75f && speed > 0 && _flicker.NextDouble() < delta * 0.12)
        {
            _world.Flash();
        }

        // The ship rolls, pitches and heaves with the sea (ART_BIBLE.md 12). Visual only.
        var t = (float)_elapsed;
        var swell = inPort ? 0.15f : 0.35f + _seaState * 0.65f;
        var leaving = inPort && _departure.Playing ? _departure.Ship : (Offset: Vector3.Zero, Turn: 0f);
        // Water in her lies to leeward: she lists as the bilge fills. The wind on her beam heels her too,
        // away from it, more as it freshens; before the wind she sails upright.
        var list = _sink * 4.5f;
        var heelTarget = inPort || voyage?.Navigation is not { } heeling || voyage.SailPlan == Expedition.Simulation.Voyage.SailPlan.HoveTo
            ? 0f
            : -Mathf.Sin(Mathf.DegToRad((float)heeling.OffWind)) * Mathf.Clamp((float)(weather?.WindLeaguesPerHour ?? 0) / 1.5f, 0, 1.3f) * 5f;
        _heel = Mathf.Lerp(_heel, heelTarget, Mathf.Clamp((float)delta * 0.4f, 0, 1));
        list += _heel;
        // At sea she swings to the course steered, measured from the course she set out on so the view
        // opens as it always has, and wanders either side of it as the helmsman works the wheel.
        var course = voyage?.Navigation is { } navigation && _content.Voyage?.Route is { } route
            ? -Mathf.Wrap((float)(navigation.Heading - route.Bearing), -180f, 180f)
            : 0f;
        var wander = (Mathf.Sin(t * 0.11f) * 1.6f + Mathf.Sin(t * 0.27f + 1.3f) * 0.9f) * (0.6f + _seaState * 0.5f);
        _shipYaw = inPort ? 0f : Mathf.MoveToward(_shipYaw, course, (float)delta * (0.8f + Mathf.Abs(course - _shipYaw) * 0.15f));
        _ship.RotationDegrees = new Vector3(Mathf.Sin(t * 0.45f) * 0.8f * swell, inPort ? -90f + leaving.Turn : _shipYaw + wander, Mathf.Sin(t * 0.6f) * 1.6f * swell + list);
        _ship.Position = (inPort ? _port.Berth + leaving.Offset : _shipCentre) + new Vector3(0, Mathf.Sin(t * 0.7f) * 0.08f * swell - _sink, 0);

        // Ashore: she lies at anchor off the beach, broadside on; a wreck lies close in, heeled and settled;
        // foundered at sea, she is gone.
        if (_runner.Campaign.Camp is { } ashoreCamp)
        {
            var wrecked = _runner.Campaign.Wreck;
            _ship.Visible = wrecked is null || wrecked.Remains.Count > 0;
            var settle = wrecked is null ? 0f : 1.6f;
            _ship.RotationDegrees = new Vector3(Mathf.Sin(t * 0.45f) * 0.5f * swell, -90f, Mathf.Sin(t * 0.6f) * 1.0f * swell + (wrecked is null ? 0f : 17f));
            _ship.Position = _shipCentre + new Vector3(0, Mathf.Sin(t * 0.7f) * 0.06f * swell - settle, wrecked is null ? 0f : -13f);
            var landing = _runner.Campaign.ActiveTasks.Values.Any(task => _content.Tasks[task.DefinitionId].Lands);
            var ashoreCount = _content.Items.Keys.Sum(_runner.Campaign.SharedStore.Count);
            _camp.Show(ashoreCamp, ashoreCount, _runner.CampFireBurning, landing, _runner.CampWater() is not null, _world.Darkness, t);
            _camp.ShowSettlement(_runner);
            _camp.ShowVisitors(_runner.Campaign.World?.Meeting is { Kind: "delegation" } meeting ? meeting.Community : null);
            if (_arrival.Playing)
            {
                ArrivalCamera((float)delta);
            }
            else
            {
                FollowCaptain((float)delta);
            }
        }
        else
        {
            _ship.Visible = true;
        }

        var clock = _runner.Campaign.Clock;
        var hour = (float)((clock.Tick + _tickFraction) % SimulationClock.TicksPerDay / SimulationClock.TicksPerHour);
        // The ship's bell strikes the half hours at sea, while time goes slowly enough to hear it.
        if (inPort || _runner.Campaign.Camp is not null)
        {
            _shipSound.Reset();
        }
        else
        {
            _shipSound.Clock(hour, speed switch { <= 0 => ShipSound.Bells.None, <= 1 => ShipSound.Bells.All, <= 10 => ShipSound.Bells.Watches, _ => ShipSound.Bells.None });
        }

        var hull = inPort || !_ship.Visible
            ? new Vector4(9999, 9999, 0.1f, 0.1f)
            : HullOnTheWater();
        // The camera keeps to the port and a little past its ends, but not off into the country; the
        // departure and the profiler's circle are free to go where they need.
        _camera.Bounds = inPort && _departure.Camera is null && !_profiler.Capturing ? new Rect2(-10, -6, 100, 54) : null;
        if (inPort)
        {
            _seaState = 0.35f;
            if (_profiler.Capturing)
            {
                // A slow circle over the scene, the same in every run.
                var angle = _profiler.Progress * Mathf.Tau;
                _camera.Target = _profileCentre + new Vector3(Mathf.Cos(angle) - 1f, 0, Mathf.Sin(angle)) * 5f;
            }
            else if (_departure.Camera is { } shot)
            {
                // The departure moves the camera itself: to the gangway, then after the ship.
                _follow = false;
                // While a beat is about someone (a hand and who came to see them off), close in on them.
                var (target, size) = _departure.Subject is { } who && _figures.TryGetValue(who, out var subject) && subject.Visible
                    ? (subject.GlobalPosition, 8f)
                    : shot;
                if (_departure.Current is { } told && (told.SeenOffBy.Count > 0 || told.Wavers > 0) && _departure.Subject is not null)
                {
                    // Frame the hand and those seeing them off together, across the gangway.
                    target = target.Lerp(new Vector3(_port.Berth.X, 0, 32.9f), 0.5f);
                    size = 11f;
                }
                _camera.Target = _camera.Target.Lerp(target, Mathf.Clamp((float)delta * 1.5f, 0, 1));
                _camera.Size = Mathf.Lerp(_camera.Size, size, Mathf.Clamp((float)delta * 1.2f, 0, 1));
            }
            else
            {
                FollowCaptain((float)delta);
            }
            _port.UpdateLook(_world.Darkness, t, _portWet);
            _port.OpenRoom(RoomToOpen(), (float)delta);
            FadeForeground((float)delta);
            ListenToThePort(hour, (float)delta);
            // Rain and fog thin the crowd; stall covers go on, the ships at anchor vanish into fog.
            _crowd.Density = 1f - 0.7f * _portWet - 0.3f * _portFog;
            SceneryMaterial.Wind = 0.15f + _portWind;
            _crowd.MinutesPerSecond = (float)speed;
            _crowd.Update(hour, (float)(delta * speed), _portWet, speed == 0 ? 0f : Mathf.Max(0.8f, 1f + Mathf.Log((float)speed) * 0.25f));
            _harbour.Update(hour, (float)(delta * speed), (float)delta, _world.Darkness, _portFog);
            _port.Covered = raining >= 0.5f;
            _ambient.Update((int)hour, _runner.RainingInPort, new Vector2(_camera.Target.X, _camera.Target.Z), (float)delta, speed == 0, speed <= 2);
            if (portWeather is not null && portWeather.Id != _weatherShown)
            {
                if (_weatherShown is not null)
                {
                    _hud.Toast(portWeather.Says);
                }

                _weatherShown = portWeather.Id;
            }
        }

        // The Garza's preparation as it stands (R2c): stores on the quay and deck, the stage's dressing.
        if (Engine.GetProcessFrames() % 6 == 0)
        {
            _preparation.Show(Expedition.Simulation.Port.ShipPreparation.Of(_runner.Campaign, _content), _runner.RainingInPort);

            // Departure morning: from first light, people come down to the quay to see her off (PORT_EXPERIENCE §5).
            var farewells = inPort && (_departure.Playing || (_preparation.Stage == Expedition.Simulation.Port.PreparationStage.DepartureMorning && hour >= 4.5f));
            if (farewells != _farewells)
            {
                _farewells = farewells;
                _crowd.SetGathering(farewells ? new Vector3(33.5f, 0, 32.6f) : null, 12, new Vector2(0, 1));
            }
        }
        var making = voyage is { Outcome: Expedition.Simulation.Voyage.VoyageOutcome.UnderWay } ? 0.3f + (float)voyage.SpeedLeaguesPerHour * 1.3f : 0f;
        _world.FitShadows(_camera.FarthestGround);
        _world.UpdateWorld(hour, _seaState, making, (float)delta, _camera.Target, hull, _gloom, inPort ? _portFog : _seaFog, inPort ? 0f : Mathf.DegToRad(_ship.RotationDegrees.Y), inPort ? null : _runner.Raining);
        // Ashore the camp has its own sounds: the surf, the wind in the trees, the rain, the work (R7).
        var ashore = _runner.Campaign.Camp is not null;
        _campSound.Update(ashore, _runner.Raining, _runner.StormAshore,
            ashore ? _runner.Campaign.ActiveTasks.Values.Where(t => _runner.Campaign.Placements.TryGetValue(t.CharacterId, out var p) && !p.IsMoving).Select(t => t.DefinitionId) : [],
            (float)TicksPerSecond[_speedIndex], (float)delta);
        _shipSound.Rain(!inPort && !ashore && _runner.Raining ? Mathf.Clamp(0.4f + _seaState * 0.25f, 0, 1) : 0f, (float)delta);
        var pumping = !inPort && _runner.Campaign.ActiveTasks.Values.Any(t => _content.Tasks[t.DefinitionId].ShipPerHour?.Bilge < 0);
        // Below decks the sea and wind come muffled through her planking.
        _shipSound.Sea(inPort || ashore || voyage is null ? 0f : _seaState, inPort || ashore || weather is null ? 0f : (float)weather.WindLeaguesPerHour, Mathf.Max(_seaFog, _deck.Cutaway ? 0.7f : 0f), pumping, (float)delta);
        _coastView.Show(inPort ? null : voyage?.Navigation, _runner.Coast, _content.Voyage?.Route?.Bearing ?? 0, _shipCentre, _camera.Size, _world.Darkness, _gloom, (float)delta);
        var raised = inPort || voyage?.Navigation is not { Call: { Sighted: true } call } ? null
            : _runner.Islands.FirstOrDefault(i => i.Id == call.Island);
        _islandView.Show(raised, raised is null ? default : _runner.IslandTruth(raised).At, voyage?.Navigation, voyage?.Navigation?.Call?.Anchored == true,
            _content.Voyage?.Route?.Bearing ?? 0, _shipCentre, _camera.Size, _world.Darkness, _gloom, (float)delta);
        var cooking = _runner.Campaign.ActiveTasks.Values.Any(task => task.DefinitionId == "task.cook");
        // Sails turn see-through at working zoom so they never hide the crew (ART_BIBLE.md 3); zoom out to see them whole.
        // Set sails fade at working zoom so they never hide the crew; furled at the quay they hide no one.
        _deck.ShowCondition(voyage?.Hull ?? 100, voyage?.Rigging ?? 100, voyage?.PartedLines, voyage?.YardSprung == true,
            voyage?.Prepared.Contains(Expedition.Simulation.Voyage.Preparations.Aloft) == true);
        _deck.UpdateLook(_world.Darkness, inPort ? 1f : Mathf.Lerp(0.38f, 1f, Mathf.SmoothStep(18f, 32f, _camera.Size)), t, cooking, inPort || _runner.Campaign.Camp is not null ? 3.2f : SailSetting(voyage), (float)delta, furled: inPort || _runner.Campaign.Camp is not null);
        _deck.SetWind(inPort || voyage?.Navigation is not { } windOn ? null : (float)-windOn.OffWind, (float)delta);
        ShowShipboard(voyage, weather);
        ShowBelow(voyage);
        // The boat is away while hands are ashore watering or foraging, and gone with the wreck.
        _deck.ShowBoat(_runner.Campaign.Wreck is null && _runner.Campaign.Camp is null && !_runner.Campaign.ActiveTasks.Values.Any(t => _content.Tasks[t.DefinitionId].NeedsWeather?.AtAnchor == true));
        foreach (var bird in _birds)
        {
            bird.Centre = inPort ? _port.Berth + new Vector3(0, 4f, -4f) : _shipCentre + new Vector3(0, 0, -2f);
        }

        var drawTick = _runner.Campaign.Clock.Tick + _tickFraction;
        var animationRate = speed == 0 ? 0f : Mathf.Max(0.8f, 1f + Mathf.Log((float)speed) * 0.25f);
        CrewFigure.FarView = _camera.Size > 26f;
        var captainRoom = _runner.CaptainRoom;
        foreach (var (id, figure) in _figures)
        {
            var character = _runner.Campaign.Characters[id];
            if (_runner.Campaign.Placements.TryGetValue(id, out var placement))
            {
                _runner.Campaign.ActiveTasks.TryGetValue(id, out var task);
                var definition = task is null ? null : _content.Tasks[task.DefinitionId];
                var location = _runner.Location(placement.LocationId);
                var spot = task?.SpotId is { } spotId ? _runner.SpotIn(location.Id, spotId) : null;
                // A cask is rolled, not carried; everything else the task carries is held.
                var carrying = definition?.Carries == "cask" ? null : definition?.Carries;
                // Ashore, a load in hand on its way to the stores (step 2): carried as what it is.
                if (carrying is null && _runner.Campaign.Camp?.InHand.GetValueOrDefault(id.Value) is { Count: > 0 } held)
                {
                    carrying = held.Keys.First() switch
                    {
                        "item.poles" or "item.plank" => "plank",
                        "item.thatch" => "canvas",
                        "item.stone" => "crate",
                        _ => "basket",
                    };
                }
                // The departure's farewells, staged (R3 scene D): whoever has come to see this hand off
                // stands at the quay edge by the gangway and waves.
                Vector3? standAt = null;
                var signing = false;
                if (_departure.Playing && _departure.Current is { Kind: "farewell" or "sponsor" } beat && beat.SeenOffBy.ToList().IndexOf(id) is var giver and >= 0)
                {
                    standAt = new Vector3(_port.Berth.X - 1.2f + giver * 1.4f, 0, 32.9f);
                    signing = beat.Kind == "sponsor";
                }

                // The arrival (ashore): no one on the sand until the boat is in; then the company stands about her.
                var arriving = _arrival.Playing && _runner.Campaign.Camp is not null;
                var inBoat = false;
                if (arriving && !_arrival.Landed && _arrival.Kind == "boat" && _arrivalOrder.IndexOf(id) is var seat and >= 0 and < 9)
                {
                    // In the boat, the captain in the stern and the rest two abreast.
                    standAt = _camp.BoatSeat(seat);
                    inBoat = true;
                }
                else if (arriving && _arrival.Landed && _arrivalOrder.IndexOf(id) is var place and >= 0)
                {
                    var row = place % 4;
                    standAt = _camp.BoatHome + new Vector3(-1.6f + row * 1.1f + (place / 4) * 0.5f, 0, 1.8f + (place / 4) * 1.1f);
                    standAt = standAt.Value with { Y = _camp.HeightAt(standAt.Value.X, standAt.Value.Z) };
                }

                // An event acted out on deck: walking to their place, then as the event has them.
                var staged = _stage.TryGetValue(id, out var part);
                var stageWalking = false;
                if (staged)
                {
                    var along = Mathf.Clamp((float)((_elapsed - _stageStarted) / StageWalkSeconds), 0, 1);
                    standAt = part.From.Lerp(part.To, along * along * (3 - 2 * along));
                    stageWalking = along < 1 && part.From.DistanceTo(part.To) > 0.3f;
                }

                // Work aloft (VOYAGE_PROPOSAL §3): the topmasts struck or the rigging mended, seen done in the main
                // shrouds, one above another, once they have reached the mast.
                var aloftHand = !staged && standAt is null && definition?.Id is "task.strike_topmasts" or "task.repair_rigging"
                                && _runner.Campaign.Voyage is not null && placement.LocationId != SimulationRunner.CampLocation
                                && placement.LocationId != _runner.Content.Port?.Location;
                if (aloftHand)
                {
                    // Up the ratlines from where they stood, over a few seconds, rather than there at once.
                    var above = _runner.Campaign.ActiveTasks.Count(t => t.Key.Value < id.Value && t.Value.DefinitionId == definition!.Id);
                    var top = _deck.InMainShrouds(3f + 1.1f * Math.Min(above, 3));
                    if (!_climbing.TryGetValue(id, out var climb))
                    {
                        climb = (figure.Position, _elapsed);
                        _climbing[id] = climb;
                    }

                    var up = Mathf.Clamp((float)((_elapsed - climb.Since) / ClimbSeconds), 0, 1);
                    standAt = climb.From.Lerp(top, up * up * (3 - 2 * up));
                }
                else
                {
                    _climbing.Remove(id);
                }

                var pose = staged ? (stageWalking ? Pose.Walking : part.Pose)
                    : aloftHand ? Pose.Roping
                    : signing ? Pose.Talking
                    : inBoat ? Pose.Sitting
                    : arriving && standAt is not null ? (character.SurvivalState == SurvivalState.Incapacitated ? Pose.Lying : Pose.Standing)
                    : _runner.Singing == id ? Pose.Waving
                    : _runner.Dicing.Contains(id) ? Pose.Talking
                    : standAt is not null ? Pose.Waving
                    : character.SurvivalState is SurvivalState.Incapacitated or SurvivalState.Dead ? Pose.Lying
                    : definition?.Carries == "cask" ? (placement.IsMoving ? Pose.Rolling : Pose.Lifting)
                    : carrying is not null ? Pose.Carrying
                    : placement.IsMoving ? Pose.Walking
                    : definition is { IsRest: true } ? Pose.Resting
                    : definition is not null ? WorkPose(definition.Id, spot?.Kind)
                    : Pose.Standing;
                // Indoors out of sight, or in a room the captain is not in (the roof is on).
                var inside = character.Membership == Membership.Local && (_runner.IsIndoors(id) || (_runner.RoomOf(id) is { } room && room != captainRoom));
                // In the departure the captain leaves the quay when he goes up the gangway (R2e).
                figure.Visible = staged || arriving ? standAt is not null : standAt is not null || character.SurvivalState != SurvivalState.Missing && !inside && !(id == _runner.Campaign.CaptainId && _departure.Boarded && _departure.Playing);
                var onPort = placement.LocationId == _runner.Content.Port?.Location;
                var onShore = placement.LocationId == SimulationRunner.CampLocation;
                var isCaptain = id == _runner.Campaign.CaptainId;
                figure.Refresh(character, placement, drawTick, id == _selected, Hud.Activity(_runner, character),
                    isCaptain, pose, (float)delta, staged ? 1f : animationRate,
                    inBoat || aloftHand || (staged && part.Afloat) ? (_, _) => standAt!.Value.Y : onPort ? _port.HeightAt : onShore ? _camp.HeightAt : _deck.HeightAt, carrying,
                    showLabel: !_departure.Playing && !_arrival.Playing && (!inPort || isCaptain || id == _hovered), shownName: inPort ? PortHud.KnownName(_runner, id) : null,
                    facing: staged ? part.Face : spot is null ? null : FacingAt(location, spot),
                    inRain: (onPort && _runner.RainingInPort && definition?.Id != "task.shelter") || (onShore && _runner.Raining), standAt: standAt,
                    place: onPort || onShore ? null : _deck.Place,
                    pace: (float)((location.WalkCellsPerMinute ?? _runner.Content.Rules.WalkCellsPerMinute) / SimulationClock.MinutesPerTick * Math.Max(speed, 0.5) * _runner.WalkPace(id)),
                    ticksPerSecond: speed, gait: _runner.GaitOf(id));
                // Below decks with the cutaway off, people are drawn faintly through the deck, so no one vanishes.
                figure.ShowThroughDeck(!onPort && !onShore && !_deck.Cutaway && _deck.IsBelow(placement.CellAt(_runner.Campaign.Clock.Tick)));
                figure.Outline(inPort && !_departure.Playing ? RecruitRim(id) : Colors.Transparent);
            }
        }

        DeclutterLabels();
        _hud.Refresh(_runner, _selected, _speedIndex);
        _portHud.Refresh(_runner, _selected);
        if (_gameMenu.AtTitle)
        {
            _hud.Visible = false;
            _portHud.Visible = false;
        }
        else if (!_hud.Visible && !_departure.Playing && !_arrival.Playing)
        {
            _hud.Visible = true;
        }
        var pointer = GetViewport().GetMousePosition();
        // --hover=person.x: as if the pointer were over them, for screenshots.
        if (_developerHover is { } hoverId && _runner.CharacterFor(hoverId) is { } hoverOf && _figures.TryGetValue(hoverOf.Id, out var hoverFigure))
        {
            _hovered = hoverOf.Id;
            pointer = _camera.UnprojectPosition(hoverFigure.GlobalPosition + new Vector3(0, 1.2f, 0));
        }

        _portHud.Hover(_runner, inPort && !_departure.Playing && _hovered != _runner.Campaign.CaptainId ? _hovered : null, pointer);
    }

    // Which way someone at a spot faces: the spot's own facing, or else the nearest thing beside them
    // (the stall, the bench, the stack), so people turn to their work (PORT_VISUAL_PASS §3.6–7).
    private static Vector2? FacingAt(LocationDefinition location, WorkSpotDefinition spot)
    {
        if (spot.Face is { } face)
        {
            return face switch
            {
                "N" => new Vector2(0, -1), "NE" => new Vector2(0.7f, -0.7f), "E" => new Vector2(1, 0), "SE" => new Vector2(0.7f, 0.7f),
                "S" => new Vector2(0, 1), "SW" => new Vector2(-0.7f, 0.7f), "W" => new Vector2(-1, 0), _ => new Vector2(-0.7f, -0.7f),
            };
        }

        foreach (var (dx, dy) in new[] { (0, -1), (1, 0), (-1, 0), (0, 1), (1, -1), (-1, -1), (1, 1), (-1, 1) })
        {
            if (!location.IsWalkable(new GridPosition(spot.X + dx, spot.Y + dy)))
            {
                return new Vector2(dx, dy);
            }
        }

        return null;
    }

    // How someone looks while working, from the kind of place and the work (PORT_EXPERIENCE §8).
    private static Pose WorkPose(string task, string? kind) => task switch
    {
        "task.drink" or "task.gamble" => kind == "SitPoint" ? Pose.Sitting : Pose.Drinking,
        "task.pray" => Pose.Praying,
        "task.sell_fish" => Pose.Gutting,
        "task.trade_goods" or "task.dun_debtor" or "task.serve_drinks" or "task.play" or "task.meet_in_secret" or "task.buy_at_market" or "task.gossip" => Pose.Talking,
        "task.inspect_ship" => Pose.Inspecting,
        "task.watch_water" or "task.fish" => Pose.Watching,
        "task.catch_rain" => Pose.Roping,
        "task.stand_guard" or "task.read_notices" or "task.shelter" => Pose.Leaning,
        "task.steady_plank" => Pose.Steadying,
        "task.catch_breath" => Pose.Sitting,
        "task.wait_in_irons" or "task.treat_patients" or "task.keep_accounts" or "task.study_charts" => kind == "SitPoint" ? Pose.Sitting : Pose.Working,
        _ => kind switch
        {
            "CarryPickup" => Pose.Lifting,
            "HammerStation" => Pose.Hammering,
            "SawStation" => Pose.Sawing,
            "RopeWork" => Pose.Roping,
            "SitPoint" => Pose.Sitting,
            "LeanPoint" or "WatchWater" => Pose.Watching,
            _ => Pose.Working,
        },
    };

    // The port's sound follows where the camera looks and how busy each place is (PORT_VISUAL_PASS §3.14).
    private void ListenToThePort(float hour, float delta)
    {
        var market = 0;
        var workers = 0;
        var smiths = 0;
        var fish = 0;
        foreach (var (id, task) in _runner.Campaign.ActiveTasks)
        {
            if (task.DefinitionId is "task.sell_fish" or "task.buy_at_market" or "task.trade_goods" or "task.gossip" or "task.play")
            {
                market++;
                fish += task.DefinitionId == "task.sell_fish" ? 1 : 0;
            }
            else if (task.DefinitionId == "task.smithing")
            {
                smiths++;
            }
            else if (_content.Tasks[task.DefinitionId].Skill is "skill.carpentry" or "skill.crafting")
            {
                workers++;
            }
        }

        _portSound.Activity = (market, workers, smiths, fish);
        _portSound.Wind = _portWind;
        _portSound.Inside = _runner.CaptainRoom is not null;
        // The tavern's evening: a song sung while it lasts, the bones thrown while a game goes round.
        var singer = _runner.Singing;
        if (singer != _singerHeard)
        {
            if (singer is { } who && _runner.PersonOf(who)?.Song is { } song)
            {
                _portSound.Sing(song.Voice);
            }
            else
            {
                _portSound.StopSinging();
            }

            _singerHeard = singer;
        }

        var dicing = _runner.Dicing.Count > 0;
        if (dicing && !_portSound.Dicing)
        {
            _portSound.Cue("dicecup", 0.8f);
        }

        _portSound.Dicing = dicing;
        _portSound.Update(new Vector2(_camera.Target.X, _camera.Target.Z), hour, _portWet, delta, (float)TicksPerSecond[_speedIndex]);
    }

    // Foreground pieces (the hoist, a moored ship's rig) thin out while they stand between the camera and
    // the captain or the person selected, so they add depth without hiding people (PORT_VISUAL_PASS §3.12).
    private void FadeForeground(float delta)
    {
        var watched = new[] { _runner.Campaign.CaptainId, _selected }.OfType<CharacterId>().Distinct()
            .Where(_figures.ContainsKey).Select(id => _figures[id].GlobalPosition + new Vector3(0, 0.9f, 0)).ToList();
        foreach (var (node, material, bounds) in _port.Foreground)
        {
            var covering = false;
            foreach (var person in watched)
            {
                if (_camera.IsPositionBehind(person))
                {
                    continue;
                }

                var screen = _camera.UnprojectPosition(person);
                var rect = new Rect2(_camera.UnprojectPosition(bounds.Position), Vector2.Zero);
                for (var i = 0; i < 8; i++)
                {
                    rect = rect.Expand(_camera.UnprojectPosition(bounds.GetEndpoint(i)));
                }

                // In front of them (nearer the camera) and over them on screen.
                var nearer = _camera.GlobalTransform.Basis.Z.Dot(bounds.GetCenter() - person) > 0;
                covering |= nearer && rect.Grow(12).HasPoint(screen);
            }

            var alpha = material.AlbedoColor.A;
            material.AlbedoColor = new Color(1, 1, 1, Mathf.MoveToward(alpha, covering ? 0.28f : 1f, delta * 3f));
        }
    }

    // The camera keeps the captain in view in port until the player pans away; F brings it back.
    private void FollowCaptain(float delta)
    {
        if (_camera.Panned)
        {
            _camera.Panned = false;
            _follow = false;
        }

        if (!_follow || _runner.Campaign.CaptainId is not { } captain || !_figures.TryGetValue(captain, out var figure))
        {
            return;
        }

        _camera.Target = _camera.Target.Lerp(figure.GlobalPosition, Mathf.Clamp(delta * 2.5f, 0, 1));
    }

    // Walks to a fixed place (the notice board) and acts on arriving within speaking distance of it.
    private void CarryOutAtPlace(PendingAction pending, CharacterId captain)
    {
        var place = pending.Place!.Value;
        var here = _runner.Campaign.Placements[captain];
        var cell = here.CellAt(_runner.Campaign.Clock.Tick);
        if (Math.Max(Math.Abs(cell.X - place.X), Math.Abs(cell.Y - place.Y)) <= SimulationRunner.SpeakingDistance && !here.IsMoving)
        {
            _pending = null;
            _portHud.ShowPending(null);
            pending.Act();
            return;
        }

        if (_runner.Campaign.Clock.Tick > pending.GiveUpTick)
        {
            _pending = null;
            return;
        }

        if (!here.IsMoving)
        {
            var location = _runner.Location(here.LocationId);
            foreach (var d in new[] { (0, 1), (1, 1), (-1, 1), (1, 0), (-1, 0), (0, 2), (1, 2), (-1, 2) })
            {
                var next = new GridPosition(place.X + d.Item1, place.Y + d.Item2);
                if (location.IsWalkable(next) && _runner.MoveCharacter(captain, next).Succeeded)
                {
                    break;
                }
            }
        }

        _portHud.ShowPending($"Walking over to {pending.Description}…");
    }

    // Walks the captain over to someone, then does what was asked once within speaking distance.
    private void WalkOverTo(CharacterId target, string description, Action act)
    {
        var name = PortHud.KnownName(_runner, target);
        if (_runner.IsIndoors(target))
        {
            _portHud.Say($"{name} is indoors, out of reach. Try later.");
            return;
        }

        _pending = new PendingAction(target, description, act, _runner.Campaign.Clock.Tick + 3 * SimulationClock.TicksPerHour);
        _portHud.Say("");
        CarryOutPending();
    }

    private void CarryOutPending()
    {
        if (_pending is not { } pending || _runner.Campaign.CaptainId is not { } captain)
        {
            _portHud.ShowPending(null);
            return;
        }

        if (pending.Target is not { } target)
        {
            CarryOutAtPlace(pending, captain);
            return;
        }

        var name = PortHud.KnownName(_runner, target);
        if (_runner.WhyCannotSpeak(target) is null)
        {
            _pending = null;
            _portHud.ShowPending(null);
            pending.Act();
            return;
        }

        if (!_runner.Campaign.Placements.TryGetValue(target, out var there) || _runner.IsIndoors(target)
            || _runner.Campaign.Clock.Tick > pending.GiveUpTick)
        {
            _pending = null;
            _portHud.ShowPending(null);
            _portHud.Say($"You lose sight of {name}.");
            return;
        }

        // Head for a free cell beside them, and re-plan if they have moved on (a docker with a crate).
        var tick = _runner.Campaign.Clock.Tick;
        var cell = there.CellAt(tick);
        var here = _runner.Campaign.Placements[captain];
        if (pending.Heading is { } heading && here.IsMoving && Math.Max(Math.Abs(heading.X - cell.X), Math.Abs(heading.Y - cell.Y)) <= 1)
        {
            _portHud.ShowPending($"Walking over to {pending.Description}…");
            return;
        }

        var location = _runner.Location(there.LocationId);
        var taken = _runner.Campaign.Placements.Where(p => p.Key != captain && p.Value.LocationId == there.LocationId)
            .Select(p => p.Value.CellAt(tick)).ToHashSet();
        var here0 = here.CellAt(tick);
        var beside = new[] { (0, 1), (1, 0), (-1, 0), (0, -1), (1, 1), (-1, 1), (1, -1), (-1, -1) }
            .Select(d => new GridPosition(cell.X + d.Item1, cell.Y + d.Item2))
            .Where(c => location.IsWalkable(c) && !taken.Contains(c))
            .OrderBy(c => Math.Abs(c.X - here0.X) + Math.Abs(c.Y - here0.Y));
        foreach (var next in beside)
        {
            if (_runner.MoveCharacter(captain, next).Succeeded)
            {
                break;
            }
        }

        pending.Heading = cell;
        _portHud.ShowPending($"Walking over to {pending.Description}…");
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (_runner is null || _departure.Playing || _arrival.Playing)
        {
            return;
        }

        if (_placingBuilding is not null && Placing(@event))
        {
            GetViewport().SetInputAsHandled();
            return;
        }

        if (@event is InputEventMouseButton { Pressed: true } click)
        {
            if (click.ButtonIndex == MouseButton.Left && _runner.Campaign.Port is not null && FigureUnder(click.Position) is null
                     && _runner.Campaign.CaptainId is { } walker && CellUnder(click.Position) is { } ground)
            {
                // In port, a click on the ground walks the captain there (right-click too, as before).
                _pending = null;
                _follow = true;
                _hud.ShowResult(_runner.MoveCharacter(walker, ground));
            }
            else if (click.ButtonIndex == MouseButton.Left)
            {
                _selected = FigureUnder(click.Position) ?? _selected;
            }
            else if (click.ButtonIndex == MouseButton.Right && _runner.Campaign.Port is not null && FigureUnder(click.Position) is { } person
                     && person != _runner.Campaign.CaptainId && _runner.Campaign.Characters[person].Membership == Membership.Local && _runner.PersonOf(person) is not null)
            {
                // In port, right-click on someone walks over and talks with them.
                _selected = person;
                _follow = true;
                _portHud.RequestTalk(person);
            }
            else if (click.ButtonIndex == MouseButton.Right && _runner.Campaign.Port is not null && _runner.Campaign.CaptainId is { } captain
                     && CellUnder(click.Position) is { } portCell)
            {
                // In port, right-click always walks the captain; it also cancels walking over to someone.
                _pending = null;
                _follow = true;
                _hud.ShowResult(_runner.MoveCharacter(captain, portCell));
            }
            else if (click.ButtonIndex == MouseButton.Right && _selected is { } id && CellUnder(click.Position) is { } cell)
            {
                _hud.ShowResult(_runner.MoveCharacter(id, cell));
            }
        }
        else if (@event is InputEventMouseMotion motion)
        {
            _hovered = FigureUnder(motion.Position);
        }
        else if (@event is InputEventKey { Pressed: true, Echo: false } key)
        {
            // With a menu open, only Esc counts: back a screen, or out.
            if (_gameMenu.IsOpen)
            {
                if (key.Keycode == Key.Escape)
                {
                    _gameMenu.Back();
                }

                return;
            }

            // Cmd+S / Cmd+L on macOS (Ctrl elsewhere), since F-keys need Fn on a MacBook.
            if (key.IsCommandOrControlPressed() && key.Keycode is Key.S or Key.L)
            {
                if (key.Keycode == Key.S) Save(); else Load();
                return;
            }

            // Ctrl+1..4 in debug builds: stage validation scene A..D (R3).
            if (key.CtrlPressed && OS.IsDebugBuild() && key.Keycode is >= Key.Key1 and <= Key.Key4)
            {
                StageScene(Stages[(int)key.Keycode - (int)Key.Key1].Id, profile: false);
                return;
            }

            switch (key.Keycode)
            {
                case Key.Space when _hud.EventShowing: break;
                case Key.Space when _hud.AlertShowing: CarryOn(); break;
                case Key.Space: SetSpeed(_speedIndex == 0 ? _lastRunningSpeed : 0); break;
                case Key.Key1: SetSpeed(0); break;
                case Key.Key2: SetSpeed(1); break;
                case Key.Key3: SetSpeed(2); break;
                case Key.Key4: SetSpeed(3); break;
                case Key.Key5: SetSpeed(4); break;
                case Key.Key6: SetSpeed(5); break;
                case Key.F5: Save(); break;
                case Key.F9: Load(); break;
                case Key.Tab: SelectNext(); break;
                case Key.F: _follow = true; break;
                case Key.F10:
                    // A frame-time capture of the view (R3 profiling).
                    StartProfile();
                    break;
                case Key.R when key.ShiftPressed && OS.IsDebugBuild():
                    _runner.DeveloperSetPortWeather(_runner.RainingInPort ? "weather.fair" : "weather.rain");
                    break;
                case Key.P: _hud.TogglePanel(PanelId.People); break;
                case Key.X: _hud.TogglePanel(PanelId.Expedition); break;
                case Key.B: ToggleBelow(); break;
                case Key.C: _hud.TogglePanel(PanelId.Cargo); break;
                case Key.H: _hud.TogglePanel(PanelId.Ship); break;
                case Key.L: _hud.TogglePanel(PanelId.Chronicle); break;
                case Key.M: _hud.TogglePanel(PanelId.Chart); break;
                case Key.Escape when _morningAsked && _hud.EventShowing && _runner.OfferedChoices().FirstOrDefault() is { } asIs:
                    // Esc leaves things as they are.
                    _hud.DeveloperChoose(asIs.Choice.Id);
                    break;
                case Key.Escape:
                    _profiler.Close();
                    // Back out one layer at a time: the open screen, then the card (§48), then the menu.
                    if (!_hud.ClosePanel())
                    {
                        if (_selected != _runner.Campaign.CaptainId || _pending is not null)
                        {
                            _selected = _runner.Campaign.CaptainId;
                            _pending = null;
                        }
                        else
                        {
                            OpenMenu();
                        }
                    }

                    break;
            }
        }
    }

    /// <summary>
    /// Stages one of the four validation scenes (R3): a new campaign on a fixed seed, run on to the hour,
    /// with the scene's weather, hands and stores, and the camera on it. Optionally profiles it.
    /// </summary>
    private void StageScene(string id, bool profile)
    {
        if (Stages.FirstOrDefault(s => s.Id == id) is not { } stage || _content.Port is not { } rules)
        {
            GD.PushWarning($"No validation scene '{id}'. Scenes: {string.Join(", ", Stages.Select(s => s.Id))}.");
            return;
        }

        StartCampaign(ExpeditionScenario.Create(_content, 1519UL), stage.Title);
        _runner.Advance(stage.Minutes);
        foreach (var person in stage.Hire.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (_runner.CharacterFor(person) is { } hand && _runner.Campaign.Placements.ContainsKey(hand.Id))
            {
                _runner.DeveloperHire(hand.Id);
            }
        }

        foreach (var lot in stage.Buy.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            _runner.Buy(int.Parse(lot, System.Globalization.CultureInfo.InvariantCulture));
        }

        if (_runner.DeveloperSetPortWeather("weather." + stage.Weather).Succeeded)
        {
            _portWet = (float)(_runner.PortWeather?.Rain ?? 0);
            _portFog = (float)(_runner.PortWeather?.Fog ?? 0);
            _portWind = (float)(_runner.PortWeather?.Wind ?? 0);
            _gloom = (float)(_runner.PortWeather?.Gloom ?? 0);
            _weatherShown = _runner.PortWeather?.Id;
        }

        _camera.Target = new Vector3(stage.Look.X, 0, stage.Look.Y);
        _camera.Size = stage.Zoom;
        _follow = false;
        SetSpeed(1);
        _stageShown = stage.Id;
        if (profile)
        {
            StartProfile();
        }
        else if (stage.Depart)
        {
            BeginDeparture();
        }
    }

    // A frame-time capture of what is in view, the camera drifting slowly round it.
    private void StartProfile()
    {
        _profileCentre = _camera.Target;
        _follow = false;
        _profiler.Start(_stageShown ?? "view");
    }

    // What is said when someone signs on: a hand stows a sea chest; a passenger's chest goes aboard with their own stores.
    private string Shaken(CharacterId id)
    {
        var name = _runner.Campaign.Characters[id].Name;
        if (!_runner.IsPassenger(id))
        {
            return $"{name} spits in a palm and shakes on it, and goes to stow a sea chest aboard the Garza.";
        }

        var with = _runner.Campaign.Passengers.Where(p => p != id && _runner.PersonOf(id)?.Seeking?.Together == _runner.Campaign.Characters[p].PersonId)
            .Select(p => _runner.Campaign.Characters[p].Name).FirstOrDefault();
        return $"{name} shakes on it{(with is null ? "" : $", and so does {with}")}. A chest goes aboard with {_content.Port!.PassengerDays} days of their own biscuit and water.";
    }

    // Sailing from port plays the departure first (R2e); the departure sails when it ends.
    private void BeginDeparture()
    {
        if (_content.Port is { } rules && _runner.Campaign.Port is { } port && _runner.HandsSignedOn < rules.MinimumCrew)
        {
            _portHud.Say($"The Garza needs at least {rules.MinimumCrew} hands to sail; {_runner.HandsSignedOn} are signed on.");
            return;
        }

        _hud.ClosePanel();
        _hud.Visible = false;
        _portHud.Visible = false;
        _selected = _runner.Campaign.CaptainId;
        SetSpeed(1);
        _departure.Play(_runner, new Vector3(_port.Berth.X, 0, 33.6f), _port.Berth);
    }

    // The test deck sails with a watch bill, as a ship from port does.
    private static SimulationRunner WithWatches(SimulationRunner runner)
    {
        runner.DrawUpWatchBill();
        return runner;
    }

    private void StartCampaign(SimulationRunner runner, string message)
    {
        _runner = runner;
        _tickFraction = 0;
        foreach (var figure in _figures.Values)
        {
            figure.QueueFree();
        }

        _figures.Clear();
        _pending = null;
        // The ship the crew are aboard: the Garza's own deck on the expedition, the plain deck for the test.
        var deckId = runner.Campaign.Placements.Values.Select(p => p.LocationId).FirstOrDefault(l => l != _content.Port?.Location && l != SimulationRunner.CampLocation)
            ?? (runner.Campaign.Port is not null || runner.Campaign.Camp is not null ? _content.Port?.ShipLocation : null) ?? TestDeckScenario.LocationId;
        var location = _content.Locations[deckId];
        _deck.Build(location);
        if (_content.Port is { } rules && !_portBuilt)
        {
            _port.Build(_content.Locations[rules.Location], _content.Tasks);
            _portSound.Build(_content.Locations[rules.Location]);
            _crowd.Build(_content.Locations[rules.Location], _port.HeightAt);
            _crowd.SetOutskirts(_port.Lanes, _port.Idlers);
            _harbour.Build();
            _ambient.Build(_content.Locations[rules.Location], rules.Ambient, _port.HeightAt);
            _portBuilt = true;
        }

        // Roll around the middle of the deck rather than its corner.
        var centre = new Vector3((location.MainWidth - 1) / 2f, 0, (location.Height - 2) / 2f);
        _shipCentre = centre;
        _ship.Position = centre;
        _shipContents.Position = -centre;
        _camera.Target = centre;
        ShowWorld();
        _follow = true;
        if (runner.Campaign.Port is not null && runner.Campaign.CaptainId is { } captain && runner.Campaign.Placements.TryGetValue(captain, out var start))
        {
            _camera.Target = new Vector3(start.Cell.X, 0, start.Cell.Y);
            // Close enough that people read as people (the owner's board), not as a crowd of pins.
            _camera.Size = 17f;
        }

        _crewSeen = runner.Campaign.Crew.Count();
        SyncFigures();

        _selected = runner.Campaign.CaptainId ?? runner.Campaign.Characters.Keys.Order().FirstOrDefault();
        _formatter = new ChronicleFormatter(runner.Campaign, _content);
        _chronicleSeen = runner.Campaign.Chronicle.Entries.Count;
        _endingShown = runner.Campaign.Voyage is { Outcome: not Expedition.Simulation.Voyage.VoyageOutcome.UnderWay };
        _reportShown = runner.Campaign.Camp?.Reported == true;
        _sink = 0;
        _hud.HideAlert();
        _hud.HideEnding();
        _hud.HideEvent();
        _hud.Bind(runner);
        _portHud.Bind(runner);
        if (runner.Campaign.Port is not null)
        {
            _hud.SetSpeedNames(PortSpeedNames, PortSpeedTips);
        }
        else
        {
            _hud.SetSpeedNames(VoyageSpeedNames, VoyageSpeedTips);
        }
        _hud.ShowStatus(message);
    }

    // The waterfront is drawn while in port, and the sea alone once she has sailed.
    private void ShowWorld()
    {
        var inPort = _runner.Campaign.Port is not null;
        _port.Visible = inPort;
        _portSound.ProcessMode = inPort ? ProcessModeEnum.Inherit : ProcessModeEnum.Disabled;
        foreach (var player in _portSound.GetChildren().OfType<AudioStreamPlayer>())
        {
            player.StreamPaused = !inPort;
        }
        _portFigures.Visible = inPort;
        var ashore = _runner.Campaign.Camp is not null;
        _camp.Visible = ashore;
        if (ashore)
        {
            var builtFor = $"{_runner.Campaign.Camp!.Site}:{_runner.Campaign.Seed}";
            if (_campBuilt != builtFor && _runner.TryLocation(SimulationRunner.CampLocation, out var beach))
            {
                _camp.Build(beach, _runner.CampSite?.Ground ?? "forest", _runner.Campaign.Seed);
                _campBuilt = builtFor;
            }

            // The beach faces the anchorage: turned so the sea is towards the camera and the forest behind,
            // the camp's middle abreast of her, its water's edge some way in.
            _camp.RotationDegrees = new Vector3(0, 180, 0);
            _camp.Position = _shipCentre + new Vector3(_camp.Centre.X, 0, -CampOffshore);
            _camera.Target = _camp.ToGlobal(_camp.Centre);
            _camera.Size = 22f;
            _follow = false;
            return;
        }

        if (!inPort)
        {
            _ship.RotationDegrees = Vector3.Zero;
            _ship.Position = _shipCentre;
            _camera.Target = _shipCentre;
            _follow = false;
        }
    }

    // The rim round people the captain could sign on, from what he knows (not from the truth): brass
    // for someone who has said they want a berth and is still free; a pale blue for someone he has
    // heard of but not yet spoken to, worth finding out. Crew, strangers and the gone have none.
    private Color RecruitRim(CharacterId id)
    {
        if (_runner.Campaign.Port is not { } port || port.Hired.Contains(id) || port.Gone.Contains(id) || id == _runner.Campaign.CaptainId)
        {
            return Colors.Transparent;
        }

        var person = _runner.Campaign.Characters[id].PersonId is { } pid ? _content.Port?.People.FirstOrDefault(p => p.Id == pid) : null;
        if (port.TalkedTo.Contains(id))
        {
            return person?.Seeking is not null ? Ui.Brass with { A = 0.95f } : Colors.Transparent;
        }

        return _runner.LeadsAbout(id).Any() ? Ui.Uncertain with { A = 0.8f } : Colors.Transparent;
    }

    // A figure for everyone placed somewhere, drawn where they are: on the waterfront or aboard. Someone
    // hired moves from the quay to the Garza's deck; someone who left the port is no longer drawn.
    private void SyncFigures()
    {
        foreach (var id in _figures.Keys.Where(id => !_runner.Campaign.Placements.ContainsKey(id)).ToList())
        {
            _figures[id].QueueFree();
            _figures.Remove(id);
        }

        foreach (var (id, placement) in _runner.Campaign.Placements.OrderBy(p => p.Key))
        {
            if (!_figures.TryGetValue(id, out var figure))
            {
                var character = _runner.Campaign.Characters[id];
                var officer = id == _runner.Campaign.CaptainId || character.StatusId is "status.officer" or "status.gentleman";
                // The captain is no person of the port, but has a model of his own (Assets/Characters/person.captain).
                figure = CrewFigure.Create(character.Appearance, _content.Appearance, officer,
                    character.PersonId ?? (id == _runner.Campaign.CaptainId ? "person.captain" : null));
                _figures[id] = figure;
            }

            var parent = placement.LocationId == _content.Port?.Location ? _portFigures
                : placement.LocationId == SimulationRunner.CampLocation ? _campFigures : _shipContents;
            if (figure.GetParent() != parent)
            {
                figure.GetParent()?.RemoveChild(figure);
                parent.AddChild(figure);
            }
        }
    }


    // How much sail shows: hove to, nearly everything is furled; pressing on, the topsails stay up longer.
    private float SailSetting(Expedition.Simulation.Voyage.VoyageState? voyage) => voyage?.SailPlan switch
    {
        Expedition.Simulation.Voyage.SailPlan.HoveTo => 3.2f,
        Expedition.Simulation.Voyage.SailPlan.PressOn => Mathf.Max(0.2f, _seaState - 0.9f),
        _ => _seaState,
    };

    // A meeting on the coast stops the clock as an event does (R8): a people at the camp, a theft, a ship's boat.
    private void CheckMeeting()
    {
        if (_runner.Campaign.World?.Meeting is null || _hud.EventShowing || _hud.EndingShowing || _runner.DescribeMeeting() is not { } description)
        {
            return;
        }

        SetSpeed(0);
        _hud.HideAlert();
        var choices = _runner.MeetingChoices().Select(c => (c.Id, c.Text, c.Available, c.Note)).ToList();
        _hud.ShowEvent(description.Title, description.Text, choices);
        if (_developerChoice is { } developerChoice)
        {
            _developerChoice = null;
            _hud.DeveloperChoose(developerChoice);
        }
    }

    // An event acted out on deck (docs/VOYAGE_PROPOSAL.md §2): where each person in it goes and how they
    // stand there, whether they are off the deck (aloft, in the water), which way they face, and where they
    // set out from. Presentation only; cleared when the event closes.
    private readonly Dictionary<CharacterId, (Vector3 From, Vector3 To, Pose Pose, bool Afloat, Vector2? Face)> _stage = [];
    private double _stageStarted;
    private bool _morningAsked;
    private const float StageWalkSeconds = 1.8f;

    private float? _stageZoomFrom;

    // Hands going aloft: where each started up the shrouds from, and when (VOYAGE_PROPOSAL §3).
    private readonly Dictionary<CharacterId, (Vector3 From, double Since)> _climbing = [];
    private const float ClimbSeconds = 3f;

    private void ClearStage()
    {
        _stage.Clear();
        if (_stageZoomFrom is { } size)
        {
            _camera.Size = size;
            _stageZoomFrom = null;
        }
    }

    private bool StageEvent(Expedition.Simulation.Events.EventDefinition definition, Expedition.Simulation.Events.PendingEvent pending)
    {
        ClearStage();
        if (definition.Stage == "card" || _runner.Campaign.Camp is not null || _runner.Campaign.Voyage is null
            || pending.Subject is not { } subject || !_figures.TryGetValue(subject, out var subjectFigure)
            || _runner.Campaign.CaptainId is not { } captainId || !_figures.TryGetValue(captainId, out var captainFigure))
        {
            return false;
        }

        // Where someone is by the simulation, not as drawn (the figures may not be placed yet).
        Vector3 Where(CharacterId id) => _runner.Campaign.Placements.TryGetValue(id, out var placed)
            && placed.CellAt(_runner.Campaign.Clock.Tick) is var cell ? _deck.Place(cell.X, cell.Y) : _figures[id].Position;

        // The stern is aft (larger Z): someone come to the captain stands just forward of them, facing aft.
        var captain = Where(captainId);
        Vector3 Deck(Vector3 p) => p with { Y = _deck.HeightAt(p.X, p.Z) };
        var toCaptain = new Vector2(0, 1);
        var from = Where(subject);
        switch (definition.Stage)
        {
            case "face":
                var mid = Deck(captain + new Vector3(0, 0, -3.5f));
                _stage[subject] = (from, Deck(mid + new Vector3(-0.65f, 0, 0)), Pose.Talking, false, new Vector2(1, 0));
                if (pending.Other is { } other && _figures.TryGetValue(other, out var otherFigure))
                {
                    _stage[other] = (Where(other), Deck(mid + new Vector3(0.65f, 0, 0)), Pose.Talking, false, new Vector2(-1, 0));
                }

                break;
            case "aloft":
                _stage[subject] = (from, _deck.InMainShrouds(3.2f), Pose.Roping, true, new Vector2(-1, 0));
                break;
            case "overboard":
                // In the foam astern, off the quarter: there at once, as the sea took them.
                var sea = new Vector3(_deck.CentreX + _deck.HalfBeam + 1.2f, SeaAndSky.WaterLevel - 1.25f, _deck.Length.Stern - 0.5f);
                _stage[subject] = (sea, sea, Pose.Waving, true, new Vector2(0, -1));
                // Close in on the head in the foam; the view goes back when it is over.
                _stageZoomFrom = _camera.Size;
                _camera.Size = Mathf.Min(_camera.Size, 9f);
                break;
            case "lying":
                _stage[subject] = (from, from, Pose.Lying, false, null);
                break;
            case "mast":
                _stage[subject] = (from, Deck(_deck.MainmastFoot + new Vector3(0.8f, 0, 0.7f)), Pose.Standing, false, toCaptain);
                break;
            default:
                _stage[subject] = (from, Deck(captain + new Vector3(0, 0, -1.2f)), Pose.Talking, false, toCaptain);
                if (pending.Other is { } beside && _figures.TryGetValue(beside, out var besideFigure))
                {
                    _stage[beside] = (Where(beside), Deck(captain + new Vector3(0.95f, 0, -1.5f)), Pose.Standing, false, toCaptain);
                }

                break;
        }

        _stageStarted = _elapsed;
        var centre = Vector3.Zero;
        foreach (var part in _stage.Values)
        {
            centre += part.To;
        }

        _selected = subject;
        _follow = false;
        // Look a little past them, so they stand in the upper half of the screen, above the strip.
        var forward = new Vector3(-_camera.Basis.Z.X, 0, -_camera.Basis.Z.Z).Normalized();
        _camera.Target = centre / _stage.Count - forward * _camera.Size * 0.28f;
        return true;
    }

    // An event stops the clock until the captain decides.
    private void CheckEvent()
    {
        if (_runner.Campaign.PendingEvent is null || _hud.EventShowing)
        {
            return;
        }

        if (_runner.DescribePendingEvent() is not { } description)
        {
            return;
        }

        SetSpeed(0);
        _hud.HideAlert();
        var choices = _runner.OfferedChoices().Select(offered =>
        {
            var text = EventText.Fill(offered.Choice.Text, _runner.Campaign, _runner.Campaign.PendingEvent!);
            var note = !offered.Available ? $"needs {offered.Choice.RequiresAmount} {_content.Items[offered.Choice.RequiresItem!].Name}"
                : offered.Chance is { } chance ? SimulationRunner.ChanceInWords(chance) : null;
            return (offered.Choice.Id, text, offered.Available, note);
        }).ToList();
        var definition = _content.Events[_runner.Campaign.PendingEvent!.DefinitionId];
        _morningAsked = definition.Trigger.Morning;
        // Acted out on deck (2a): whoever it is about goes where it happens, and the camera finds them.
        var staged = StageEvent(definition, _runner.Campaign.PendingEvent!);
        _hud.ShowEvent(description.Title, description.Text, choices, strip: staged || _morningAsked, escFirst: _morningAsked);
        if (_developerChoice is { } developerChoice)
        {
            _developerChoice = null;
            _hud.DeveloperChoose(developerChoice);
        }
    }

    // Danger stops the clock so the player can act: a storm breaking, the bilge rising, someone hurt.
    private void CheckAlerts()
    {
        // Each danger becomes an alert with its severity, cause and who it concerns (UI_UX §17); those in
        // the categories the player chose stop the clock (§18).
        var entries = _runner.Campaign.Chronicle.Entries;
        var pausing = new List<string>();
        for (; _chronicleSeen < entries.Count; _chronicleSeen++)
        {
            var entry = entries[_chronicleSeen];
            if (entry.Kind == ChronicleEntryKind.SeasonJudged)
            {
                SetSpeed(0);
                ShowSeasonJudged(entry);
            }

            if (entry.Kind == ChronicleEntryKind.CharterJudged)
            {
                SetSpeed(0);
                ShowCharterJudged(entry);
            }

            if (entry.Kind == ChronicleEntryKind.CampFirstDays && !_reportShown)
            {
                _reportShown = true;
                SetSpeed(0);
                ShowFirstDays();
            }

            if (entry.Kind == ChronicleEntryKind.RiggingCarriedAway)
            {
                if (entry.Get(ChronicleParameters.To) == "yard")
                {
                    _shipSound.YardSprung();
                }
                else
                {
                    _shipSound.LineParted();
                }
            }

            (Severity Severity, AutoPause Category, string Title)? alert = entry.Kind switch
            {
                ChronicleEntryKind.WeatherChanged when entry.Get(ChronicleParameters.To) is "weather.storm" => (Severity.Critical, AutoPause.Weather, "A storm breaks"),
                ChronicleEntryKind.WeatherChanged when entry.Get(ChronicleParameters.To) is "weather.gale" => (Severity.Urgent, AutoPause.Weather, "A gale is blowing"),
                ChronicleEntryKind.HullStruck => (Severity.Urgent, AutoPause.ShipDamage, "The hull is struck"),
                ChronicleEntryKind.ClaimTested when int.Parse(entry.Get(ChronicleParameters.Level) ?? "0", System.Globalization.CultureInfo.InvariantCulture) < int.Parse(entry.Get(ChronicleParameters.From) ?? "0", System.Globalization.CultureInfo.InvariantCulture)
                    => (Severity.Attention, AutoPause.Events, $"{NameOf(entry)} is not what they claimed"),
                ChronicleEntryKind.ClaimTested => (Severity.Positive, AutoPause.Events, $"{NameOf(entry)} is better than they said"),
                ChronicleEntryKind.RiggingCarriedAway when entry.Get(ChronicleParameters.To) is "yard" => (Severity.Urgent, AutoPause.ShipDamage, "The topsail yard is sprung"),
                ChronicleEntryKind.RiggingCarriedAway => (Severity.Attention, AutoPause.ShipDamage, "A line has parted aloft"),
                ChronicleEntryKind.BilgeAlarm => (Severity.Critical, AutoPause.ShipDamage, "The bilge is rising"),
                ChronicleEntryKind.Injury => (Severity.Urgent, AutoPause.InjuryAndDeath, "Someone is hurt"),
                ChronicleEntryKind.SurvivalStateChanged when entry.Get(ChronicleParameters.To) is "Dead" => (Severity.Critical, AutoPause.InjuryAndDeath, "A death aboard"),
                ChronicleEntryKind.SurvivalStateChanged when entry.Get(ChronicleParameters.To) is "Incapacitated" => (Severity.Critical, AutoPause.InjuryAndDeath, "Someone has collapsed"),
                ChronicleEntryKind.SupplyShortage => (Severity.Critical, AutoPause.Shortage, $"Out of {entry.Get(ChronicleParameters.Need)}"),
                ChronicleEntryKind.CoastNear => (Severity.Attention, AutoPause.Landfall, "The coast is near"),
                ChronicleEntryKind.LandSighted => (Severity.Positive, AutoPause.Landfall, "Land!"),
                ChronicleEntryKind.LandmarkSighted => (Severity.Attention, AutoPause.Landfall, "A mark on the coast"),
                ChronicleEntryKind.NotTheDestination => (Severity.Urgent, AutoPause.Landfall, "This is not Punta Ceniza"),
                ChronicleEntryKind.StruckTheCoast => (Severity.Critical, AutoPause.ShipDamage, "She has struck"),
                ChronicleEntryKind.StormWarning => (Severity.Urgent, AutoPause.Weather, "Heavy weather coming"),
                ChronicleEntryKind.PassedAstern => (Severity.Information, AutoPause.Weather, "It passed astern"),
                ChronicleEntryKind.LeakSprung => (Severity.Urgent, AutoPause.ShipDamage, "A leak sprung"),
                ChronicleEntryKind.LeakReopened => (Severity.Urgent, AutoPause.ShipDamage, "A plug has burst"),
                ChronicleEntryKind.CargoShifted => (Severity.Attention, AutoPause.ShipDamage, "Cargo shifted"),
                ChronicleEntryKind.StoresWetted => (Severity.Attention, AutoPause.ShipDamage, "Stores wetted"),
                ChronicleEntryKind.AllHands when entry.Get(ChronicleParameters.To) == "turnedOut" => (Severity.Urgent, AutoPause.ShipDamage, "The watch below turned out"),
                ChronicleEntryKind.IslandSighted => (Severity.Positive, AutoPause.Landfall, "Land! The island"),
                ChronicleEntryKind.Anchored => (Severity.Positive, AutoPause.Landfall, "At anchor"),
                ChronicleEntryKind.IslandNotFound => (Severity.Attention, AutoPause.Landfall, "No island there"),
                ChronicleEntryKind.CaptainCalled => (Severity.Attention, AutoPause.Called, entry.Get(ChronicleParameters.Reason) switch
                {
                    Expedition.Simulation.Voyage.StandingOrderReasons.WakeStores => "Called: the stores run low",
                    Expedition.Simulation.Voyage.StandingOrderReasons.WakeBilge => "Called: the bilge",
                    Expedition.Simulation.Voyage.StandingOrderReasons.WakeDoubt => "Called: the reckoning",
                    Expedition.Simulation.Voyage.StandingOrderReasons.WakeNoon => "Called: noon",
                    _ => "Called: the wind has shifted",
                }),
                ChronicleEntryKind.FellIll => (Severity.Attention, AutoPause.InjuryAndDeath, $"{NameOf(entry)} has fallen ill"),
                ChronicleEntryKind.SicknessSpreads => (Severity.Urgent, AutoPause.InjuryAndDeath, "Sickness spreads"),
                ChronicleEntryKind.CargoInjury => (Severity.Urgent, AutoPause.InjuryAndDeath, "Caught by the cargo"),
                ChronicleEntryKind.GrievanceRose when entry.Get(ChronicleParameters.To) == "Refusal" => (Severity.Critical, AutoPause.Events, "Work refused"),
                ChronicleEntryKind.GrievanceRose => (Severity.Attention, AutoPause.Crew, $"{NameOf(entry)} is aggrieved"),
                ChronicleEntryKind.FactionFormed => (Severity.Urgent, AutoPause.Crew, "A party forms"),
                ChronicleEntryKind.PromiseBroken => (Severity.Urgent, AutoPause.Crew, "A promise broken"),
                ChronicleEntryKind.SkillImproved => (Severity.Positive, AutoPause.Crew, $"{NameOf(entry)} has learned"),
                ChronicleEntryKind.StoresReported => (entry.Get(ChronicleParameters.Reason) is { } counted && (counted.Contains("down with") || counted.Contains("over the side") || counted.Contains("poured away"))
                    ? Severity.Attention : Severity.Positive, AutoPause.Crew, "The stores counted"),
                ChronicleEntryKind.PassageBeat => (entry.Get(ChronicleParameters.Reason) is "alone" ? Severity.Information : Severity.Attention, AutoPause.Landfall,
                    entry.Get(ChronicleParameters.Reason) switch
                    {
                        "headland" => "La Bocana astern",
                        "alone" => entry.Get(ChronicleParameters.To) == "convoy" ? "The convoy parts company" : "Alone on the sea",
                        "weed" => "Weed in the water",
                        "birds" => "Land birds",
                        "water" => "The water has changed",
                        "smell" => "The smell of land",
                        _ => "Talk at supper",
                    }),
                ChronicleEntryKind.Confided when entry.Get(ChronicleParameters.To) == SimulationRunner.ThreadSea => (Severity.Information, AutoPause.Crew, $"{NameOf(entry)}, of an evening"),
                ChronicleEntryKind.Sounding when entry.Get(ChronicleParameters.Level) != "none"
                    && !_runner.Campaign.Chronicle.Entries.Take(_chronicleSeen).Any(e => e.Kind == ChronicleEntryKind.Sounding && e.Get(ChronicleParameters.Level) != "none")
                    => (Severity.Attention, AutoPause.Landfall, "Bottom found"),
                _ => null,
            };
            if (alert is not { } found)
            {
                continue;
            }

            CharacterId? who = entry.Characters.Count > 0 ? entry.Characters[0] : null;
            _hud.PushAlert(found.Severity, found.Title, _formatter.Format(entry), who, new SimulationClock(entry.Tick).ToString());
            if (!_hud.Pauses(found.Category) && entry.Kind is ChronicleEntryKind.Confided or ChronicleEntryKind.StoresReported or ChronicleEntryKind.SkillImproved
                    or ChronicleEntryKind.PassageBeat)
            {
                SlowForMoment();
            }

            // The passage's acts (VOYAGE_PROPOSAL §4): each opened by its first beat.
            if (entry.Kind == ChronicleEntryKind.PassageBeat && entry.Get(ChronicleParameters.Level) is "1" or "2" or "3")
            {
                var act = entry.Get(ChronicleParameters.Level);
                _passage.ShowAct(act switch { "1" => "I", "2" => "II", _ => "III" },
                    act switch { "1" => "Clearing the land", "2" => "The middle passage", _ => "The coast" });
            }

            // Calling at an island: the boat goes in, told as a scene while the clock waits.
            if (entry.Kind == ChronicleEntryKind.Anchored && _runner.AnchoredAt is { } island && !_passage.Playing)
            {
                SetSpeed(0);
                _passage.PlayScene(island.Name, IslandScene(island));
            }
            if (_hud.Pauses(found.Category))
            {
                pausing.Add($"{Ui.IconOf(found.Severity)} {found.Title}");
            }
        }

        if (pausing.Count > 0 && _speedIndex > 0)
        {
            SetSpeed(0);
            _hud.ShowAlert("Paused for: " + string.Join(" · ", pausing.Distinct().TakeLast(3)));
        }

        if (!_endingShown && _runner.Campaign.Voyage is { Outcome: not Expedition.Simulation.Voyage.VoyageOutcome.UnderWay } ship)
        {
            _endingShown = true;
            SetSpeed(0);
            _hud.HideAlert();
            ShowEnding(ship);
        }
    }

    // The island called at, as a scene: the anchor, the boat, the water, and whoever lives there.
    private List<string> IslandScene(Expedition.Simulation.Voyage.Island island)
    {
        var ship = _runner.Campaign.Voyage?.ShipName ?? "the ship";
        var crew = _runner.Campaign.Crew.Where(c => c.CanWork && c.Id != _runner.Campaign.CaptainId).OrderByDescending(c => c.Skills.Get("skill.seamanship")).ToList();
        var cox = crew.FirstOrDefault()?.Name ?? "the boatswain";
        var lines = new List<string>
        {
            $"{char.ToUpperInvariant(ship[0]) + ship[1..]} comes to anchor off {island.Name}. {island.Looks}",
            $"The boat goes in with the empty casks, {cox} at the steering oar." + (island.Spring >= 0.6
                ? " There is a stream over the sand, and the casks are filled where it runs clear."
                : island.Spring > 0 ? " The water is a seep under the rocks, slow to fill a cask." : " There is no water to be found."),
        };
        if (island.Forage >= 0.5)
        {
            lines.Add("The watering party come back with green coconuts, birds' eggs and a turtle, and the whole ship eats.");
        }

        if (island.Settled || island.Sells.Count > 0)
        {
            lines.Add("People come down to the water to look at the strangers, and then to trade.");
        }

        return lines;
    }

    private void ShowEnding(Expedition.Simulation.Voyage.VoyageState ship)
    {
        var crew = _runner.Campaign.Crew.ToList();
        var alive = crew.Count(c => c.SurvivalState is SurvivalState.Alive or SurvivalState.Incapacitated);
        var dead = crew.Where(c => c.SurvivalState is SurvivalState.Dead or SurvivalState.Missing)
            .Select(c => c.SurvivalState == SurvivalState.Missing ? $"{c.Name} (lost at sea)" : c.Name).ToList();
        var days = _runner.Campaign.Clock.Tick / (double)SimulationClock.TicksPerDay;
        var (food, water) = _runner.SupplyForecast();
        var losses = dead.Count == 0 ? "Every soul aboard is still alive." : $"Lost on the way: {string.Join(", ", dead)}.";
        if (ship.Outcome == Expedition.Simulation.Voyage.VoyageOutcome.Arrived)
        {
            var wrongMarks = _runner.Campaign.Chronicle.Entries.Count(e => e.Kind == ChronicleEntryKind.NotTheDestination);
            _hud.ShowEnding("Punta Ceniza", $"After {days:0.#} days at sea, {ship.ShipName} comes to anchor under Punta Ceniza: the ruin on the headland, the lagoon behind." +
                (wrongMarks > 0 ? $" It took {wrongMarks + 1} tries to know it." : "") + "\n\n" +
                $"{losses} {alive} of {crew.Count} come to the coast, with water for about {water:0} days and food for about {food:0}. " +
                $"The hull stands at {ship.Hull:0}% and the rigging at {ship.Rigging:0}%.\n\n" +
                "The factory on the headland is black against the sky. Everything she carries is still aboard her; the boat must land it.",
                _runner.CanGoAshore ? "Go ashore" : null, _runner.CanGoAshore ? GoAshore : null);
        }
        else if (ship.Outcome == Expedition.Simulation.Voyage.VoyageOutcome.AllHandsLost)
        {
            _hud.ShowEnding("All hands lost", $"On day {Math.Floor(days) + 1:0}, {ship.ReckonedRemaining:0} leagues short of {ship.Destination}, the last of " +
                $"{ship.ShipName}'s company is gone. She drifts on, empty.\n\n{losses}\n\n" +
                "Keep the water and food coming, rest the exhausted before they collapse, and think twice about the choices that cost lives.");
        }
        else if (_runner.Campaign.Wreck is { } wreck)
        {
            ShowWreck(ship, wreck, days);
        }
        else
        {
            var boat = dead.Count == 0 ? $"All {alive} got into the ship's boat as she went." : $"{losses} The {alive} left alive got into the ship's boat as she went.";
            _hud.ShowEnding("Foundered", $"On day {Math.Floor(days) + 1:0}, {ship.ReckonedRemaining:0} leagues short of {ship.Destination}, {ship.ShipName} filled faster " +
                $"than her crew could pump and went down.\n\n{boat} What becomes of them is a story for a later version.\n\n" +
                "Watch the bilge, keep hands on the pumps in heavy weather, and patch the hull while there is oakum and plank to do it.");
        }
    }

    // The wreck, as it went: how, where they came ashore, who was lost and how, what the boat saved and
    // what is left in the wreck (VOYAGE_EXPERIENCE §39).
    private void ShowWreck(Expedition.Simulation.Voyage.VoyageState ship, Expedition.Simulation.Voyage.WreckState wreck, double days)
    {
        string Names(IEnumerable<CharacterId> ids) => string.Join(", ", ids.Select(id => _runner.Campaign.Characters[id]).Select(c =>
            c.SurvivalState == SurvivalState.Missing ? $"{c.Name} (never seen again)" : c.Name));
        string Stores(IReadOnlyDictionary<string, int> stores) => stores.Count == 0 ? "nothing"
            : string.Join(", ", stores.OrderByDescending(p => p.Value).Take(6).Select(p => $"{p.Value} {(_content.Items.TryGetValue(p.Key, out var item) ? item.Name.ToLowerInvariant() : p.Key)}"));
        var how = wreck.Cause == "struck"
            ? $"On day {Math.Floor(days) + 1:0}, {ship.ShipName} struck unseen and broke up on the coast at {wreck.AshoreName}." +
              (wreck.BoatLaunched ? " The boat was got away and brought them in through the surf." : " The boat was stove; they reached the shore as they could, on spars and casks.")
            : $"{Capital(ship.ShipName)} filled faster than her crew could pump and went down. The boat ran {wreck.Leagues:0} leagues in {wreck.DaysInBoat:0.#} days " +
              $"and came ashore at {wreck.AshoreName}.";
        var survivors = wreck.Survivors.Where(id => _runner.Campaign.Characters[id].SurvivalState is SurvivalState.Alive or SurvivalState.Incapacitated).ToList();
        _hud.ShowEnding("Shipwreck", how + "\n\n" +
            $"Ashore: {Names(survivors)}.\n" +
            (wreck.Lost.Count > 0 ? $"Lost: {Names(wreck.Lost)}.\n" : "Not a soul was lost.\n") +
            $"Got into the boat: {Stores(wreck.Saved)}." + (wreck.Drunk > 0 ? $" Of the water and wine, {wreck.Drunk} measures drunk on the way." : "") + "\n" +
            (wreck.Remains.Count > 0 ? $"Still in the wreck, to be got at: {Stores(wreck.Remains)}.\n" : "Everything else went down with her.\n") +
            "\nThey come ashore as they were: bruised, half drowned, worn out, their quarrels and loyalties with them.",
            _runner.CanGoAshore ? "Make camp" : null, _runner.CanGoAshore ? GoAshore : null);
    }

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    // Ashore (R6): the survivors land, the beach is shown, and the captain is told what is known of the place
    // and what is only guessed (SETTLEMENT §3).
    private void GoAshore()
    {
        var result = _runner.GoAshore();
        if (!result.Succeeded)
        {
            _hud.ShowStatus(result.Reason);
            return;
        }

        SyncFigures();
        ShowWorld();
        _hud.SetSpeedNames(PortSpeedNames, PortSpeedTips);
        PlayArrival();
    }

    // The arrival: time stands still and the interface steps aside while the boat goes in.
    private void PlayArrival()
    {
        _hud.ClosePanel();
        _hud.Visible = false;
        _speedBeforeArrival = Math.Max(1, _speedIndex);
        SetSpeed(0);
        _arrivalOrder.Clear();
        _arrivalOrder.AddRange(_runner.Campaign.Crew.OrderBy(c => c.Id != _runner.Campaign.CaptainId).Select(c => c.Id));
        _selected = null;
        _camp.BoatComing = 0;
        _camera.Target = _camp.ToGlobal(_camp.BoatHome + new Vector3(-3f, 0, -21f));
        _camera.Size = 26f;
        _arrival.Play(_runner);
    }

    private readonly List<CharacterId> _arrivalOrder = [];

    // The arrival's camera: wide on the anchorage, after the boat through the surf, close on the beach, then up over the ground.
    private void ArrivalCamera(float delta)
    {
        _follow = false;
        var progress = _arrival.Progress;
        _camp.BoatComing = _arrival.Kind switch { "anchor" => 0f, "boat" => progress * 0.97f, _ => 1f };
        var boat = _camp.BoatHome + new Vector3(-3f, 0, -21f).Lerp(Vector3.Zero, _camp.BoatComing.Value * _camp.BoatComing.Value * (3 - 2 * _camp.BoatComing.Value));
        var (target, size) = _arrival.Kind switch
        {
            "anchor" => (boat + new Vector3(0, 0, 4f * progress), 26f - 4f * progress),
            "boat" => (boat, 16f),
            "beach" => (_camp.BoatHome + new Vector3(0, 0, 1.5f), 10f),
            "voice" => (_camp.BoatHome + new Vector3(0, 0, 2f), 12f),
            _ => (_camp.Centre, 20f),
        };
        _camera.Target = _camera.Target.Lerp(_camp.ToGlobal(target), Mathf.Clamp(delta * 1.4f, 0, 1));
        _camera.Size = Mathf.Lerp(_camera.Size, size, Mathf.Clamp(delta * 1.1f, 0, 1));
    }

    // After the arrival: what the site offers, and the first three days' work.
    private void ShowLanded()
    {
        var site = _runner.CampSite;
        var bought = _runner.PreparationReport();
        _hud.ShowEnding($"Landfall at {site?.Name ?? "the shore"}", CampLines(_runner.CampAssessment()) +
            (bought.Count == 0 ? "" : "\n\nWhat La Bocana bought you:\n" + string.Join("\n", bought.OrderByDescending(l => l.Good).Select(l => $"{(l.Good ? "+" : "−")} {l.Topic}: {l.Text}"))) +
            "\n\nThe first three days are for water, shelter, fire and the stores. Rank what matters most in the Camp screen (H).",
            "Carry on", () => _hud.OpenPanel(PanelId.Ship));
    }

    // The assessment's lines for a card: what is only guessed is marked so.
    private static string CampLines(IEnumerable<(string Topic, string Text, bool Known)> lines) =>
        string.Join("\n", lines.Select(l => $"{l.Topic}: {l.Text}" + (l.Known ? "" : "  (not yet seen for certain)")));

    // After 90 days ashore, the first season judged (R7).
    private void ShowSeasonJudged(ChronicleEntry entry)
    {
        if (_runner.Campaign.Camp is not { } camp || _content.Shore?.Settlement is not { } rules)
        {
            return;
        }

        var survived = entry.Get(ChronicleParameters.Outcome) == "survived";
        var alive = _runner.Campaign.Crew.Count(c => c.SurvivalState is SurvivalState.Alive or SurvivalState.Incapacitated);
        var built = camp.Buildings.Select(b => rules.Building(b.Building)?.Name.ToLowerInvariant()).OfType<string>().ToList();
        var harvests = _runner.Campaign.Chronicle.Entries.Where(e => e.Kind == ChronicleEntryKind.Harvested).Sum(e => int.TryParse(e.Get(ChronicleParameters.Level), out var n) ? n : 0);
        var failed = _runner.Campaign.Chronicle.Entries.Count(e => e.Kind == ChronicleEntryKind.CropFailed);
        _hud.ShowEnding(survived ? "The first season survived" : "The first season gone hard",
            $"Ninety days ashore at {_runner.CampSite?.Name}. {alive} of the {camp.LandedCount} who landed are alive.\n\n" +
            $"Built: {(built.Count == 0 ? "nothing that lasts" : string.Join(", ", built))}. The camp is {_runner.CampStage()}.\n" +
            $"The garden: {harvests} measures brought in; {failed} beds lost.\n\n" +
            (survived ? "They are dry, fed and watered, and the place has begun to look lived in. The coast's people have surely been watching."
                : $"Still wanting: {entry.Get(ChronicleParameters.Reason)}. The camp goes on, but the charter's patience is not endless."),
            "Carry on", () => { });
    }

    // At day 180 the relief ship, and the Company's judgement on the charter (R8).
    private void ShowCharterJudged(ChronicleEntry entry)
    {
        if (_runner.Campaign.Camp is not { } camp || _runner.Region is not { } region || _runner.Campaign.World is not { } world)
        {
            return;
        }

        var outcome = entry.Get(ChronicleParameters.Outcome);
        var alive = _runner.Campaign.Crew.Count(c => c.SurvivalState is SurvivalState.Alive or SurvivalState.Incapacitated);
        // Gaspar Lezo joined the camp after the landing: he meets her, but was not one of those who landed.
        var joined = world.Survivor == 3 && _runner.Campaign.Crew.Any(c => c.Name == "Gaspar Lezo" && c.SurvivalState is SurvivalState.Alive or SurvivalState.Incapacitated) ? 1 : 0;
        var lost = camp.LandedCount - (alive - joined);
        var peoples = region.Communities.Select(c => $"{c.Name}: {_runner.Stance(c.Id)}" + (world.Communities.GetValueOrDefault(c.Id) is { Met: true } state ? $", {SimulationRunner.TrustWords(state.Trust)}" : "")).ToList();
        var lacking = entry.Get(ChronicleParameters.Reason);
        _hud.ShowEnding(outcome switch { "kept" => "The relief ship: the charter kept", "in part" => "The relief ship: the charter kept in part", _ => "The relief ship: the charter revoked" },
            $"A hundred and eighty days ashore at {_runner.CampSite?.Name}, and a Company ship in the offing. {alive - joined} of the {camp.LandedCount} who landed meet her" + (joined > 0 ? ", and Gaspar Lezo with them" : "") + (lost > 0 ? $"; {lost} are not here to." : ".") + "\n\n" +
            $"{entry.Get(ChronicleParameters.Level)} logs of embrawood go aboard. The camp is {_runner.CampStage()}, with {camp.Buildings.Count} buildings standing{(camp.Work(Expedition.Simulation.Shore.CampWorks.Palisade) >= 1 ? " inside a palisade" : "")}.\n" +
            $"Learned of the coast: {world.Learned.Count} things." + (world.Survivor == 3 ? " Gaspar Lezo, the garrison's last man, is with the camp." : "") + "\n" +
            $"The peoples: {string.Join("; ", peoples)}.\n\n" +
            string.Concat(_runner.Campaign.Chronicle.Entries
                .Where(e => e.Kind == ChronicleEntryKind.Confided && e.Get(ChronicleParameters.To) == SimulationRunner.ThreadRelief)
                .Select(e => e.Get(ChronicleParameters.Reason) + "\n")) + "\n" +
            outcome switch
            {
                "kept" => "The master reads the charter's terms against what he sees and signs them off. The factory stands again, and the Company will send more.",
                "in part" => $"Wanting: {lacking}. The master will report it so; the Company will send again, but on harder terms.",
                _ => world.PeaceBroken || world.LogsSold > 0
                    ? "The trade peace is broken, or the wood sold to interlopers: the master has his orders, and the charter is void."
                    : $"Wanting: {lacking}. The charter is void; the master offers passage home to those who want it.",
            },
            "Carry on", () => { });
    }

    // After 72 hours ashore, what the first days came to.
    private void ShowFirstDays()
    {
        if (_runner.Campaign.Camp is not { } camp)
        {
            return;
        }

        var people = _runner.Campaign.Crew.Where(c => c.SurvivalState is SurvivalState.Alive or SurvivalState.Incapacitated).ToList();
        var lost = _runner.Campaign.Chronicle.Entries.Count(e => e.Tick >= camp.Landed && e.Kind == ChronicleEntryKind.SurvivalStateChanged
                                                                   && e.Get(ChronicleParameters.To) is "Dead" or "Missing");
        var exposed = camp.NightsExposed.Values.Sum();
        var sheltered = camp.NightsSheltered.Values.Sum();
        var found = _runner.Campaign.Chronicle.Entries.Where(e => e.Tick >= camp.Landed && e.Kind == ChronicleEntryKind.CampFound)
            .Select(e => e.Get(ChronicleParameters.To)).ToList();
        var sick = people.Count(SimulationRunner.SickOrHurt);
        var wanting = _runner.CampWanting();
        var afloatKg = camp.Afloat.Sum(p => _content.Items.TryGetValue(p.Key, out var item) ? item.WeightKg * p.Value : 0);
        _hud.ShowEnding("The first days", $"Three days ashore at {_runner.CampSite?.Name}. {people.Count} alive" + (lost > 0 ? $", {lost} lost since landing" : "") + (sick > 0 ? $"; {sick} sick or hurt." : ".") + "\n\n" +
            $"Nights: {sheltered} under cover, {exposed} out in the open.\n" +
            $"Water: {(_runner.CampWater() is { } water ? water.Kind == "brackish" ? $"{water.Name}, brackish" : water.Name : "none found")}.\n" +
            $"Found: {(found.Count == 0 ? "nothing yet" : string.Join(", ", found))}.\n" +
            $"Stores: {(camp.Afloat.Count == 0 ? "all ashore" : $"{afloatKg:0} kg still afloat")}" + (camp.Spoiled > 0 ? $"; {camp.Spoiled} spoiled in the rain." : ".") + "\n" +
            (wanting.Count == 0 ? "\nThey have water, shelter and a fire. Now the place must be made to last." : $"\nStill wanting: {string.Join(", ", wanting)}."),
            "Carry on", () => { });
    }

    private void CarryOn()
    {
        _hud.HideAlert();
        SetSpeed(Math.Min(_lastRunningSpeed, SafeResumeSpeed));
    }

    // Looks at someone: selects them and brings the camera over (alerts, the roster). In port the camera
    // stops following the captain until F.
    private void Focus(CharacterId id)
    {
        if (!_figures.TryGetValue(id, out var figure))
        {
            return;
        }

        _selected = id;
        _follow = false;
        _camera.Target = figure.GlobalPosition;
    }

    private void OrderTask(string taskId, TaskPriority priority)
    {
        if (_selected is not { } id)
        {
            _hud.ShowStatus("Select someone first.");
            return;
        }

        var name = _runner.Campaign.Characters[id].Name;
        var task = _content.Tasks[taskId].Name;
        var startsNow = !_runner.Campaign.ActiveTasks.ContainsKey(id) && _runner.Campaign.QueueOf(id).Count == 0;
        var message = priority == TaskPriority.Urgent ? $"{name}: {task}, urgently." : startsNow ? $"{name}: {task}." : $"{name} will {task.ToLowerInvariant()} next.";
        _hud.ShowResult(_runner.QueueTask(id, taskId, priority), message);
    }

    // A moment worth watching (5a, docs/VOYAGE_PROPOSAL.md): the speed drops to 1× for a few seconds, then goes back.
    private const double MomentSeconds = 9;
    private int? _slowedFrom;
    private double _slowUntil;

    private void SlowForMoment()
    {
        if (!GameSettings.SlowForMoments || _speedIndex <= 1)
        {
            if (_slowedFrom is not null)
            {
                _slowUntil = _elapsed + MomentSeconds;
            }

            return;
        }

        _slowedFrom ??= _speedIndex;
        _slowUntil = _elapsed + MomentSeconds;
        SetSpeed(1);
        // A pause during the moment carries on at the chosen speed, not at 1×.
        _lastRunningSpeed = _slowedFrom.Value;
    }

    // Back to the chosen speed once the moment is over, unless something has paused the game meanwhile.
    private void EndMoment()
    {
        if (_slowedFrom is not { } from || _elapsed < _slowUntil)
        {
            return;
        }

        _slowedFrom = null;
        if (_speedIndex == 1)
        {
            SetSpeed(from);
        }
    }

    private void SetSpeed(int index)
    {

        if (index > 0 && (_runner?.Campaign.PendingEvent is not null || _runner?.Campaign.World?.Meeting is not null))
        {
            _hud.ShowStatus("The captain must decide first.");
            return;
        }

        _speedIndex = index;
        if (index > 0)
        {
            _lastRunningSpeed = index;
        }
    }

    private GameMenu _gameMenu = null!;
    private int? _speedBeforeMenu;

    // The pause menu, with the clock stopped while it is open.
    private void OpenMenu()
    {
        if (_gameMenu.IsOpen)
        {
            return;
        }

        _speedBeforeMenu ??= _speedIndex;
        SetSpeed(0);
        _gameMenu.ShowPause();
    }

    private void Save() => Save(QuickSaveSlot);

    private void Save(string slot)
    {
        try
        {
            // Reported only once the file is written (UI_UX §46).
            _saves.Write(slot, SaveSerializer.Serialize(_runner.Campaign));
            var where = _runner.Campaign.Port is not null ? "in port at La Bocana" : _runner.Campaign.Voyage is { } ship ? $"at sea, bound for {ship.Destination}" : "";
            _hud.ShowResult(CommandResult.Ok(), $"Saved: {_runner.Campaign.Clock}, {where}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _hud.ShowResult(CommandResult.Rejected($"Not saved: {ex.Message}"));
        }
    }

    private void Load() => Load(QuickSaveSlot);

    private bool Load(string slot)
    {
        try
        {
            var campaign = SaveSerializer.Deserialize(_saves.Read(slot), _content);
            var speed = _speedIndex;
            StartCampaign(new SimulationRunner(campaign, _content), slot == QuickSaveSlot ? "Loaded the quick save." : $"Loaded: {slot}.");
            SetSpeed(speed);
            return true;
        }
        catch (SaveLoadException ex)
        {
            // The current campaign keeps running; a failed load never replaces it.
            _hud.ShowStatus(ex.Message);
            return false;
        }
    }

    private void SelectNext()
    {
        var ids = _runner.Campaign.Crew.Select(c => c.Id).Order().ToList();
        if (ids.Count > 0)
        {
            var index = _selected is { } current ? ids.IndexOf(current) : -1;
            _selected = ids[(index + 1) % ids.Count];
        }
    }

    private CharacterId? FigureUnder(Vector2 screenPosition)
    {
        // Compare against the ground under the cursor and at chest height, so clicking a figure's
        // body or its feet both work.
        CharacterId? best = null;
        var bestDistance = 0.8f;
        foreach (var height in new[] { 0f, 1f })
        {
            if (_camera.GroundPointUnder(screenPosition, height) is not { } point)
            {
                continue;
            }

            foreach (var (id, figure) in _figures)
            {
                if (!figure.IsVisibleInTree())
                {
                    continue;
                }

                var offset = figure.GlobalPosition - new Vector3(0, figure.GlobalPosition.Y - height, 0) - point;
                var distance = new Vector2(offset.X, offset.Z).Length();
                if (distance < bestDistance)
                {
                    best = id;
                    bestDistance = distance;
                }
            }
        }

        return best;
    }

    // ================================================================ setting buildings down (R7)

    private void StartPlacing(string buildingId)
    {
        if (_runner.Campaign.Camp is null || _content.Shore?.Settlement?.Building(buildingId) is null)
        {
            return;
        }

        _placingBuilding = buildingId;
        _placeTurned = false;
        _placeAt = null;
        _hud.ClosePanel();
        UpdatePlacing(GetViewport().GetMousePosition());
    }

    private void StopPlacing()
    {
        _placingBuilding = null;
        _placeAt = null;
        _camp.ShowGhost(null, 0, 0, false, false);
        _hud.ShowPlacing(null);
    }

    // The outline follows the mouse, and the notice says what the ground there means.
    private void UpdatePlacing(Vector2 mouse)
    {
        if (_placingBuilding is not { } id || _content.Shore?.Settlement?.Building(id) is not { } building)
        {
            return;
        }

        PlaceAt(_placePinned ? _placeAt : CellUnder(mouse) ?? _placeAt);
    }

    private void PlaceAt(GridPosition? cell)
    {
        if (_placingBuilding is not { } id || _content.Shore?.Settlement?.Building(id) is not { } building)
        {
            return;
        }

        _placeAt = cell;
        var how = $"{building.Name}: click to set it down · R to turn it · right-click or Esc to give up.";
        if (_placeAt is not { } at)
        {
            _hud.ShowPlacing(how);
            return;
        }

        var check = _runner.Placement(id, at.X, at.Y, _placeTurned);
        _camp.ShowGhost(building, at.X, at.Y, _placeTurned, check.Allowed);
        var said = check.Allowed ? check.Notes : check.Problems;
        _hud.ShowPlacing(how + (said.Count > 0 ? "\n" + string.Join("\n", said) : ""), check.Allowed);
    }

    // Input while setting a building down; true when it was used.
    private bool Placing(InputEvent @event)
    {
        switch (@event)
        {
            case InputEventMouseMotion motion:
                UpdatePlacing(motion.Position);
                return false;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click:
                UpdatePlacing(click.Position);
                if (_placeAt is { } at)
                {
                    var placed = _runner.PlaceBuilding(_placingBuilding!, at.X, at.Y, _placeTurned);
                    var name = _content.Shore!.Settlement!.Building(_placingBuilding!)!.Name;
                    _hud.ShowResult(placed, $"{name} ordered: the hands will start on it as the priorities allow.");
                    if (placed.Succeeded)
                    {
                        StopPlacing();
                    }
                }

                return true;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right }:
                StopPlacing();
                return true;
            case InputEventKey { Pressed: true, Echo: false, Keycode: Key.R }:
                _placeTurned = !_placeTurned;
                UpdatePlacing(GetViewport().GetMousePosition());
                return true;
            case InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape }:
                StopPlacing();
                return true;
            default:
                return false;
        }
    }

    private GridPosition? CellUnder(Vector2 screenPosition)
    {
        if (_camera.GroundPointUnder(screenPosition) is not { } point)
        {
            return null;
        }

        // On the raised terrace, look again at its height.
        if (_runner.Campaign.Port is not null && _camera.GroundPointUnder(screenPosition, 2.6f) is { } high
            && _port.HeightAt(high.X, high.Z) > 2.5f)
        {
            point = high;
        }

        if (_runner.Campaign.Camp is not null)
        {
            var local = _camp.ToLocal(point);
            if (_camera.GroundPointUnder(screenPosition, _camp.Position.Y + _camp.HeightAt(local.X, local.Z)) is { } onSand)
            {
                local = _camp.ToLocal(onSand);
            }

            return new GridPosition(Mathf.RoundToInt(local.X), Mathf.RoundToInt(local.Z));
        }

        if (_runner.Campaign.Port is null)
        {
            // In the cutaway, a click goes through the opened decks to the spaces below.
            if (_deck.Cutaway && _deck.BelowCellAt(height => _camera.GroundPointUnder(screenPosition, height) is { } at ? ShipLocal(at) : null) is { } below)
            {
                return below;
            }

            point = ShipLocal(point);
        }

        return new GridPosition(Mathf.RoundToInt(point.X), Mathf.RoundToInt(point.Z));
    }

    // A point on the water into the deck's own frame, undoing the ship's swing about her centre.
    private Vector3 ShipLocal(Vector3 world) =>
        (world - _shipCentre).Rotated(Vector3.Up, -Mathf.DegToRad(_ship.RotationDegrees.Y)) + _shipCentre;

    // The hull's centre on the water, swung with her, and her half beam and half length, for the wake.
    private Vector4 HullOnTheWater()
    {
        var centre = new Vector3(_deck.CentreX, 0, (_deck.Length.Bow + _deck.Length.Stern) / 2f) - _shipCentre;
        var swung = centre.Rotated(Vector3.Up, Mathf.DegToRad(_ship.RotationDegrees.Y)) + _shipCentre;
        return new Vector4(swung.X, swung.Z, _deck.HalfBeam, (_deck.Length.Stern - _deck.Length.Bow) / 2f);
    }

    private void BuildWorld()
    {
        _world = new SeaAndSky { Name = "SeaAndSky" };
        _coastView = new CoastView { Name = "Coast" };
        AddChild(_coastView);
        _passage = new PassageCaption { Name = "Passage" };
        AddChild(_passage);
        _passage.Finished += CarryOn;
        _islandView = new IslandView { Name = "Island" };
        AddChild(_islandView);
        AddChild(_world);

        _ship = new Node3D { Name = "Ship" };
        AddChild(_ship);
        _shipContents = new Node3D { Name = "ShipContents" };
        _ship.AddChild(_shipContents);
        _deck = new ShipView { Name = "ShipView" };
        _shipContents.AddChild(_deck);

        _port = new PortView { Name = "PortView" };
        AddChild(_port);
        _camp = new CampView { Name = "CampView", Visible = false };
        AddChild(_camp);
        _campFigures = new Node3D { Name = "CampFigures" };
        _camp.AddChild(_campFigures);
        _portSound = new PortSound { Name = "PortSound" };
        AddChild(_portSound);
        _shipSound = new ShipSound { Name = "ShipSound" };
        AddChild(_shipSound);
        _campSound = new CampSound { Name = "CampSound" };
        AddChild(_campSound);
        _portFigures = new Node3D { Name = "PortFigures" };
        AddChild(_portFigures);
        _crowd = new PortCrowd { Name = "PortCrowd" };
        _portFigures.AddChild(_crowd);
        _harbour = new HarbourView { Name = "Harbour" };
        _portFigures.AddChild(_harbour);
        _ambient = new AmbientScenes { Name = "AmbientScenes" };
        _portFigures.AddChild(_ambient);
        _ambient.Told += text => _hud.Toast(text);
        _ambient.Sound = (kind, volume) => _portSound.Cue(kind, volume);
        _preparation = new PreparationView { Name = "PreparationView" };
        AddChild(_preparation);
        _preparation.Attach(_shipContents, _portFigures);

        for (var i = 0; i < 3; i++)
        {
            var bird = SeaBird.Create(Vector3.Zero, 9f + i * 4f, (i % 2 == 0 ? 0.35f : -0.28f) + i * 0.03f, i * 2.1f, 9f + i * 2.5f);
            AddChild(bird);
            _birds.Add(bird);
        }

        _camera = new CameraRig { Name = "Camera" };
        AddChild(_camera);
    }

    // Developer options, passed after "--" on the Godot command line, for checking the scene without a
    // person at the screen: --seed=N, --speed=0..3, --advance=MINUTES (simulate before the first frame),
    // --screenshot=PATH (save the screen after a few seconds, then quit), --hour=H (start at that hour).
    private string? _screenshotPath;
    private string? _loadPath;
    private int _advanceOnStart;
    private float? _startZoom;
    private string? _forceWeather;
    private bool _idleCrew;
    private bool _testDeck;
    private string? _developerChoice;
    private Expedition.Simulation.Voyage.SailPlan? _developerSail;
    private double? _forceBilge;
    private double? _forceHull;
    private double? _forceRigging;
    private string? _forceEvent;
    private int _seaDays;
    private double? _forceWind;
    private (double Offshore, double North)? _offCoast;
    private string? _seaWeather;
    private bool _founder;
    private string? _ashoreAt;
    private bool _arrive;
    private bool _struck;
    private bool _pressGoAshore;
    private int _campHours;
    private string? _buildOrders;
    private bool _crewLife;
    private bool _legs;
    private bool _developerBelow;
    private string? _seaStage;
    private string? _island;
    private string? _openView;
    private string? _forceCarryAway;
    private string? _developerSelect;
    private string? _developerInspect;
    private string? _developerLook;
    private bool _developerTalk;
    private string? _developerTopics;
    private GridPosition? _developerCaptainAt;

    // --walktest=1:30,20;3:pause;4:resume;5:+2,0 (at so many seconds, walk the captain to a cell, or by so many
    // cells from where he stands, or pause or resume) and --walklog=PATH (where he is drawn, every frame): for
    // checking how people walk.
    private string? _walkTest, _walkLog, _walker;
    private bool _developerOpening;
    private System.IO.StreamWriter? _walkWriter;

    private void WalkTest()
    {
        if (_runner is null)
        {
            return;
        }

        // --walker=person.simon drives someone else instead of the captain.
        var walker = _walker is { } chosen && _runner.CharacterFor(chosen) is { } person ? person.Id : _runner.Campaign.CaptainId;
        if (walker is not { } captain || !_figures.TryGetValue(captain, out var figure))
        {
            return;
        }

        if (_walkLog is not null)
        {
            _walkWriter ??= new System.IO.StreamWriter(_walkLog) { AutoFlush = true };
            var p = figure.Position;
            var (l, r) = figure.Feet ?? (Vector3.Zero, Vector3.Zero);
            _walkWriter.WriteLine(FormattableString.Invariant($"{_elapsed:F4},{p.X:F4},{p.Z:F4},{_runner.Campaign.Clock.Tick + _tickFraction:F4},{_speedIndex},{l.X:F4},{l.Y:F4},{l.Z:F4},{r.X:F4},{r.Y:F4},{r.Z:F4}"));
        }

        if (string.IsNullOrEmpty(_walkTest))
        {
            return;
        }

        var steps = _walkTest.Split(';');
        var (when, what) = (steps[0].Split(':')[0], steps[0].Split(':')[1]);
        if (_elapsed < double.Parse(when, System.Globalization.CultureInfo.InvariantCulture))
        {
            return;
        }

        _walkTest = string.Join(';', steps.Skip(1));
        var here = _runner.Campaign.Placements[captain].CellAt(_runner.Campaign.Clock.Tick);
        switch (what)
        {
            case "pause":
                _walkSpeedBefore = _speedIndex;
                SetSpeed(0);
                break;
            case "resume":
                SetSpeed(_walkSpeedBefore);
                break;
            default:
                var xy = what.Split(',');
                var relative = xy[0].StartsWith('+') || xy[0].StartsWith('-');
                var cell = new GridPosition(int.Parse(xy[0]) + (relative ? here.X : 0), int.Parse(xy[1]) + (relative ? here.Y : 0));
                GD.Print($"walktest: {here} -> {cell}: {_runner.MoveCharacter(captain, cell).Reason}");
                break;
        }
    }

    private int _walkSpeedBefore = 1;
    private string? _developerTavern;
    private string? _developerHover;
    private bool _developerJournal;
    private bool _developerPerf;
    private PanelId? _developerPanel;
    private int? _developerOffer;
    private float? _developerYaw;
    private string? _developerBuy;
    private int _developerHire;
    private string? _developerPassengers;
    private bool _developerSea;
    private Action? _sailNow;
    private int _developerAfter;
    private string? _developerScene;
    private bool _developerDepart;
    private string? _developerStage;
    private bool _developerProfile;
    private double _shotDelay = 3.0;

    // For screenshots of the port: --select=person.velho opens their card (and --talk walks the captain
    // over and talks, at once; --offer=N then offers that advance); --look=x,z points the camera (--look=selected at
    // the one selected); --yaw=degrees turns it.
    private void DeveloperPort()
    {
        // --opening: the charter as a new voyage shows it.
        if (_developerOpening)
        {
            Callable.From(OpenCharter).CallDeferred();
        }

        // --panel=cargo (people, expedition, ...): that screen open, in port too.
        if (_developerPanel is { } panel)
        {
            Callable.From(() => _hud.OpenPanel(panel)).CallDeferred();
        }

        // For the preparation stages (R2c): --hire=N signs on the first N who want a berth, --buy=0,0,4
        // buys those lots, --after=MINUTES then lets time pass.
        if (_developerHire > 0 && _content.Port is { } rules)
        {
            foreach (var seeker in rules.People.Where(p => p.Seeking is not null).Take(_developerHire))
            {
                if (_runner.CharacterFor(seeker.Id) is { } hand)
                {
                    _runner.DeveloperHire(hand.Id);
                }
            }
        }

        // --passengers=person.paco,person.marta signs those on as passengers (Paco brings Catalina).
        foreach (var passenger in (_developerPassengers ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (_runner.CharacterFor(passenger) is { } who)
            {
                _runner.DeveloperHire(who.Id);
            }
        }

        foreach (var lot in (_developerBuy ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (int.TryParse(lot, out var index))
            {
                _runner.Buy(index);
            }
        }

        if (_developerAfter > 0)
        {
            _runner.Advance(_developerAfter);
        }

        // --captain=x,y walks the captain there first (into the Three Anchors: --captain=28,9).
        if (_developerCaptainAt is { } walkTo && _runner.Campaign.CaptainId is { } walker && _runner.MoveCharacter(walker, walkTo).Succeeded)
        {
            for (var i = 0; i < 180 && _runner.Campaign.Placements[walker].IsMoving; i++)
            {
                _runner.Advance(1);
            }

            // --tavern=song or --tavern=dice: an evening's entertainment, once the captain is in.
            var (done, told) = _developerTavern switch
            {
                "song" => _runner.CallForSong(),
                "dice" => _runner.PlayDice(20),
                _ => (Expedition.Simulation.Core.CommandResult.Ok(), ""),
            };
            _portHud.Say(done.Succeeded ? told : done.Reason);
        }

        if (_developerSelect is { } person && _runner.CharacterFor(person) is { } character)
        {
            _selected = character.Id;
            if (_developerTalk && _runner.Campaign.CaptainId is { } captain && _runner.Campaign.Placements.TryGetValue(character.Id, out var there))
            {
                var cell = there.CellAt(_runner.Campaign.Clock.Tick);
                var location = _runner.Location(there.LocationId);
                foreach (var d in new[] { (0, 1), (1, 0), (-1, 0), (0, -1) })
                {
                    var next = new GridPosition(cell.X + d.Item1, cell.Y + d.Item2);
                    if (location.IsWalkable(next) && _runner.MoveCharacter(captain, next).Succeeded)
                    {
                        break;
                    }
                }

                for (var i = 0; i < 60 && _runner.WhyCannotSpeak(character.Id) is not null; i++)
                {
                    _runner.Advance(1);
                }

                // --talk opens the conversation; --topics=a,b asks those, in order.
                var (_, said) = _runner.BeginConversation(character.Id);
                _speedBeforeTalk ??= _speedIndex;
                SetSpeed(0);
                _conversation.Open(_runner, character.Id, said);
                foreach (var topic in _developerTopics?.Split(',') ?? [])
                {
                    var asked = _runner.Topics(character.Id).FirstOrDefault(t => t.Id == topic)?.Ask ?? topic;
                    var (_, answer, ends) = _runner.Discuss(character.Id, topic);
                    _conversation.Add(_runner, asked, answer, ends);
                }

                if (_developerOffer is { } advance)
                {
                    var offered = _runner.Offer(character.Id, advance);
                    _portHud.Say(offered.Succeeded ? $"{character.Name} signs on." : offered.Reason);
                    if (offered.Succeeded)
                    {
                        SignedOn(character.Id, advance);
                    }

                    _runner.Advance(5);
                }
            }
        }

        if (_developerLook?.Split(',') is [var x, var z] && float.TryParse(x, System.Globalization.CultureInfo.InvariantCulture, out var lookX)
            && float.TryParse(z, System.Globalization.CultureInfo.InvariantCulture, out var lookZ))
        {
            _camera.Target = new Vector3(lookX, 0, lookZ);
            _follow = false;
        }
        else if (_developerLook == "selected" && _selected is { } chosen && _runner.Campaign.Placements.TryGetValue(chosen, out var at))
        {
            // --look=selected: the camera on whoever --select chose.
            var cell = at.CellAt(_runner.Campaign.Clock.Tick);
            _camera.Target = new Vector3(cell.X, 0, cell.Y);
            _follow = false;
        }

        // --inspect=seller.hob: the captain stands by that seller and looks closely at the goods.
        if (_developerInspect is { } sellerId && _content.Port?.Sellers.FirstOrDefault(x => x.Id == sellerId) is { } seller
            && _runner.SellerCharacter(seller) is { } sells && _runner.Campaign.Placements.TryGetValue(sells.Id, out var stall)
            && _runner.Campaign.CaptainId is { } captainId)
        {
            var at = stall.CellAt(_runner.Campaign.Clock.Tick);
            var map = _content.Locations[stall.LocationId];
            var beside = new[] { (1, 0), (-1, 0), (0, 1), (0, -1) }.Select(d => new GridPosition(at.X + d.Item1, at.Y + d.Item2)).FirstOrDefault(map.IsWalkable);
            _runner.PlaceCharacter(captainId, stall.LocationId, beside);
            var (_, seen) = _runner.Inspect(sellerId);
            _portHud.Say(seen);
            _camera.Target = new Vector3(at.X, 0, at.Y);
            _follow = false;
        }

        if (_developerJournal)
        {
            _portHud.ShowJournal();
        }

        // --weather=rain (or fog, breezy, overcast) sets the port's weather at once, already settled in.
        if (_forceWeather is { } forced && _runner.Campaign.Port is not null && _runner.DeveloperSetPortWeather("weather." + forced).Succeeded)
        {
            _portWet = (float)(_runner.PortWeather?.Rain ?? 0);
            _portFog = (float)(_runner.PortWeather?.Fog ?? 0);
            _gloom = (float)(_runner.PortWeather?.Gloom ?? 0);
            _weatherShown = _runner.PortWeather?.Id;
        }


        if (_developerYaw is { } yaw)
        {
            _camera.SetYaw(yaw);
        }

        // --scene=ambient.procession starts that scene at once (with --shotdelay to catch it under way).
        if (_developerScene is { } scene)
        {
            _ambient.Force(scene);
        }

        // --stage=dawn-quay (midday-market, rainy-workshops, departure-morning) stages a validation scene;
        // --profile profiles it (or the view) for 20 seconds, saves the report and quits.
        if (_developerStage is { } staged)
        {
            StageScene(staged, _developerProfile);
        }
        else if (_developerProfile)
        {
            StartProfile();
        }

        // --sea (with --hire=N) sails at once, without the departure, to look at her under way.
        if (_developerSea && _runner.Campaign.Port is not null)
        {
            _sailNow?.Invoke();
            if (_startZoom is { } zoom)
            {
                _camera.Size = zoom;
            }
        }

        // --depart plays the departure at once (with --shotdelay to catch a moment of it).
        if (_developerDepart && _runner.Campaign.Port is not null)
        {
            BeginDeparture();
        }
    }

    // The room to show inside: the one the captain is in, or the one he is walking to, or whose door he is
    // standing at (within two cells), so the roof lifts as he goes in, not once he is in.
    private string? RoomToOpen()
    {
        if (_runner.CaptainRoom is { } inside)
        {
            return inside.Id;
        }

        if (_runner.Campaign.CaptainId is not { } captain || !_runner.Campaign.Placements.TryGetValue(captain, out var at))
        {
            return null;
        }

        var location = _runner.Location(at.LocationId);
        var cell = at.CellAt(_runner.Campaign.Clock.Tick);
        var goingTo = at.Movement is { Path.Count: > 0 } walk ? walk.Path[^1] : (GridPosition?)null;
        foreach (var room in location.Rooms)
        {
            bool In(GridPosition c, int margin) => c.X >= room.X0 - margin && c.X <= room.X1 + margin && c.Y >= room.Y0 - margin && c.Y <= room.Y1 + margin;
            if ((goingTo is { } end && In(end, 0) && In(cell, 6)) || In(cell, 2))
            {
                return room.Id;
            }
        }

        return null;
    }

    private void ReadDeveloperArguments(ref ulong seed)
    {
        foreach (var argument in OS.GetCmdlineUserArgs())
        {
            var parts = argument.TrimStart('-').Split('=', 2);
            var value = parts.Length > 1 ? parts[1] : "";
            switch (parts[0])
            {
                case "seed" when ulong.TryParse(value, out var number): seed = number; break;
                case "load": _loadPath = value; break;
                case "speed" when int.TryParse(value, out var speed): SetSpeed(Math.Clamp(speed, 0, TicksPerSecond.Length - 1)); break;
                case "advance" when int.TryParse(value, out var minutes): _advanceOnStart = minutes; break;
                case "screenshot": _screenshotPath = value; break;
                case "weather": _forceWeather = value; break;
                case "idle": _idleCrew = true; break;
                case "testdeck": _testDeck = true; break;
                case "choose": _developerChoice = value; break;
                case "sail" when Enum.TryParse<Expedition.Simulation.Voyage.SailPlan>(value, out var plan): _developerSail = plan; break;
                case "carryaway": _forceCarryAway = value; break;
                case "event": _forceEvent = value; break;
                case "seadays" when int.TryParse(value, out var seaDays): _seaDays = seaDays; break;
                case "wind" when double.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var wind): _forceWind = wind; break;
                case "seaweather": _seaWeather = value; break;
                case "founder": _founder = true; break;
                case "struck": _struck = true; break;
                case "arrive": _arrive = true; break;
                case "goashore": _pressGoAshore = true; break;
                case "ashore": _ashoreAt = value.Length > 0 ? value : "coast.punta_ceniza"; break;
                case "camphours" when int.TryParse(value, out var campHours): _campHours = campHours; break;
                case "build": _buildOrders = value; break;
                case "ghost": _ghostOrder = value; break;
                case "crewlife": _crewLife = true; break;
                case "legs": _legs = true; break;
                case "below": _developerBelow = true; break;
                case "seastage": _seaStage = value; break;
                case "island": _island = value; break;
                case "offcoast" when value.Split(',') is [var off, var along]
                                     && double.TryParse(off, System.Globalization.CultureInfo.InvariantCulture, out var offshore)
                                     && double.TryParse(along, System.Globalization.CultureInfo.InvariantCulture, out var north):
                    _offCoast = (offshore, north);
                    break;
                case "chart": _openView = "chart"; break;
                case "meeting": _developerMeeting = value; break;
                case "mapselect": _developerMapSelect = value; break;
                case "learn": _developerLearn = value; break;
                case "trust": _developerTrust = value; break;
                case "give": _developerGive = value; break;
                case "raise": _developerRaise = value; break;
                case "menu": _developerMenu = value; break;
                case "kit": KitBuilding.Enabled = value != "off"; KitBuilding.Alternate = value == "alternate"; break;
                case "charter": _developerCharter = value.Replace('_', ' '); break;
                case "astrolabe": _openView = "astrolabe"; break;
                case "hull" when double.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var hullLeft): _forceHull = hullLeft; break;
                case "rigging" when double.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var riggingLeft): _forceRigging = riggingLeft; break;
                case "bilge" when double.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var bilge): _forceBilge = bilge; break;
                case "zoom" when float.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var zoom): _startZoom = zoom; break;
                case "select": _developerSelect = value; break;
                case "look": _developerLook = value; break;
                case "talk": _developerTalk = true; break;
                case "topics": _developerTopics = value; break;
                case "tavern": _developerTavern = value; break;
                case "hover": _developerHover = value; break;
                case "walktest": _walkTest = value; break;
                case "walkclip": PersonModel.ForcedWalk = value; break;
                case "walker": _walker = value; break;
                case "opening": _developerOpening = true; break;
                case "walklog": _walkLog = value; break;
                case "captain" when value.Split(',') is [var cx, var cy] && int.TryParse(cx, out var x) && int.TryParse(cy, out var y): _developerCaptainAt = new GridPosition(x, y); break;
                case "journal": _developerJournal = true; break;
                case "perf": _developerPerf = true; break;
                case "panel" when Enum.TryParse<PanelId>(value, true, out var panel): _developerPanel = panel; break;
                case "offer" when int.TryParse(value, out var advance): _developerOffer = advance; break;
                case "buy": _developerBuy = value; break;
                case "inspect": _developerInspect = value; break;
                case "scene": _developerScene = value; break;
                case "depart": _developerDepart = true; break;
                case "stage": _developerStage = value; break;
                case "profile": _developerProfile = true; break;
                case "shotdelay" when double.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var wait): _shotDelay = wait; break;
                case "hire" when int.TryParse(value, out var hands): _developerHire = hands; break;
                case "passengers": _developerPassengers = value; break;
                case "sea": _developerSea = true; break;
                case "after" when int.TryParse(value, out var later): _developerAfter = later; break;
                case "yaw" when float.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var yaw): _developerYaw = yaw; break;
            }
        }
    }

    /// <summary>The cutaway, on or off (B, or the Below button): the decks go faint to show the hold and the spaces under them.</summary>
    // Names that would lie over one already shown are hidden: the selected, the hovered and the captain
    // first, then from the front of the view back.
    private void DeclutterLabels()
    {
        if (GetViewport().GetCamera3D() is not { } camera)
        {
            return;
        }

        var shown = new List<Rect2>();
        var labels = _figures
            .Where(pair => pair.Value.IsVisibleInTree() && pair.Value.Label.Visible)
            .Select(pair => (Id: pair.Key, pair.Value.Label, At: camera.UnprojectPosition(pair.Value.Label.GlobalPosition)))
            .OrderByDescending(l => l.Id == _selected).ThenByDescending(l => l.Id == _hovered).ThenByDescending(l => l.Id == _runner.Campaign.CaptainId)
            .ThenByDescending(l => l.At.Y)
            .ToList();
        foreach (var (_, label, _) in labels)
        {
            // The label faces the camera: its box measured along the camera's own axes.
            var box = label.GetAabb();
            var centre = label.GlobalTransform * box.GetCenter();
            var basis = camera.GlobalBasis;
            var corner = camera.UnprojectPosition(centre - basis.X * box.Size.X / 2f + basis.Y * box.Size.Y / 2f);
            var rect = new Rect2(corner, Vector2.Zero).Expand(camera.UnprojectPosition(centre + basis.X * box.Size.X / 2f - basis.Y * box.Size.Y / 2f));

            if (shown.Any(r => r.Intersects(rect)))
            {
                label.Visible = false;
                continue;
            }

            shown.Add(rect);
        }
    }

    private void ToggleBelow()
    {
        if (_runner.Campaign.Port is not null)
        {
            return;
        }

        _deck.SetCutaway(!_deck.Cutaway);
        _world.ClearInsideHull(_deck.Cutaway);
        _hud.ShowBelowPressed(_deck.Cutaway);
    }

    // What the hold shows through the cutaway: the bilge, the leaks at their places, the stores going down.
    private void ShowBelow(Expedition.Simulation.Voyage.VoyageState? voyage)
    {
        if (voyage is null || !_deck.Cutaway)
        {
            return;
        }

        var leaks = new Dictionary<string, int>();
        foreach (var leak in voyage.Leaks)
        {
            var id = "spot.leak_" + leak.Where.Replace("the ", "").Replace("under ", "").Replace("at ", "").Replace(" strake", "").Replace(' ', '_');
            leaks[id] = Math.Min(leaks.GetValueOrDefault(id, 9), (int)leak.Repair);
        }

        var (food, water) = _runner.SupplyForecast();
        var (low, _) = Expedition.Simulation.Scenarios.ExpeditionScenario.PassageDays;
        _deck.ShowBelow((float)voyage.Bilge, leaks, (float)Math.Clamp(water / low, 0.1, 1), (float)Math.Clamp(food / low, 0.1, 1));
    }

    // The deck as the voyage leaves it (VOYAGE §31): wet with rain and spray and drying over a few hours,
    // dirtier as she goes unscrubbed; tarpaulins and lashings while prepared; clothes in the shrouds by day
    // for a while after rain or a blow, once it is fair.
    private void ShowShipboard(Expedition.Simulation.Voyage.VoyageState? voyage, Expedition.Simulation.Voyage.WeatherDefinition? weather)
    {
        if (voyage is null || weather is null)
        {
            _deck.ShowShipboard(false, false, false, _runner.Campaign.Port is not null ? _portWet : 0, 0);
            return;
        }

        var tick = _runner.Campaign.Clock.Tick;
        if (_runner.Raining || weather.SeaState >= 1.8)
        {
            _lastWetTick = tick;
        }

        var hoursDry = (tick - _lastWetTick) / (double)SimulationClock.TicksPerHour;
        var wet = _runner.Raining ? 1f : weather.SeaState >= 1.8 ? 0.75f : (float)Math.Clamp(1 - hoursDry / 4, 0, 1) * 0.8f;
        var hour = _runner.Campaign.Clock.TimeOfDay.TotalHours;
        var laundry = hoursDry is > 0.5 and < 12 && hour is >= 7 and < 17 && weather.SeaState < 1.3 && !_runner.Raining;
        var grime = (float)Math.Clamp((75 - _runner.Campaign.Life.Cleanliness) / 60, 0, 1);
        _deck.ShowShipboard(voyage.Prepared.Contains(Expedition.Simulation.Voyage.Preparations.Hatches),
            voyage.Prepared.Contains(Expedition.Simulation.Voyage.Preparations.Cargo), laundry, wet, grime);
    }

    // Sails on to a day and hour, answering any decision with its first choice so nothing waits.
    private void SailTo(int day, double hour, string? hold = null)
    {
        var target = (long)((day - 1) * SimulationClock.TicksPerDay + hour * SimulationClock.TicksPerHour);
        while (_runner.Campaign.Clock.Tick < target && _runner.Campaign.Voyage is { Outcome: Expedition.Simulation.Voyage.VoyageOutcome.UnderWay })
        {
            if (hold is not null)
            {
                _runner.DeveloperSetSeaWeather(hold);
            }

            _runner.Advance((int)Math.Min(30, target - _runner.Campaign.Clock.Tick));
            if (_runner.Campaign.PendingEvent is not null && _runner.OfferedChoices().FirstOrDefault(c => c.Available) is { } first)
            {
                _runner.ResolveEvent(first.Choice.Id);
            }
        }
    }

    // The four voyage validation scenes (VOYAGE_EXPERIENCE §46; docs/VOYAGE_VALIDATION.md).
    private void StageSeaScene(string id)
    {
        _runner.SetNavigator(_runner.Campaign.CaptainId);
        switch (id)
        {
            case "calm-morning":
                // A: the first calm morning at sea, day 3: the morning watch, the cook's fire, the decks washed.
                SailTo(3, 4, "weather.fair");
                _runner.DeveloperSetSeaWeather("weather.calm");
                _runner.DeveloperSetCleanliness(55);
                SailTo(3, 7.2);
                break;
            case "fog":
                // B: fog and doubt, day 6: the sun hidden, the reckoning days old, the lookout blind.
                SailTo(6, 5, "weather.fair");
                _runner.DeveloperSetSeaWeather("weather.fog");
                SailTo(6, 11.9);
                break;
            case "storm":
                // C: the storm, day 5 afternoon: a gale building to a storm, half the preparations made.
                _runner.SetStandingOrders(_runner.Campaign.Voyage!.Orders with { PrepareForWeather = true });
                SailTo(5, 9, "weather.fair");
                _runner.DeveloperSetSeaWeather("weather.gale");
                SailTo(5, 12);
                _runner.DeveloperSetSeaWeather("weather.storm");
                SailTo(5, 15.5);
                break;
            case "aftermath":
                // D: dawn after the storm, day 6: what it carried away, the hurt, the pumps, the chronicle.
                SailTo(5, 9, "weather.fair");
                _runner.DeveloperSetSeaWeather("weather.gale");
                SailTo(5, 13);
                _runner.DeveloperSetSeaWeather("weather.storm");
                SailTo(5, 22);
                // The view keeps the last foul hour as it draws; staging skips the frames, so it is set here.
                _lastWetTick = _runner.Campaign.Clock.Tick;
                _runner.DeveloperSetSeaWeather("weather.fair");
                SailTo(6, 7.5, "weather.fair");
                break;
        }

        _runner.SetNavigator(null);
        _seaState = (float)(_content.Voyage?.Weathers.FirstOrDefault(w => w.Id == _runner.Campaign.Voyage?.WeatherId)?.SeaState ?? 1);
        _gloom = (float)(_content.Voyage?.Weathers.FirstOrDefault(w => w.Id == _runner.Campaign.Voyage?.WeatherId)?.Gloom ?? 0);
        _seaFog = (float)(_content.Voyage?.Weathers.FirstOrDefault(w => w.Id == _runner.Campaign.Voyage?.WeatherId)?.Fog ?? 0);
    }

    // For screenshots of weather and danger without waiting for them.
    private void DeveloperForceVoyage()
    {
        if (_runner.Campaign.Voyage is not { } ship)
        {
            return;
        }

        if (_forceWeather is not null)
        {
            ship.DeveloperSetWeather(_forceWeather);
            _seaState = (float)(_content.Voyage?.Weathers.FirstOrDefault(w => w.Id == _forceWeather)?.SeaState ?? 1);
            _gloom = (float)(_content.Voyage?.Weathers.FirstOrDefault(w => w.Id == _forceWeather)?.Gloom ?? 0);
        }

        if (_developerSail is { } sail)
        {
            _runner.SetSailPlan(sail);
        }

        if (_idleCrew)
        {
            foreach (var id in _runner.Campaign.Characters.Keys)
            {
                _runner.SetDuties(id, []);
            }
        }

        if (_forceHull is not null || _forceRigging is not null)
        {
            ship.DeveloperSetCondition(_forceHull, _forceRigging);
        }

        // --seadays=N: sail on N days, the captain keeping the reckoning (and taking the noon sights).
        if (_seaDays > 0)
        {
            _runner.SetNavigator(_runner.Campaign.CaptainId);
            _runner.Advance(_seaDays * SimulationClock.TicksPerDay);
            _runner.SetNavigator(null);
            if (_runner.Campaign.PendingEvent is not null && _runner.OfferedChoices().FirstOrDefault(c => c.Available) is { } first)
            {
                _runner.ResolveEvent(first.Choice.Id);
            }
        }

        // --seastage=calm-morning (fog, storm, aftermath): a voyage validation scene (VOYAGE §46), staged
        // the same way every time from seed 1519 (pass --seed=1519 --hire=6 --sea).
        if (_seaStage is { } seaStage)
        {
            StageSeaScene(seaStage);
        }

        // --offcoast=OFF,NORTH: put her off the far coast (and sail on a little, so the masthead can raise it).
        if (_offCoast is { } coastAt && _runner.DeveloperPlaceOffCoast(coastAt.Offshore, coastAt.North).Succeeded)
        {
            _runner.Advance(30);
        }

        // --seaweather=weather.fresh: that weather at sea for a day; and on until a shower comes, if it rains in it.
        if (_seaWeather is { } seaWeather && _runner.DeveloperSetSeaWeather(seaWeather).Succeeded
            && _content.Voyage?.Weathers.First(w => w.Id == seaWeather).Rain > 0)
        {
            for (var hour = 0; hour < 20 && !_runner.Raining; hour++)
            {
                _runner.Advance(60);
            }
        }

        // --island=island.aguada (or island.aguada,anchor): put her a few leagues off it and make for it,
        // sailing on until it is raised (or until she anchors).
        if (_island?.Split(',') is [var islandId, ..] && _runner.DeveloperPlaceNearIsland(islandId).Succeeded)
        {
            var toAnchor = _island.EndsWith(",anchor", StringComparison.Ordinal);
            for (var minute = 0; minute < 48 * 60 && _runner.Campaign.Voyage?.Navigation?.Call is { } call && (toAnchor ? !call.Anchored : !call.Sighted); minute += 15)
            {
                _runner.Advance(15);
            }
        }

        // --wind=DEG: the wind from that quarter, until the weather changes.
        if (_forceWind is { } windFrom)
        {
            _runner.DeveloperSetWind(windFrom);
        }

        // --crewlife: someone down with fever and someone tending them, a grievance muttered, a lesson begun.
        if (_crewLife)
        {
            var hands = _runner.Campaign.Crew.Where(c => c.Id != _runner.Campaign.CaptainId && c.CanWork).ToList();
            if (hands.Count >= 3)
            {
                hands[0].Health.AddCondition("condition.fever");
                hands[0].Health.AddCondition("condition.rope_burn");
                var tender = hands.Skip(1).OrderByDescending(Expedition.Simulation.World.SimulationRunner.CareLevel).First();
                _runner.QueueTask(tender.Id, "task.tend_sick", Expedition.Simulation.Tasks.TaskPriority.Urgent);
                _runner.DeveloperAggrieve(hands[2].Id, Expedition.Simulation.Characters.GrievanceCauses.Overwork, 30);
                var teacher = hands.Where(h => h.Id != hands[0].Id).OrderByDescending(h => h.Skills.Get("skill.rigging")).First();
                var learner = hands.First(h => h.Id != teacher.Id && h.Id != hands[0].Id);
                _runner.SetMentor(learner.Id, teacher.Id, "skill.rigging");
                _runner.Advance(90);
                _selected = hands[0].Id;
            }
        }

        // --legs: two legs laid off south of the course, and a note on the chart.
        if (_legs && _runner.Campaign.Voyage?.Navigation is { } plotted)
        {
            var at = plotted.Reckoned;
            _runner.PlotLeg(new Expedition.Simulation.Voyage.ChartPoint(at.X - 45, at.Y - 22));
            _runner.PlotLeg(new Expedition.Simulation.Voyage.ChartPoint(at.X - 110, at.Y - 30));
            _runner.WriteOnChart(new Expedition.Simulation.Voyage.ChartPoint(at.X - 20, at.Y + 6), "Weed and terns: land?");
        }

        // --below: the cutaway on, to see below decks.
        if (_developerBelow)
        {
            Callable.From(ToggleBelow).CallDeferred();
        }

        // --founder: she fills and goes down now, for the wreck.
        if (_founder)
        {
            _runner.DeveloperFounder();
        }

        // --struck: she strikes on the coast and breaks up now; --arrive: she comes to anchor off it. Either
        // shows the ending screen; --goashore presses its button, by the same way the button does.
        if (_struck)
        {
            _runner.DeveloperStrike();
        }

        if (_arrive)
        {
            _runner.DeveloperArrive();
        }

        if (_pressGoAshore)
        {
            GetTree().CreateTimer(2).Timeout += GoAshore;
        }

        // --ashore[=coast.bajos_largos]: the voyage over there, and the camp made; --camphours=N: N hours on.
        // With --founder, they come ashore from the wreck instead.
        if (_ashoreAt is { } site)
        {
            var landed = _founder || _struck ? _runner.GoAshore() : _runner.DeveloperLand(site);
            if (landed.Succeeded)
            {
                // --build=all (or hut,storehouse,...): ordered on landing, after the first three days' work.
                if (_buildOrders is { } orders)
                {
                    _runner.Advance(Math.Min(_campHours, 72) * 60);
                    _campHours -= Math.Min(_campHours, 72);
                    var wanted = orders == "all" ? ["hut", "hut", "storehouse", "cookhouse", "garden", "infirmary", "workshop"] : orders.Split(',');
                    foreach (var (id, x, y, turned) in wanted.Select(ParseBuildOrder))
                    {
                        var ordered = id == "building.palisade" ? _runner.OrderPalisade(true)
                            : x is { } bx && y is { } by ? _runner.PlaceBuilding(id, bx, by, turned) : _runner.OrderBuilding(id);
                        if (!ordered.Succeeded)
                        {
                            GD.PushWarning($"--build {id}: {ordered.Reason}");
                        }
                    }
                }

                // The report, if the hours pass the third day, is shown as it would be in play; staged further on,
                // it is taken as read.
                _runner.Advance(_campHours * 60);
                _reportShown = _buildOrders is not null && _runner.Campaign.Camp!.Reported;
                _endingShown = true;
                SyncFigures();
                ShowWorld();
                _hud.SetSpeedNames(PortSpeedNames, PortSpeedTips);
                if (_startZoom is { } closer)
                {
                    _camera.Size = closer;
                }

                // --ghost=hut@12:13: a building being set down there, its outline and notice shown (for screenshots).
                if (_ghostOrder is { } ghost && ParseBuildOrder(ghost) is { X: { } gx, Y: { } gy } order)
                {
                    StartPlacing(order.Id);
                    _placeTurned = order.Turned;
                    _placePinned = true;
                    PlaceAt(new GridPosition(gx, gy));
                }
            }
        }

        // --panel=ship (people, cargo, ...): open that screen, once at sea if she is sailing.
        if (_developerPanel is { } open)
        {
            Callable.From(() => _hud.OpenPanel(open)).CallDeferred();
        }

        // --trust=people.mahenu:30 (comma-separated), --learn=know.roots,..., --meeting=people.mahenu: the coast's
        // peoples staged, for screenshots (R8).
        foreach (var pair in (_developerTrust ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (pair.Split(':') is [var people, var level] && double.TryParse(level, System.Globalization.CultureInfo.InvariantCulture, out var trust))
            {
                _runner.DeveloperTrust(people, trust);
            }
        }

        foreach (var topic in (_developerLearn ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            _runner.DeveloperLearn(topic);
        }

        // --give=item.powder:20,item.shot:20: put in the stores. --charter=kept (in_part, revoked): judged now,
        // and the relief ship's settlers ashore. For testing what otherwise wants weeks of play.
        foreach (var pair in (_developerGive ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (pair.Split(':') is [var item, var count] && int.TryParse(count, out var many) && !_runner.DeveloperGive(item, many).Succeeded)
            {
                GD.PushWarning($"--give: no such item {item}.");
            }
        }

        // --raise=lookout,battery: buildings standing already, as if long since built.
        foreach (var building in (_developerRaise ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (_runner.DeveloperRaise("building." + building) is { Succeeded: false } refused)
            {
                GD.PushWarning($"--raise {building}: {refused.Reason}");
            }
        }

        if (_developerCharter is { } judged && !_runner.DeveloperCharter(judged).Succeeded)
        {
            GD.PushWarning($"--charter: {judged} could not be judged.");
        }

        // --meeting=none: no meeting waiting.
        if (_developerMeeting == "none")
        {
            _runner.DeveloperDismissMeeting();
        }
        else if (_developerMeeting is { } meeting && !_runner.DeveloperMeeting(meeting).Succeeded)
        {
            GD.PushWarning($"--meeting: {meeting} would not come.");
        }

        // --chart / --astrolabe: open them, for screenshots.
        if (_openView == "chart")
        {
            Callable.From(ToggleChart).CallDeferred();
        }
        else if (_openView == "astrolabe")
        {
            Callable.From(() => _astrolabe.Open(1.2f)).CallDeferred();
        }

        // --event=event.pascual_aloft: raise that event at once (if whoever it is about sailed). The passengers'
        // stores question needs a passenger out of their own food: theirs is eaten first.
        if (_forceEvent == "event.morning_passenger_stores")
        {
            _runner.DeveloperEmptyOwnStores();
        }

        if (_forceEvent is { } forced && !_runner.DeveloperRaiseEvent(forced).Succeeded)
        {
            GD.PushWarning($"--event: {forced} could not be raised.");
        }

        // --carryaway=0,3,yard: those lines parted and the topsail yard sprung.
        if (_forceCarryAway is { } carried)
        {
            var parts = carried.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            ship.DeveloperCarryAway(parts.Select(p => int.TryParse(p, out var line) ? line : -1).Where(l => l >= 0), parts.Contains("yard"));
        }

        if (_forceBilge is { } bilge)
        {
            ship.DeveloperSetBilge(bilge);
            _sink = (float)bilge / 100f * 0.8f;
        }
    }

    // Opens the chart (time stands still while it is open), or closes it.
    private void ToggleChart()
    {
        if (_region.Visible)
        {
            _region.Visible = false;
            CloseChart();
            return;
        }

        if (_runner.Campaign.World is not null)
        {
            _speedBeforeChart ??= _speedIndex;
            SetSpeed(0);
            _region.Open(_runner, _developerMapSelect);
            _developerMapSelect = null;
            return;
        }

        if (_chart.Visible)
        {
            _chart.Visible = false;
            CloseChart();
            return;
        }

        if (_runner.Campaign.Voyage?.Navigation is null)
        {
            return;
        }

        _speedBeforeChart ??= _speedIndex;
        SetSpeed(0);
        _chart.Open(_runner);
    }

    private void CloseChart()
    {
        if (_astrolabe.Visible)
        {
            return;
        }

        SetSpeed(_speedBeforeChart ?? 1);
        _speedBeforeChart = null;
    }

    private string NameOf(ChronicleEntry entry) =>
        entry.Characters.Count > 0 && _runner.Campaign.Characters.TryGetValue(entry.Characters[0], out var who) ? who.Name : "Someone";

    private async void TakeScreenshotAndQuit()
    {
        await ToSignal(GetTree().CreateTimer(_shotDelay), SceneTreeTimer.SignalName.Timeout);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        if (_developerPerf)
        {
            // Render cost of the frame just drawn (--perf): what the scene asks of the GPU.
            GD.Print($"PERF crowd={_crowd.Count} fps={Engine.GetFramesPerSecond():0} drawCalls={Performance.GetMonitor(Performance.Monitor.RenderTotalDrawCallsInFrame):0} " +
                $"objects={Performance.GetMonitor(Performance.Monitor.RenderTotalObjectsInFrame):0} primitives={Performance.GetMonitor(Performance.Monitor.RenderTotalPrimitivesInFrame):0} " +
                $"nodes={Performance.GetMonitor(Performance.Monitor.ObjectNodeCount):0} processMs={Performance.GetMonitor(Performance.Monitor.TimeProcess) * 1000:0.0} " +
                $"videoMemMB={Performance.GetMonitor(Performance.Monitor.RenderVideoMemUsed) / 1048576:0}");
        }

        GetViewport().GetTexture().GetImage().SavePng(_screenshotPath);
        GetTree().Quit();
    }

    private void ShowFatalError(string message)
    {
        GD.PushError(message);
        var layer = new CanvasLayer();
        AddChild(layer);
        layer.AddChild(new Label
        {
            Text = "The game content could not be loaded:\n\n" + message,
            Position = new Vector2(20, 20),
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(1000, 0),
        });
    }

    /// <summary>
    /// The repository's <c>data/</c> folder, next to the Godot project. This works when running from the
    /// editor. Exported builds will need the data packaged with them, which is a later ticket.
    /// </summary>
    private static string DataDirectory() =>
        Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "..", "data"));
}
