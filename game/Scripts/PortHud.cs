using Expedition.Simulation.Characters;
using Expedition.Simulation.Core;
using Expedition.Simulation.History;
using Expedition.Simulation.World;
using Godot;

namespace Expedition.Game;

/// <summary>
/// The port's contextual and management interface, inside the shared <see cref="Hud"/> shell
/// (UI_UX_DESIGN_SYSTEM.md §13, §19–25, §40):
/// <list type="bullet">
/// <item>the card for whoever the captain is looking at: who they are, whether they want work, and what
/// is known of them, with its source and confidence;</item>
/// <item>a small conversation strip for what was said;</item>
/// <item>in Expedition: objectives, the departure, the journal of leads, the notices and Set sail;</item>
/// <item>in Cargo: the chandler's list.</item>
/// </list>
/// It shows only what the captain knows (PORT_EXPERIENCE §10) and turns clicks into requests that
/// <see cref="Main"/> carries out, walking the captain over first.
/// </summary>
public partial class PortHud : CanvasLayer
{
    private Control _root = null!;
    private PanelContainer _card = null!;
    private Label _cardTitle = null!;
    private TextureRect _cardPortrait = null!;
    private Label _supplyLine = null!;
    private Label _cardSubtitle = null!;
    private Label _cardLook = null!;
    private Label _cardDoing = null!;
    private Label _cardSeeking = null!;
    private Label _cardLeads = null!;
    private VBoxContainer _cardKnown = null!;
    private OptionButton _askAbout = null!;
    private OptionButton _demonstrate = null!;
    private SpinBox _offer = null!;
    private Button _offerButton = null!;
    private HBoxContainer _claimRow = null!;
    private Label _claimText = null!;
    private Button _demonstrateButton = null!;
    private Label _pending = null!;
    private PanelContainer _dialogue = null!;
    private Label _holdLine = null!;
    private Label _dialogueText = null!;
    private VBoxContainer _lots = null!;
    private readonly List<Button> _lotButtons = [];
    private readonly Dictionary<string, Button> _lookButtons = [];
    private readonly Dictionary<string, (Label Name, Button Settle)> _accounts = [];
    private CheckButton _onCredit = null!;

    /// <summary>True when purchases go on the seller's account instead of being paid in coin.</summary>
    public bool OnCredit => _onCredit.ButtonPressed && !_onCredit.Disabled;
    private VBoxContainer _expedition = null!;
    private Label _objectives = null!;
    private VBoxContainer _journalList = null!;
    private ConfirmationDialog _confirmSail = null!;
    private readonly List<CharacterId> _askChoices = [];
    private readonly List<string> _demoChoices = [];
    private CharacterId? _shown;
    private string _knownSignature = "";
    private int _journalSignature = -1;
    private Hud? _hud;
    private SimulationRunner? _runner;

    /// <summary>Talk with someone.</summary>
    public event Action<CharacterId>? TalkRequested;

    /// <summary>Ask someone about another person.</summary>
    public event Action<CharacterId, CharacterId>? AskRequested;

    /// <summary>Ask someone to show a skill.</summary>
    public event Action<CharacterId, string>? DemonstrationRequested;

    /// <summary>Offer someone a berth for an advance.</summary>
    public event Action<CharacterId, int>? OfferRequested;

    /// <summary>Pay off someone signed on (CREW_PROPOSAL §1).</summary>
    public event Action<CharacterId>? PayOffRequested;

    private Button _payOff = null!, _talk = null!;
    private CharacterId? _payOffArmed;

    /// <summary>Buy a lot from the chandler.</summary>
    public event Action<int>? BuyRequested;

    /// <summary>The captain wants to look closely at a seller's goods.</summary>
    public event Action<string>? InspectRequested;

    /// <summary>The captain settles what the expedition owes a seller.</summary>
    public event Action<string>? SettleRequested;

    /// <summary>Stand the room the captain is in a round.</summary>
    public event Action? RoundRequested;

    /// <summary>Sit in at dice, for this stake.</summary>
    public event Action<int>? DiceRequested;

    /// <summary>Call for a song.</summary>
    public event Action? SongRequested;

    /// <summary>Walk to the Chamber's board and read it.</summary>
    public event Action? NoticesRequested;

    /// <summary>Sail now (after any confirmation).</summary>
    public event Action? SetSailRequested;

    /// <summary>The card was closed.</summary>
    public event Action? CardClosed;

    /// <summary>The captain answers a creditor's claim: the creditor, and true to pay.</summary>
    public event Action<CharacterId, bool>? ClaimAnswered;

    public override void _Ready()
    {
        _root = new Control { MouseFilter = Control.MouseFilterEnum.Ignore, Theme = Ui.BuildTheme() };
        _root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(_root);
        BuildCard();
        BuildDialogue();
        BuildRoomBar();
        BuildHover();
        _confirmSail = new ConfirmationDialog { Title = "Set sail?", OkButtonText = "Sail", CancelButtonText = "Not yet" };
        _confirmSail.Confirmed += () => SetSailRequested?.Invoke();
        AddChild(_confirmSail);
    }

    /// <summary>Puts the port's sections into the shell's Expedition and Cargo screens.</summary>
    public void Attach(Hud hud)
    {
        _hud = hud;
        BuildExpedition(hud.PanelBody(PanelId.Expedition));
        BuildChandler(hud.PanelBody(PanelId.Cargo));
    }

    /// <summary>The name the captain knows someone by, or how they look to a stranger ("A docker").</summary>
    public static string KnownName(SimulationRunner runner, CharacterId id)
    {
        var campaign = runner.Campaign;
        var character = campaign.Characters[id];
        if (character.Membership == Membership.Crew || campaign.Port is not { } port || port.TalkedTo.Contains(id)
            || campaign.Knowledge.About(id).Any())
        {
            return character.Name;
        }

        var occupation = runner.PersonOf(id)?.Occupation ?? "stranger";
        var article = "aeiou".Contains(char.ToLowerInvariant(occupation[0])) ? "An" : "A";
        return $"{article} {occupation.Split(',')[0]}";
    }

    /// <summary>Shows what someone said, or why something could not be done.</summary>
    public void Say(string text)
    {
        _dialogueText.Text = text;
        if (string.IsNullOrEmpty(text))
        {
            _dialogue.Visible = false;
        }
        else
        {
            Ui.FadeIn(_dialogue);
        }
    }

    /// <summary>Shows what the captain is on the way to do, or nothing.</summary>
    public void ShowPending(string? text)
    {
        _pending.Text = text ?? "";
        _pending.Visible = text is not null;
    }

    /// <summary>Opens the journal (Expedition).</summary>
    public void ShowJournal() => _hud?.OpenPanel(PanelId.Expedition);

    /// <summary>Refreshes from the simulation each frame; <paramref name="shown"/> is the person on the card.</summary>
    public void Refresh(SimulationRunner runner, CharacterId? shown)
    {
        _runner = runner;
        var inPort = runner.Campaign.Port is not null && runner.Content.Port is not null;
        Visible = inPort;
        foreach (var section in new Control[] { _expedition, _lots.GetParent<Control>() })
        {
            section.Visible = inPort;
        }

        if (!inPort)
        {
            return;
        }

        RefreshCard(runner, shown);
        if (runner.CaptainRoom is { } room)
        {
            _roomName.Text = char.ToUpperInvariant(room.Name[0]) + room.Name[1..];
            _roundButton.Visible = room.Round is not null;
            _roomBar.OffsetLeft = room.Round is null ? -200 : -380;
            _roomBar.OffsetRight = -_roomBar.OffsetLeft;
            _roundButton.Text = $"Stand the room a round ({room.Round})";
            _roundButton.Disabled = runner.Campaign.Port?.LastRound == runner.Campaign.Clock.Day;
            _roundButton.TooltipText = _roundButton.Disabled ? "You have already stood them a round today." : "Drink to the Garza with everyone here: they will think better of you. Once a day";
            var hour = runner.Campaign.Clock.TimeOfDay.TotalHours;
            var players = runner.DicePartners();
            _diceButton.Visible = _stake.Visible = _songButton.Visible = room.Round is not null;
            var playing = runner.Dicing.Count > 0;
            _diceButton.Disabled = !(hour >= 17 || hour < 2) || players.Count == 0 || playing;
            _diceButton.TooltipText = playing ? "The game is still going round the table."
                : !(hour >= 17 || hour < 2) ? "No one dices before the evening."
                : players.Count == 0 ? "No one here is in the mood for dice."
                : $"Sit in with {string.Join(", ", players.Select(p => KnownName(runner, p)))}. Half an hour; talk goes round with the bones.";
            var evening = (runner.Campaign.Clock.Tick - 6 * SimulationClock.TicksPerHour) / SimulationClock.TicksPerDay;
            _songButton.Disabled = !(hour >= 19 || hour < 1) || runner.Campaign.Port?.LastSong == evening;
            _songButton.TooltipText = !(hour >= 19 || hour < 1) ? "Singing starts after dark."
                : runner.Campaign.Port?.LastSong == evening ? "There has been a song tonight already."
                : $"Give a singer {SimulationRunner.SongPrice} sueldos and call for a song. Twenty minutes; the room warms to you.";
            if (!_roomBar.Visible)
            {
                Ui.FadeIn(_roomBar);
            }
        }
        else
        {
            _roomBar.Visible = false;
        }
        if (_hud?.PanelBody(PanelId.Expedition).Visible == true && _hud.PanelOpen)
        {
            RefreshExpedition(runner);
        }

        if (_hud?.PanelBody(PanelId.Cargo).Visible == true && _hud.PanelOpen)
        {
            RefreshChandler(runner);
        }
    }

    // ================================================================ the person card (contextual)

    private void RefreshCard(SimulationRunner runner, CharacterId? shown)
    {
        var campaign = runner.Campaign;
        // Townsfolk, and those signed on while the Garza is still in port (to be paid off if need be).
        if (shown is not { } id || !campaign.Characters.TryGetValue(id, out var character)
            || !(character.Membership == Membership.Local || (campaign.Port?.Hired.Contains(id) == true && id != campaign.CaptainId)))
        {
            _card.Visible = false;
            _shown = null;
            return;
        }

        if (!_card.Visible)
        {
            Ui.FadeIn(_card);
        }

        var person = runner.PersonOf(id);
        var name = KnownName(runner, id);
        _cardTitle.Text = name;
        var portrait = person is null ? null : $"res://Assets/Characters/{person.Id}/portraits/neutral.png";
        _cardPortrait.Visible = portrait is not null && ResourceLoader.Exists(portrait);
        if (_cardPortrait.Visible && _cardPortrait.Texture?.ResourcePath != portrait)
        {
            _cardPortrait.Texture = GD.Load<Texture2D>(portrait);
        }
        _cardSubtitle.Text = name == character.Name && person is not null ? Capital(person.Occupation) : "You have not spoken.";
        _cardLook.Text = person?.Look ?? "";
        _cardDoing.Text = runner.IsIndoors(id) ? "Indoors, out of sight." : $"Now: {Hud.Activity(runner, character)}.";

        var port = campaign.Port!;
        var talked = port.TalkedTo.Contains(id);
        _cardSeeking.Text = runner.PaidOff(id) ? "Paid off. Will not sail with you now."
            : port.Gone.Contains(id) ? "Gone from the port."
            : port.Hired.Contains(id) ? runner.IsPassenger(id) ? $"Aboard as a passenger, with {runner.Content.Port!.PassengerDays} days of their own stores." : "Signed on."
            : person?.Seeking is not null && talked && !runner.TermsHeard(id) ? "Looking for a berth. Ask what they would want."
            : person?.Seeking is { } seeking && talked
                ? seeking.Passenger ? $"Wants passage{(runner.CompanionOf(id) is { } with ? $", with {with.Name}" : "")}, and brings their own stores. Offers to pay {Math.Max(0, -seeking.Asks)} sueldos."
                : seeking.Asks < 0 ? $"Wants passage. Offers to pay {-seeking.Asks} sueldos." : $"Wants a berth. Asks an advance of {seeking.Asks} sueldos."
            : talked ? "Not looking for a berth."
            : "Talk to them to learn whether they want work.";
        _cardSeeking.AddThemeColorOverride("font_color", person?.Seeking is not null && talked ? Ui.Brass : Ui.InkSoft);

        // What you have heard that may point to them: the face is new, but the description fits.
        var leads = runner.LeadsAbout(id).ToList();
        _cardLeads.Visible = leads.Count > 0;
        _cardLeads.Text = string.Join("\n", leads.Select(l =>
            $"{Ui.IconLead} {(talked ? "You heard:" : "Could this be the one you heard of?")} \"{l.Text}\" — {(runner.LeadGiver(l.Id) is { } giver ? KnownName(runner, giver) : "the Chamber's board")}"));

        // What the captain believes, in the shared vocabulary (UI_UX §21–23); rebuilt only when it changes.
        var lines = KnowledgeText.Lines(campaign.Knowledge, id, runner.Content, campaign.Characters);
        var signature = id + string.Join("|", lines.Select(l => $"{l.Topic}{l.Value}{l.Status}{l.Confidence}"));
        if (signature != _knownSignature || _shown != id)
        {
            _knownSignature = signature;
            foreach (var child in _cardKnown.GetChildren())
            {
                child.QueueFree();
            }

            if (lines.Count == 0)
            {
                _cardKnown.AddChild(Ui.Text("Nothing yet. Watch them work, talk with them, or ask people who know them.", Ui.TextMeta, Ui.InkSoft, 290));
            }

            foreach (var line in lines)
            {
                var row = new VBoxContainer();
                row.AddThemeConstantOverride("separation", 0);
                var fact = line.Name is "Seen" or "Heard";
                var headline = fact
                    ? $"{line.Name}: {person?.FactText(line.Value) ?? line.Value}"
                    : line.Status is "Observed" or "Confirmed" ? $"{line.Name} — {Capital(line.Value)}" : $"{line.Name} — {line.Status} {line.Value}";
                var certain = line.Confidence is "High" or "Very High";
                row.AddChild(Ui.Text(headline, Ui.TextBody, certain ? Ui.Ink : Ui.Uncertain, 290));
                var meta = Ui.Text($"Confidence: {line.Confidence}{(line.Conflicting ? " (sources disagree)" : "")} · Source: {line.Source} · {new SimulationClock(line.Tick)}",
                    Ui.TextMeta, certain ? Ui.Of(Severity.Positive) : Ui.Of(Severity.Attention), 290);
                row.AddChild(meta);
                _cardKnown.AddChild(row);
            }
        }

        if (_shown != id)
        {
            _shown = id;
            FillChoices(runner, id);
        }

        var seekingNow = person?.Seeking is not null && talked && !port.Hired.Contains(id) && !port.Gone.Contains(id);
        _offer.Editable = seekingNow;
        var claim = runner.OpenClaims().FirstOrDefault(c => c.Creditor == id);
        _claimRow.Visible = claim.Claim is not null && runner.Campaign.Port?.Approached.Contains(id) == true;
        // Paying off is quiet, and asks twice: the first press says what it will cost.
        var aboard = port.Hired.Contains(id);
        _payOff.Visible = aboard && id != campaign.CaptainId;
        _talk.Visible = !aboard;
        _demonstrateButton.GetParent<Control>().Visible = !aboard;
        if (_payOffArmed != id)
        {
            _payOffArmed = null;
            _payOff.Text = runner.IsPassenger(id) ? "Put ashore…" : "Pay off…";
        }
        _claimText.Visible = _claimRow.Visible;
        _claimText.Text = claim.Claim is { Debtor.Length: 0 } account ? $"The Garza owes him {account.Amount} sueldos for stores."
            : claim.Claim is { } open && runner.CharacterFor(open.Debtor) is { } debtor
            ? $"Claims {open.Amount} sueldos that {debtor.Name} owes him."
            : "";
        _offerButton.Disabled = !seekingNow;
        _offerButton.Text = person?.Seeking?.Passenger == true ? "Give passage" : "Offer a berth";
        _offerButton.TooltipText = seekingNow && person!.Seeking!.Passenger
            ? runner.WhyNoPassage(id) ?? $"Take them as a passenger, for what they pay: a place in the hold ({runner.Content.Port!.BerthLitres:0} litres of it), not a berth. They bring their own stores and stand no watch."
            : seekingNow
            ? "Offer an advance on wages. Too little insults; some will not sail with certain others, or under a captain they distrust."
            : talked ? "They are not looking for a berth." : "Talk to them first: you do not yet know whether they want work.";
        _demonstrateButton.Disabled = !seekingNow || _demoChoices.Count == 0;
        _demonstrateButton.TooltipText = _demonstrateButton.Disabled
            ? "Only someone looking for a berth will show what they claim; talk to them first."
            : "Ask them to show what they claim. Watch them finish: it counts as confirmed. The proud take offence.";
        if (seekingNow && _offer.Value == 0 && person!.Seeking!.Asks > 0)
        {
            _offer.Value = person.Seeking.Asks;
        }
    }

    // Whom to ask about (people the captain knows by name), and what to ask them to show (what they claim).
    private void FillChoices(SimulationRunner runner, CharacterId id)
    {
        _askAbout.Clear();
        _askChoices.Clear();
        foreach (var other in runner.Campaign.Characters.Values.Where(c => c.Id != id && c.Id != runner.Campaign.CaptainId && c.Membership == Membership.Local)
                     .Where(c => KnownName(runner, c.Id) == c.Name || runner.LeadsAbout(c.Id).Any()).OrderBy(c => c.Name))
        {
            _askAbout.AddItem(other.Name);
            _askChoices.Add(other.Id);
        }

        _askAbout.Disabled = _askChoices.Count == 0;
        if (_askChoices.Count == 0)
        {
            _askAbout.AddItem("(no one you know by name yet)");
        }

        _demonstrate.Clear();
        _demoChoices.Clear();
        foreach (var skill in runner.PersonOf(id)?.Seeking?.Claims.Keys.Where(runner.Content.Skills.ContainsKey).Order() ?? Enumerable.Empty<string>())
        {
            _demonstrate.AddItem(runner.Content.Skills[skill].Name);
            _demoChoices.Add(skill);
        }

        _offer.Value = 0;
    }

    private void BuildCard()
    {
        _card = Ui.Frame(Ui.SpaceL, Ui.SpaceL);
        _card.AnchorLeft = 1;
        _card.AnchorRight = 1;
        _card.AnchorBottom = 1;
        _card.OffsetLeft = -330;
        _card.OffsetRight = -Ui.SpaceM;
        _card.OffsetTop = Ui.BelowTopBar;
        _card.OffsetBottom = -Ui.AboveTabBar;
        _card.Visible = false;
        _root.AddChild(_card);
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _card.AddChild(scroll);
        var column = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        column.AddThemeConstantOverride("separation", Ui.SpaceS);
        scroll.AddChild(column);

        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", Ui.SpaceM);
        column.AddChild(header);
        // The person's own portrait, rendered from the model you see walking (CHARACTER_ART §34).
        _cardPortrait = new TextureRect
        {
            CustomMinimumSize = new Vector2(88, 110),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
            Visible = false,
        };
        header.AddChild(_cardPortrait);
        _cardTitle = Ui.Text("", Ui.TextDisplay - 2, Ui.Brass, 0);
        _cardTitle.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _cardTitle.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        header.AddChild(_cardTitle);
        header.AddChild(Hud.CloseButton(() => CardClosed?.Invoke()));
        _cardSubtitle = Ui.Text("", Ui.TextMeta, Ui.InkSoft, 290);
        column.AddChild(_cardSubtitle);
        _cardLook = Ui.Text("", Ui.TextMeta + 1, Ui.Ink, 290);
        column.AddChild(_cardLook);
        _cardDoing = Ui.Text("", Ui.TextMeta, Ui.InkSoft, 290);
        column.AddChild(_cardDoing);
        _cardSeeking = Ui.Text("", Ui.TextBody, Ui.Brass, 290);
        column.AddChild(_cardSeeking);
        _cardLeads = Ui.Text("", Ui.TextMeta + 1, Ui.Uncertain, 290);
        column.AddChild(_cardLeads);
        column.AddChild(new HSeparator());
        column.AddChild(Ui.Heading("What you know"));
        _cardKnown = new VBoxContainer();
        _cardKnown.AddThemeConstantOverride("separation", Ui.SpaceS);
        column.AddChild(_cardKnown);
        column.AddChild(new HSeparator());

        _pending = Ui.Text("", Ui.TextMeta, Ui.Brass, 290);
        column.AddChild(_pending);
        _talk = Ui.Button(Ui.ButtonKind.Primary, "Talk", "Walk over and talk with them. What you can ask opens up as you learn about them and they come to trust you",
            () => { if (_shown is { } id) TalkRequested?.Invoke(id); });
        column.AddChild(_talk);

        // Asking about others and offering a berth are done in conversation (ConversationView).
        var ask = new HBoxContainer { Visible = false };
        column.AddChild(ask);
        ask.AddChild(Ui.Button("Ask about", "What does this person know of someone else? Those who work with someone know them best", () =>
        {
            if (_shown is { } id && _askAbout.Selected >= 0 && _askAbout.Selected < _askChoices.Count)
            {
                AskRequested?.Invoke(id, _askChoices[_askAbout.Selected]);
            }
        }));
        _askAbout = new OptionButton { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, FocusMode = Control.FocusModeEnum.None, ClipText = true };
        ask.AddChild(_askAbout);

        var demo = new HBoxContainer();
        column.AddChild(demo);
        _demonstrateButton = Ui.Button("Ask to show", "", () =>
        {
            if (_shown is { } id && _demonstrate.Selected >= 0 && _demonstrate.Selected < _demoChoices.Count)
            {
                DemonstrationRequested?.Invoke(id, _demoChoices[_demonstrate.Selected]);
            }
        });
        demo.AddChild(_demonstrateButton);
        _demonstrate = new OptionButton { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, FocusMode = Control.FocusModeEnum.None };
        demo.AddChild(_demonstrate);

        var offer = new HBoxContainer { Visible = false };
        column.AddChild(offer);
        _offerButton = Ui.Button("Offer a berth", "", () => { if (_shown is { } id) OfferRequested?.Invoke(id, (int)_offer.Value); });
        offer.AddChild(_offerButton);
        _offer = new SpinBox { MinValue = -2000, MaxValue = 5000, Step = 50, Suffix = "sueldos", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        offer.AddChild(_offer);

        // Paying off someone signed on: the berth back, at a price in the crew's respect (CREW_PROPOSAL §1).
        _payOff = Ui.Button(Ui.ButtonKind.Tertiary, "Pay off…",
            "Turn them off before she sails. They keep the advance and will not sign again; the crew will think less of you, their friends a good deal less, and for a day the port will ask more.",
            () =>
            {
                if (_shown is not { } id)
                {
                    return;
                }

                if (_payOffArmed != id)
                {
                    _payOffArmed = id;
                    _payOff.Text = _runner?.IsPassenger(id) == true ? "Put ashore: are you sure? They take back the fare" : "Pay off: are you sure? They keep the advance";
                    return;
                }

                _payOffArmed = null;
                _payOff.Text = "Pay off…";
                PayOffRequested?.Invoke(id);
            });
        column.AddChild(_payOff);

        // A creditor's claim against someone signed on (R2e): pay it from the purse, or refuse.
        _claimText = Ui.Text("", Ui.TextMeta + 1, Ui.Brass, 290);
        column.AddChild(_claimText);
        _claimRow = new HBoxContainer();
        column.AddChild(_claimRow);
        _claimRow.AddChild(Ui.Button("Pay the debt", "Pay it from the purse: the debtor sails with his name clear", () => { if (_shown is { } id) ClaimAnswered?.Invoke(id, true); }));
        _claimRow.AddChild(Ui.Button("Refuse", "He sails anyway; the creditor will not forget it", () => { if (_shown is { } id) ClaimAnswered?.Invoke(id, false); }));
    }

    // Across the top while the captain is inside somewhere: where he is, and a round if drink is sold.
    private void BuildRoomBar()
    {
        _roomBar = Ui.PanelOf(Ui.Panel, Ui.Rule, Ui.SpaceL, Ui.SpaceS);
        _roomBar.AnchorLeft = 0.5f;
        _roomBar.AnchorRight = 0.5f;
        _roomBar.OffsetLeft = -380;
        _roomBar.OffsetRight = 380;
        // Low, just above the tab bar, so it never sits on the notices at the top.
        _roomBar.AnchorTop = _roomBar.AnchorBottom = 1f;
        // Clear of the person card at the bottom left, too.
        _roomBar.OffsetTop = -Ui.AboveTabBar - 96 - 52;
        _roomBar.OffsetBottom = -Ui.AboveTabBar - 96;
        _roomBar.GrowVertical = Control.GrowDirection.Begin;
        _roomBar.Visible = false;
        _root.AddChild(_roomBar);
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", Ui.SpaceM);
        _roomBar.AddChild(row);
        _roomName = Ui.Text("", Ui.TextHeading, Ui.Brass);
        _roomName.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        row.AddChild(_roomName);
        _roundButton = Ui.Button("Stand the room a round", "Drink to the Garza with everyone here: they will think better of you. Once a day", () => RoundRequested?.Invoke());
        row.AddChild(_roundButton);
        _diceButton = Ui.Button("Dice", "", () => DiceRequested?.Invoke(SimulationRunner.Stakes[Math.Max(0, _stake.Selected)]));
        row.AddChild(_diceButton);
        _stake = new OptionButton { FocusMode = Control.FocusModeEnum.None };
        foreach (var stake in SimulationRunner.Stakes)
        {
            _stake.AddItem($"{stake} a throw");
        }

        row.AddChild(_stake);
        _songButton = Ui.Button("Call for a song", "", () => SongRequested?.Invoke());
        row.AddChild(_songButton);
    }

    private Button _diceButton = null!;
    private OptionButton _stake = null!;
    private Button _songButton = null!;

    private PanelContainer _roomBar = null!;
    private Label _roomName = null!;
    private Button _roundButton = null!;

    // Beside the pointer, over someone in port: who they are as far as the captain knows, whether they
    // want a berth, and what the mouse does.
    private PanelContainer _hover = null!;
    private Label _hoverName = null!;
    private Label _hoverWhat = null!;
    private Label _hoverState = null!;
    private Label _hoverHint = null!;

    private void BuildHover()
    {
        _hover = Ui.Frame(Ui.SpaceM, Ui.SpaceS);
        _hover.Visible = false;
        _hover.MouseFilter = Control.MouseFilterEnum.Ignore;
        _root.AddChild(_hover);
        var column = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        column.AddThemeConstantOverride("separation", 0);
        _hover.AddChild(column);
        _hoverName = Ui.Text("", Ui.TextBody + 1, Ui.Brass);
        _hoverWhat = Ui.Text("", Ui.TextMeta + 1, Ui.Ink);
        _hoverState = Ui.Text("", Ui.TextMeta + 1, Ui.Of(Severity.Positive));
        _hoverHint = Ui.Text("", Ui.TextMeta, Ui.InkSoft);
        foreach (var label in new[] { _hoverName, _hoverWhat, _hoverState, _hoverHint })
        {
            label.MouseFilter = Control.MouseFilterEnum.Ignore;
            column.AddChild(label);
        }
    }

    /// <summary>Walks over and talks with someone (right-click on them).</summary>
    public void RequestTalk(CharacterId id) => TalkRequested?.Invoke(id);

    /// <summary>The label beside the pointer over <paramref name="hovered"/>, or none.</summary>
    public void Hover(SimulationRunner runner, CharacterId? hovered, Vector2 pointer)
    {
        if (hovered is not { } id || !runner.Campaign.Characters.TryGetValue(id, out var character) || runner.Campaign.Port is not { } port)
        {
            _hover.Visible = false;
            return;
        }

        var person = runner.PersonOf(id);
        var known = KnownName(runner, id);
        _hoverName.Text = known;
        _hoverWhat.Text = character.Membership == Membership.Crew ? "Signed on, aboard the Garza"
            : known == character.Name && person is not null ? Capital(person.Occupation) : person?.Look ?? "";
        _hoverWhat.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _hoverWhat.CustomMinimumSize = new Vector2(known == character.Name ? 0 : 240, 0);
        var seeking = person?.Seeking is not null && !port.Hired.Contains(id) && !port.Gone.Contains(id);
        var talked = port.TalkedTo.Contains(id);
        _hoverState.Visible = character.Membership == Membership.Local && (seeking && talked || runner.RoomOf(id) is not null);
        _hoverState.Text = seeking && talked ? "Available for hire" : runner.RoomOf(id) is { } room ? $"Inside {room.Name}" : "";
        _hoverState.AddThemeColorOverride("font_color", seeking && talked ? Ui.Of(Severity.Positive) : Ui.InkSoft);
        _hoverHint.Text = character.Membership == Membership.Local && person is not null ? "Right-click to talk · click to look" : "Click to look";
        _hover.Visible = true;
        _hover.ResetSize();
        var size = _hover.Size;
        var screen = _root.GetViewportRect().Size;
        _hover.Position = new Vector2(Mathf.Min(pointer.X + 18, screen.X - size.X - 8), Mathf.Clamp(pointer.Y + 14, 8, screen.Y - size.Y - 8));
    }

    private void BuildDialogue()
    {
        _dialogue = Ui.Frame(Ui.SpaceL, Ui.SpaceM);
        _dialogue.AnchorLeft = 0.5f;
        _dialogue.AnchorRight = 0.5f;
        _dialogue.AnchorTop = 1;
        _dialogue.AnchorBottom = 1;
        _dialogue.OffsetLeft = -280;
        _dialogue.OffsetRight = 280;
        _dialogue.OffsetBottom = -Ui.AboveTabBar - 40;
        _dialogue.GrowVertical = Control.GrowDirection.Begin;
        _dialogue.Visible = false;
        _root.AddChild(_dialogue);
        var row = new HBoxContainer();
        _dialogue.AddChild(row);
        _dialogueText = Ui.Text("", Ui.TextBody + 1, Ui.Ink, 0);
        _dialogueText.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _dialogueText.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _dialogueText.CustomMinimumSize = new Vector2(500, 0);
        row.AddChild(_dialogueText);
        row.AddChild(Hud.CloseButton(() => _dialogue.Visible = false));
    }

    // ================================================================ Expedition screen: objectives, papers, journal

    private void BuildExpedition(VBoxContainer body)
    {
        _expedition = new VBoxContainer();
        _expedition.AddThemeConstantOverride("separation", Ui.SpaceM);
        body.AddChild(_expedition);
        _expedition.AddChild(Ui.Heading("Objectives"));
        _objectives = Ui.Text("", Ui.TextBody, Ui.Ink, 370);
        _expedition.AddChild(_objectives);
        var buttons = new HBoxContainer();
        _expedition.AddChild(buttons);
        buttons.AddChild(Ui.Button("Read the notices", "Walk to the Chamber's board on the terrace: berths wanted, passages, pardons", () => NoticesRequested?.Invoke()));
        buttons.AddChild(Ui.Button("Set sail", "Go aboard with the crew you have signed and sail", ConfirmSail));
        _expedition.AddChild(new HSeparator());
        _expedition.AddChild(Ui.Heading("Journal — people worth finding"));
        _journalList = new VBoxContainer();
        _journalList.AddThemeConstantOverride("separation", Ui.SpaceM);
        _expedition.AddChild(_journalList);
    }

    // Sailing short of stores is allowed, but it is a high-cost decision (§43): say so first.
    private void ConfirmSail()
    {
        if (_runner is not { } runner || runner.Campaign.Port is not { } port || runner.Content.Port is not { } rules)
        {
            return;
        }

        var (food, water) = runner.SupplyForecast();
        var worries = new List<string>();
        if (runner.HandsSignedOn < rules.MinimumCrew) worries.Add($"Only {runner.HandsSignedOn} of the {rules.MinimumCrew} hands she needs are signed on.");
        if (Math.Min(food, water) < 25) worries.Add($"The stores last about {Math.Floor(Math.Min(food, water)):0} days for {runner.HandsSignedOn + 1}; the crossing takes about 25.");
        if (worries.Count == 0)
        {
            SetSailRequested?.Invoke();
            return;
        }

        _confirmSail.DialogText = string.Join("\n", worries) + "\n\nSail anyway?";
        _confirmSail.PopupCentered();
    }

    private void RefreshExpedition(SimulationRunner runner)
    {
        var port = runner.Campaign.Port!;
        var rules = runner.Content.Port!;
        var hours = (rules.Departure.Tick - runner.Campaign.Clock.Tick) / (double)SimulationClock.TicksPerHour;
        var (food, water) = runner.SupplyForecast();
        _objectives.Text =
            $"Now: {(runner.HandsSignedOn < rules.MinimumCrew ? $"sign on {rules.MinimumCrew - runner.HandsSignedOn} more hands ({runner.HandsSignedOn} of {runner.BerthsAboard} berths taken)" : "stores and any last hands, then sail")}\n" +
            $"Expedition: sail with the convoy at dawn on day {rules.Departure.Day} — {(hours > 0 ? $"in {Math.Floor(hours):0} hours" : $"it has sailed; {rules.LateFeePerHalfDay} sueldos for every half day late")}\n" +
            "Charter: reach Punta Ceniza, learn what became of the factory, re-establish it and hold it\n\n" +
            $"Purse: {port.Funds} sueldos\nStores for {runner.HandsSignedOn + 1}: water ~{Math.Floor(water * 0.9):0}–{Math.Ceiling(water * 1.1):0} days, food ~{Math.Floor(food * 0.9):0}–{Math.Ceiling(food * 1.1):0} days";
        if (Expedition.Simulation.Port.ShipPreparation.Of(runner.Campaign, runner.Content) is { } preparation)
        {
            _objectives.Text += $"\n\nThe Garza — {Expedition.Simulation.Port.ShipPreparation.Describe(preparation.Stage)}\n{runner.DescribeStanding()}";
            if (preparation.OnQuay.Count > 0)
            {
                _objectives.Text += "\nOn the quay, going aboard: " + string.Join(", ", preparation.OnQuay.Select(s =>
                    $"{s.Count} {(s.Count == 1 ? s.Package : s.Package + "s")} of {runner.Content.Items[s.Item].Name.Split(" (")[0].ToLowerInvariant()}"));
            }
        }

        var signature = port.Leads.Count * 1000 + port.TalkedTo.Count * 31 + port.Hired.Count * 7 + port.Gone.Count;
        if (signature == _journalSignature)
        {
            return;
        }

        _journalSignature = signature;
        foreach (var child in _journalList.GetChildren())
        {
            child.QueueFree();
        }

        if (port.Leads.Count == 0)
        {
            _journalList.AddChild(Ui.Text("Nothing yet. Talk to people who see a lot of the waterfront (a landlady, a chandler, a priest, a guard), or read the Chamber's notices.", Ui.TextMeta, Ui.InkSoft, 370));
            return;
        }

        var leads = rules.AllLeads().ToDictionary(l => l.Lead.Id, l => l.Lead);
        foreach (var heard in port.Leads.AsEnumerable().Reverse())
        {
            var lead = leads[heard.LeadId];
            var about = runner.CharacterFor(lead.About);
            var (status, severity) = about is null ? ("", Severity.Information) : port.Hired.Contains(about.Id) ? ("Signed on", Severity.Positive)
                : port.Gone.Contains(about.Id) ? ("Gone from the port", Severity.Urgent)
                : port.TalkedTo.Contains(about.Id) ? ($"Found: you have spoken with {about.Name}", Severity.Positive)
                : ("Not yet found", Severity.Attention);
            var giver = runner.LeadGiver(lead.Id) is { } from ? KnownName(runner, from) : "the Chamber's board";
            var entry = new VBoxContainer();
            entry.AddThemeConstantOverride("separation", 1);
            entry.AddChild(Ui.Text($"\"{lead.Text}\"", Ui.TextBody, Ui.Ink, 370));
            entry.AddChild(Ui.Text($"Said to be: {lead.Where}.", Ui.TextMeta, Ui.InkSoft, 370));
            entry.AddChild(Ui.Text($"{Ui.IconOf(severity)} {status} · Rumored · from {giver}, {new SimulationClock(heard.Tick)}", Ui.TextMeta, Ui.Of(severity), 370));
            _journalList.AddChild(entry);
        }
    }

    // ================================================================ Cargo screen: the chandler

    private void BuildChandler(VBoxContainer body)
    {
        var section = new VBoxContainer();
        body.AddChild(section);
        body.MoveChild(section, 0);
        section.AddChild(Ui.Heading("Stores — delivered to the gangway"));
        // What the stores come to against the passage, so each purchase means something.
        _supplyLine = Ui.Text("", Ui.TextBody, Ui.Ink, 370);
        section.AddChild(_supplyLine);
        _onCredit = new CheckButton { Text = "Buy on credit, where they give it", FocusMode = Control.FocusModeEnum.None };
        section.AddChild(_onCredit);
        // One block per seller, built when the port's sellers are known (RefreshChandler).
        _lots = new VBoxContainer();
        _lots.AddThemeConstantOverride("separation", 2);
        section.AddChild(_lots);
        section.AddChild(new HSeparator());
    }

    private void RefreshChandler(SimulationRunner runner)
    {
        var rules = runner.Content.Port!;
        var port = runner.Campaign.Port!;
        // Feed the crew the Garza will sail with: everyone signed on, or every berth if more are coming.
        var aboard = runner.Campaign.Crew.Count();
        var sailing = Math.Max(aboard, runner.BerthsAboard + 1);
        var (food, water) = runner.SupplyForecast(sailing);
        var (low, high) = Expedition.Simulation.Scenarios.ExpeditionScenario.PassageDays;
        var least = Math.Min(food, water);
        var severity = least >= high ? Severity.Positive : least >= low ? Severity.Attention : Severity.Critical;
        _supplyLine.Text = $"{Ui.IconOf(severity)} For {sailing} aboard (every berth filled): water lasts {water:0} days, food {food:0}. "
            + $"The passage to the Ember Coast takes {low}–{high} days. "
            + (least >= high ? "Enough, with a margin for calms." : least >= low ? "Enough for a fair passage, not for a slow one." : "Not enough to reach the coast.");
        // Prices: the convoy buying, and what the port thinks of the Garza.
        var reference = rules.Goods.ToList().FindIndex(g => g.Seller is null && runner.Content.Items[g.Item].ThirstRelief > 0);
        var factor = reference >= 0 ? runner.PriceFactor(reference) : 1;
        var hours = (rules.Departure.Tick - runner.Campaign.Clock.Tick) / 60.0;
        if (factor >= 1.05)
        {
            _supplyLine.Text += hours <= rules.Prices.RiseHours
                ? $"\nPrices are up {(factor - 1) * 100:0}%: every ship in the convoy is buying."
                : $"\nPrices are up {(factor - 1) * 100:0}%: stock is running low.";
        }
        else if (factor <= 0.97)
        {
            _supplyLine.Text += $"\nThe port knows the Garza: {(1 - factor) * 100:0}% off.";
        }
        else if (hours > rules.Prices.RiseHours)
        {
            _supplyLine.Text += $"\nPrices will climb in the last {rules.Prices.RiseHours} hours before the convoy sails.";
        }

        _supplyLine.AddThemeColorOverride("font_color", Ui.Of(severity));
        var anyCredit = rules.Sellers.Any(s => runner.CreditLimit(s) > 0);
        _onCredit.Disabled = !anyCredit;
        _onCredit.TooltipText = anyCredit
            ? "Put it on the seller's account. Settle before sailing, or they will be waiting at the gangway."
            : "No one gives credit yet: the port must know the Garza better (hire hands, buy stores).";
        if (_lotButtons.Count != rules.Goods.Count)
        {
            BuildSellers(rules);
        }

        foreach (var seller in rules.Sellers)
        {
            var owed = port.Owed.GetValueOrDefault(seller.Id);
            var limit = runner.CreditLimit(seller);
            var (title, settle) = _accounts[seller.Id];
            title.Text = owed > 0 ? $"{seller.Name} — owed {owed}" : limit > 0 ? $"{seller.Name} — credit to {limit}" : seller.Name;
            settle.Visible = owed > 0;
            settle.Disabled = port.Funds < owed;
            settle.Text = $"Settle {owed}";
            var why = runner.WhyCannotInspect(seller);
            var look = _lookButtons[seller.Id];
            var judged = rules.Goods.Select((g, lot) => (g, lot)).Where(x => rules.SellerOf(x.g) == seller).All(x => port.Inspected.ContainsKey(x.lot));
            look.Disabled = why is not null || judged;
            look.TooltipText = judged ? "You have looked at everything they sell." : why ?? "Turn the goods over, taste, smell, tap the casks. A sharp eye sees more (perception).";
        }

        // How full the hold is (CREW_PROPOSAL §4): what is bought must be stowed.
        var room = runner.HoldRoom();
        var free = room is { } r ? r.Total - r.Used : double.MaxValue;
        _holdLine.Text = room is { } hold
            ? $"{Ui.IconOf(hold.Used / hold.Total >= 0.9 ? Severity.Attention : Severity.Information)} The hold is {hold.Used / hold.Total:P0} full. Water, timber, tools and seed all want the same room."
            : "";
        _holdLine.Visible = room is not null;

        var slung = port.Hammocks;
        _hammockLine.Text = slung == 0
            ? $"The Garza has berths for {rules.Berths}. Hammocks in the hold make room for more, but a crowded ship breeds fever and flux, and short tempers in a storm."
            : $"{slung} of {rules.MostHammocks} hammocks slung: berths for {runner.BerthsAboard}. More than {rules.Berths} aboard is crowded: fever and flux come easier, and tempers fray in a storm.";
        _hammock.Text = slung >= rules.MostHammocks ? "The hold will take no more hammocks" : $"Sling a hammock in the hold — {rules.HammockPrice} sueldos, one more berth";
        _hammock.Disabled = slung >= rules.MostHammocks || port.Funds < rules.HammockPrice || free < rules.BerthLitres;
        _hammock.TooltipText = port.Funds < rules.HammockPrice ? $"Only {port.Funds} sueldos left in the purse."
            : free < rules.BerthLitres ? "The hold is too full to sling another hammock."
            : $"Hammock, hooks and battens, and a carpenter's morning. It takes {rules.BerthLitres / (room?.Total ?? rules.HoldLitres):P0} of the hold from the stores.";

        for (var lot = 0; lot < rules.Goods.Count; lot++)
        {
            var goods = rules.Goods[lot];
            var item = runner.Content.Items[goods.Item];
            var left = port.Stock.GetValueOrDefault(lot);
            var days = runner.DaysOf(goods.Item, goods.Quantity, sailing);
            var verdict = port.Inspected.GetValueOrDefault(lot) switch
            {
                "good" => "  · looks sound",
                "fair" => "  · looks fair",
                "poor" => "  · looks poor",
                "unsure" => "  · could not tell",
                _ => "",
            };
            var button = _lotButtons[lot];
            var price = runner.PriceOf(lot);
            var trend = runner.PriceFactor(lot) switch { >= 1.03 => " ▲", <= 0.97 => " ▼", _ => "" };
            var seller = rules.SellerOf(goods);
            var credit = OnCredit && seller is not null && runner.CreditLeft(seller) >= price;
            var litres = runner.LotLitres(lot);
            var share = room is { } whole && whole.Total > 0 ? $", {Math.Max(1, Math.Round(litres / whole.Total * 100)):0}% of the hold" : "";
            var fits = litres <= free + 1e-9;
            button.Text = $"{goods.Quantity} {item.Name.ToLowerInvariant()} — {price} sueldos{trend}{(days > 0 ? $", +{days:0.#} days" : "")}{share}   ({left} left){verdict}";
            button.Disabled = left <= 0 || (!credit && port.Funds < price) || !fits;
            button.Modulate = port.Inspected.GetValueOrDefault(lot) == "poor" ? Ui.Of(Severity.Attention) : Colors.White;
            button.TooltipText = left <= 0 ? "Sold out: others bought the last of it."
                : !fits ? "No room in the hold for this: stow less of something else."
                : port.Funds < goods.Price ? $"Only {port.Funds} sueldos left in the purse."
                : port.Inspected.TryGetValue(lot, out var seen) && seen != "unsure" ? $"You looked: {goods.Looks}"
                : $"Carried aboard over the next hours. About {goods.SoldPerDay} of these sell to other ships each day. You have not judged it: look closely, or ask around.";
        }
    }

    // A heading, the seller's own claim and a "Look closely" button for each seller, then their lots.
    private void BuildSellers(Expedition.Simulation.Port.PortRules rules)
    {
        foreach (var child in _lots.GetChildren())
        {
            child.QueueFree();
        }

        _lotButtons.Clear();
        _lookButtons.Clear();
        _accounts.Clear();
        var buttons = new Button[rules.Goods.Count];

        // Room for more hands (CREW_PROPOSAL §2): the chandler slings hammocks in the hold.
        _lots.AddChild(Ui.Text("Room in the hold", Ui.TextBody, Ui.Brass, 0));
        _holdLine = Ui.Text("", Ui.TextMeta, Ui.Ink, 370);
        _lots.AddChild(_holdLine);
        _hammockLine = Ui.Text("", Ui.TextMeta, Ui.InkSoft, 370);
        _lots.AddChild(_hammockLine);
        _hammock = Ui.Button("", "", () => HammockRequested?.Invoke());
        _hammock.Alignment = HorizontalAlignment.Left;
        _lots.AddChild(_hammock);
        _lots.AddChild(new HSeparator());
        foreach (var seller in rules.Sellers)
        {
            var header = new HBoxContainer();
            header.AddThemeConstantOverride("separation", Ui.SpaceM);
            _lots.AddChild(header);
            var name = Ui.Text(seller.Name, Ui.TextBody, Ui.Brass, 0);
            name.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            header.AddChild(name);
            var id = seller.Id;
            var settle = Ui.Button("", "Pay what the Garza owes them, from the purse", () => SettleRequested?.Invoke(id));
            header.AddChild(settle);
            _accounts[seller.Id] = (name, settle);
            var look = Ui.Button("Look closely", "", () => InspectRequested?.Invoke(id));
            header.AddChild(look);
            _lookButtons[seller.Id] = look;
            if (seller.Says.Length > 0)
            {
                _lots.AddChild(Ui.Text($"\"{seller.Says}\"", Ui.TextMeta, Ui.InkSoft, 370));
            }

            for (var lot = 0; lot < rules.Goods.Count; lot++)
            {
                if (rules.SellerOf(rules.Goods[lot]) != seller)
                {
                    continue;
                }

                var index = lot;
                var button = Ui.Button("", "", () => BuyRequested?.Invoke(index));
                button.Alignment = HorizontalAlignment.Left;
                _lots.AddChild(button);
                buttons[lot] = button;
            }
        }

        _lotButtons.AddRange(buttons);

    }

    private Label _hammockLine = null!;
    private Button _hammock = null!;

    /// <summary>Have a hammock slung in the hold, for one more hand.</summary>
    public event Action? HammockRequested;

    /// <summary>Resets for a newly started or loaded campaign.</summary>
    public void Bind(SimulationRunner runner)
    {
        _runner = runner;
        _shown = null;
        _journalSignature = -1;
        Say("");
    }

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
