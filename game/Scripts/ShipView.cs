using Expedition.Simulation.World;
using Godot;

namespace Expedition.Game;

/// <summary>
/// Draws the ship around a location grid: a curved hull and bulwarks that follow the walkable deck,
/// planked deck, masts with yards and sails, standing rigging, a bowsprit, a raised stern with its
/// lantern, and fittings at the work spots (pump, galley fire, rope coils, the hull-repair stack).
/// One cell is one metre; grid X is world X and grid Y is world Z, with the bow at row 0 (D-006).
/// Purely visual: it holds no game state. Ship type and rig are placeholders until the hero ship is
/// approved (ART_BIBLE.md 6.1); the *Garza* is a caravel (SETTING.md 4).
/// </summary>
public partial class ShipView : Node3D
{
    private const float WallThickness = 0.14f;
    private const float KeelDepth = 2.35f;

    private static readonly Color HullWood = new(0.26f, 0.18f, 0.12f);
    private static readonly Color Wale = new(0.17f, 0.12f, 0.08f);
    // The painted strake under the rail: ochre, as the Garza's builders finished her.
    private static readonly Color Band = new(0.66f, 0.46f, 0.18f);
    private static readonly Color Red = new(0.5f, 0.16f, 0.11f);
    private static readonly Color Bottom = new(0.72f, 0.68f, 0.58f);
    private static readonly Color RailCap = new(0.42f, 0.31f, 0.2f);
    private static readonly Color Spar = new(0.36f, 0.26f, 0.17f);
    private static readonly Color Rope = new(0.33f, 0.27f, 0.19f);
    private static readonly Color Iron = new(0.2f, 0.2f, 0.21f);

    private readonly List<ShaderMaterial> _sails = [];
    private readonly List<(Node3D Sail, int Tier)> _squareSails = [];
    private readonly List<(Node3D Set, Node3D Stowed)> _lateens = [];
    private readonly List<Node3D> _furls = [];
    private readonly List<(OmniLight3D Light, StandardMaterial3D Glass)> _lanterns = [];
    private ShaderMaterial _deckMaterial = null!;
    private OmniLight3D? _galleyFire;
    private float[] _halfWidth = [];
    private LocationDefinition _location = null!;

    // The Garza's hull is a built model (tools/ship/build_ship.py): her outside, stem, transom, rudder and
    // poop. The view then draws only what is walked on and what moves: decks, inner bulwarks, rails,
    // masts, rigging, sails, lanterns.
    private const string HullModel = "res://Assets/Ship/garza.glb";
    private bool _modelled;
    private Node3D _damage = null!;
    private float _wear;
    private int _holes;
    private int _patches;
    private int _worstHoles;
    private readonly List<(Node3D Whole, Node3D Parted, List<Node3D> Ends)> _lines = [];
    private readonly List<Node3D> _braced = [];
    private readonly List<Node3D> _streamers = [];
    private float _brace;
    private float _stream;
    private Node3D? _topYard;
    private bool _struck;
    private Node3D? _topYardBroken;
    private Node3D? _topsail;
    private bool _sprung;
    private float _sternZ;

    /// <summary>The hull's centre line (world X) and its length from stem to stern.</summary>
    public float CentreX { get; private set; }

    /// <summary>Bow (smallest Z) and stern (largest Z) of the hull.</summary>
    public (float Bow, float Stern) Length { get; private set; }

    /// <summary>Widest half beam, for the wake.</summary>
    public float HalfBeam { get; private set; }

    /// <summary>The foot of the mainmast on deck (the middle mast of three), for staging events.</summary>
    public Vector3 MainmastFoot => _mastFeet.Count == 0 ? new Vector3(CentreX, 0, (Length.Bow + Length.Stern) / 2)
        : _mastFeet[_mastFeet.Count >= 3 ? 1 : _mastFeet.Count - 1];

    /// <summary>A place in the main shrouds on the near (starboard) side, <paramref name="height"/> above the deck.</summary>
    public Vector3 InMainShrouds(float height)
    {
        var foot = MainmastFoot;
        var x = CentreX + HalfBeam * 0.85f;
        return new Vector3(x, HeightAt(x, foot.Z + 0.6f) + height, foot.Z + 0.6f + height * 0.25f);
    }

    /// <summary>Builds the meshes for <paramref name="location"/>, replacing any earlier ones.</summary>
    public void Build(LocationDefinition location)
    {
        foreach (var child in GetChildren())
        {
            child.QueueFree();
        }

        _sails.Clear();
        _squareSails.Clear();
        _braced.Clear();
        _streamers.Clear();
        _lateens.Clear();
        _furls.Clear();
        _lanterns.Clear();
        _galleyFire = null;
        _wear = 0;
        _lines.Clear();
        _topYard = _topYardBroken = _topsail = null;
        _sprung = false;
        _holes = _patches = _worstHoles = 0;
        _damage = new Node3D { Name = "Damage" };
        AddChild(_damage);
        _location = location;
        _modelled = location.Id == "location.garza" && ResourceLoader.Exists(HullModel);
        MeasureHull(location);
        if (_modelled)
        {
            var model = GD.Load<PackedScene>(HullModel).Instantiate<Node3D>();
            model.Name = "HullModel";
            AddChild(model);
            foreach (var mesh in model.FindChildren("*", "MeshInstance3D", true, false).OfType<MeshInstance3D>())
            {
                mesh.MaterialOverride = SceneryMaterial.Shared;
            }
        }
        _breaks = new Node3D { Name = "Breaks" };
        AddChild(_breaks);
        BuildHull();
        BuildRaisedDecks(location);
        BuildDeckFittings(location);
        BuildStern();
        BuildMastsAndRigging(location);
        BuildSpotProps(location);
        BuildFittings(location);
        _deckMeshes = _batch.Commit(this).Where(m => m.MaterialOverride == _deckMaterial).ToList();
        BuildShipboardDressing();
        if (_modelled && _hatches.Count > 0)
        {
            BuildBoat();
        }

        if (_modelled)
        {
            // The poop's deck, drawn here rather than in the model, so the cutaway can show the cabin under it.
            var poop = new SurfaceTool();
            poop.Begin(Mesh.PrimitiveType.Triangles);
            for (var z = _sternZ; z < Length.Stern - 0.01f; z += 0.25f)
            {
                var zn = Mathf.Min(z + 0.25f, Length.Stern);
                var (w0, w1) = (HalfWidthAt(z) - WallThickness - 0.05f, HalfWidthAt(zn) - WallThickness - 0.05f);
                DeckQuad(poop, new(CentreX - w0, PoopDeck, z), new(CentreX + w0, PoopDeck, z), new(CentreX + w1, PoopDeck, zn), new(CentreX - w1, PoopDeck, zn));
            }

            poop.GenerateNormals();
            poop.GenerateTangents();
            var poopDeck = new MeshInstance3D { Name = "PoopDeck", Mesh = poop.Commit(), MaterialOverride = _deckMaterial };
            AddChild(poopDeck);
            _deckMeshes.Add(poopDeck);
        }

        if (location.Levels.Count > 0)
        {
            BuildBelow(location);
        }
    }

    // The poop deck's height above the waist (tools/ship/garza.json).
    private const float PoopDeck = 3.7f;

    private Node3D _breaks = null!;

    // ================================================================ below decks (docs/GARZA_INTERIOR.md)

    private Node3D? _below;
    private MeshInstance3D? _bilgeWater;
    private readonly List<(Node3D Node, int Order)> _casks = [];
    private readonly List<(Node3D Node, int Order)> _barrels = [];
    private readonly Dictionary<string, (Node3D Spurt, Node3D Plug)> _leakMarks = [];
    // The planking the cutaway takes away.
    private List<MeshInstance3D> _deckMeshes = [];
    private bool _cutaway;
    private float _holdFloor = -1.75f;

    /// <summary>Where a cell (or a point between cells) of the grid is drawn: a level below shifted back under the deck.</summary>
    public Vector3 Place(float x, float y)
    {
        var level = _location.LevelAt(new GridPosition(Mathf.RoundToInt(x), Mathf.RoundToInt(y)));
        return new Vector3(x + (level?.OffsetX ?? 0), HeightAt(x, y), y);
    }

    /// <summary>
    /// The cell below decks under the pointer, in the cutaway: each level is tried at each of its floor
    /// heights, the highest first, and the first walkable cell of that level found there is it.
    /// <paramref name="pointAt"/> gives the point under the pointer at a height, in the deck's own frame.
    /// </summary>
    public GridPosition? BelowCellAt(Func<float, Vector3?> pointAt)
    {
        var floors = new List<(LocationLevel Level, float Height)>();
        foreach (var level in _location.Levels)
        {
            for (var y = 0; y < _location.Height; y++)
            {
                for (var x = level.X0; x <= level.X1; x++)
                {
                    var cell = new GridPosition(x, y);
                    var height = (float)Math.Round(HeightAt(x, y), 2);
                    if (_location.IsWalkable(cell) && !floors.Contains((level, height)))
                    {
                        floors.Add((level, height));
                    }
                }
            }
        }

        foreach (var (level, height) in floors.OrderByDescending(f => f.Height))
        {
            if (pointAt(height) is not { } point)
            {
                continue;
            }

            var cell = new GridPosition(Mathf.RoundToInt(point.X - level.OffsetX), Mathf.RoundToInt(point.Z));
            if (cell.X >= level.X0 && cell.X <= level.X1 && cell.Y >= 0 && cell.Y < _location.Height && _location.IsWalkable(cell)
                && Mathf.Abs(HeightAt(cell.X, cell.Y) - height) < 0.3f)
            {
                return cell;
            }
        }

        return null;
    }

    /// <summary>Whether a cell is below decks (on another level), for showing who is down there.</summary>
    public bool IsBelow(GridPosition cell) => _location.LevelAt(cell) is not null;

    private void BuildBelow(LocationDefinition location)
    {
        _below = new Node3D { Name = "Below", Visible = false };
        AddChild(_below);
        var floor = new StandardMaterial3D { AlbedoColor = new Color(0.23f, 0.17f, 0.11f), Roughness = 0.95f };
        var lining = new StandardMaterial3D { AlbedoColor = new Color(0.33f, 0.24f, 0.16f), Roughness = 0.95f, CullMode = BaseMaterial3D.CullModeEnum.Disabled };
        var timber = new StandardMaterial3D { AlbedoColor = new Color(0.58f, 0.43f, 0.27f), Roughness = 0.9f };
        var hoop = new StandardMaterial3D { AlbedoColor = Iron, Roughness = 0.6f };
        var blanket = new[] { new Color(0.5f, 0.42f, 0.32f), new Color(0.42f, 0.3f, 0.26f), new Color(0.55f, 0.5f, 0.4f) };
        var hold = location.Levels.FirstOrDefault(l => l.Id == "hold");
        var caskOrder = 0;
        var barrelOrder = 0;
        for (var y = 0; y < location.Height; y++)
        {
            for (var x = 0; x < location.Width; x++)
            {
                var cell = new GridPosition(x, y);
                if (location.LevelAt(cell) is not { } level || location.Rows[y][x] == LocationDefinition.Blocked && !IsMastStep(location, cell))
                {
                    continue;
                }

                var at = Place(x, y);
                var inHold = level == hold;
                // The floor: planks over the ballast in the hold, the deck itself under the raised decks.
                _below.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(1f, 0.06f, 1f) }, MaterialOverride = inHold ? floor : timber, Position = at + new Vector3(0, -0.03f, 0) });
                if (location.Rows[y][x] != LocationDefinition.Fitting)
                {
                    continue;
                }

                // Stowage: cables forward, sails beside them, casks amidships, barrels aft of the mainmast,
                // the bread room's sacks and the powder kegs aft.
                if (y <= 1)
                {
                    AddBelow(new TorusMesh { InnerRadius = 0.12f, OuterRadius = 0.42f }, Plain(Rope), at + new Vector3(0, 0.1f, 0));
                    AddBelow(new TorusMesh { InnerRadius = 0.1f, OuterRadius = 0.36f }, Plain(Rope), at + new Vector3(0, 0.22f, 0));
                }
                else if (y <= 3)
                {
                    AddBelow(new BoxMesh { Size = new Vector3(0.8f, 0.5f, 0.9f) }, Plain(new Color(0.78f, 0.72f, 0.6f)), at + new Vector3(0, 0.25f, 0));
                }
                else if (y <= 12)
                {
                    var tier = new Node3D { Position = at };
                    _below.AddChild(tier);
                    foreach (var (dz, dy) in new[] { (-0.25f, 0.3f), (0.25f, 0.3f), (0f, 0.82f) })
                    {
                        tier.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 0.26f, BottomRadius = 0.26f, Height = 0.85f }, MaterialOverride = timber, Position = new Vector3(0, dy, dz), RotationDegrees = new Vector3(0, 0, 90) });
                        tier.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 0.27f, BottomRadius = 0.27f, Height = 0.04f }, MaterialOverride = hoop, Position = new Vector3(0.3f, dy, dz), RotationDegrees = new Vector3(0, 0, 90) });
                    }

                    _casks.Add((tier, caskOrder++));
                }
                else if (y <= 16)
                {
                    var barrels = new Node3D { Position = at };
                    _below.AddChild(barrels);
                    foreach (var dz in new[] { -0.22f, 0.22f })
                    {
                        barrels.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 0.2f, BottomRadius = 0.22f, Height = 0.6f }, MaterialOverride = timber, Position = new Vector3(0, 0.3f, dz) });
                    }

                    _barrels.Add((barrels, barrelOrder++));
                }
                else if (y == 18 || x - level.X0 < 4)
                {
                    // Biscuit in sacks and lined bins.
                    AddBelow(new BoxMesh { Size = new Vector3(0.8f, 0.55f, 0.8f) }, Plain(new Color(0.72f, 0.62f, 0.45f)), at + new Vector3(0, 0.28f, 0));
                }
                else
                {
                    // The powder kegs, small and black-hooped.
                    foreach (var dz in new[] { -0.2f, 0.2f })
                    {
                        AddBelow(new CylinderMesh { TopRadius = 0.15f, BottomRadius = 0.15f, Height = 0.35f }, Plain(new Color(0.25f, 0.2f, 0.16f)), at + new Vector3(0, 0.18f, dz));
                    }
                }
            }
        }

        // The hold's lining: the inside of her planking, from the floor up to the deck, along both sides.
        if (hold is not null)
        {
            var rows = Enumerable.Range(0, location.Height).Where(y => Enumerable.Range(hold.X0, hold.X1 - hold.X0 + 1).Any(x => location.Rows[y][x] != LocationDefinition.Blocked)).ToList();
            var (first, last) = (rows.Min() - 0.5f, rows.Max() + 0.5f);
            _holdFloor = (float)HeightAt(hold.X0 + 4, 10);
            for (var z = first; z < last - 0.01f; z += 0.5f)
            {
                var half = HalfWidthAt(z + 0.25f) - WallThickness - 0.05f;
                var depth = -HeightAt(hold.X0 + 4, Mathf.Clamp(z + 0.25f, 0, location.Height - 1));
                foreach (var side in new[] { -1f, 1f })
                {
                    _below.AddChild(new MeshInstance3D
                    {
                        Mesh = new BoxMesh { Size = new Vector3(0.06f, depth, 0.5f) }, MaterialOverride = lining,
                        Position = new Vector3(CentreX + side * (half - 0.25f * (depth / 1.75f)), -depth / 2f, z + 0.25f),
                        RotationDegrees = new Vector3(0, 0, side * 12),
                    });
                }
            }

            foreach (var z in new[] { first, last })
            {
                var half = HalfWidthAt(Mathf.Clamp(z, 0, location.Height - 1)) - WallThickness;
                _below.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(half * 1.6f, 1.6f, 0.08f) }, MaterialOverride = lining, Position = new Vector3(CentreX, -0.8f, z) });
            }

            // The bilge water: a sheet that rises from under the floor as the bilge fills.
            var water = new StandardMaterial3D { AlbedoColor = new Color(0.25f, 0.33f, 0.32f, 0.7f), Transparency = BaseMaterial3D.TransparencyEnum.Alpha, Roughness = 0.1f };
            _bilgeWater = new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(HalfBeam * 1.5f, 0.02f, last - first) }, MaterialOverride = water, Position = new Vector3(CentreX, _holdFloor - 0.1f, (first + last) / 2f) };
            _below.AddChild(_bilgeWater);
        }

        // Berths and their bedding; the sick berths with a bowl and a lantern; the cabin's table and chest.
        foreach (var spot in location.Spots.Where(s => location.LevelAt(s.Cell) is not null || s.Tasks.Contains("task.rest")))
        {
            var at = Place(spot.X, spot.Y);
            var node = location.LevelAt(spot.Cell) is null ? (Node3D)this : _below;
            if (spot.Tasks.Contains("task.rest") && location.LevelAt(spot.Cell) is not null)
            {
                node.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.7f, 0.12f, 1.7f) }, MaterialOverride = Plain(blanket[spot.Y % blanket.Length]), Position = at + new Vector3(0, 0.06f, 0) });
                if (spot.Sick)
                {
                    AddBelow(new CylinderMesh { TopRadius = 0.12f, BottomRadius = 0.08f, Height = 0.08f }, Plain(new Color(0.6f, 0.55f, 0.45f)), at + new Vector3(0.45f, 0.04f, -0.6f));
                }
            }

            if (spot.Reserved == "captain")
            {
                AddBelow(new BoxMesh { Size = new Vector3(1.4f, 0.06f, 0.8f) }, Plain(new Color(0.42f, 0.28f, 0.17f)), at + new Vector3(1.6f, 0.75f, 0));
                AddBelow(new BoxMesh { Size = new Vector3(1.1f, 0.01f, 0.65f) }, Plain(new Color(0.86f, 0.79f, 0.63f)), at + new Vector3(1.6f, 0.79f, 0));
                AddBelow(new BoxMesh { Size = new Vector3(0.8f, 0.5f, 0.45f) }, Plain(new Color(0.35f, 0.22f, 0.13f)), at + new Vector3(0.2f, 0.25f, 1f));
            }

            if (spot.Tasks.Contains("task.plug_leak"))
            {
                var mark = Place(spot.X, spot.Y);
                var outward = Mathf.Sign(mark.X - CentreX);
                var hull = new Vector3(CentreX + outward * (HalfWidthAt(spot.Y) - 0.6f), mark.Y + 0.6f, mark.Z);
                var spurt = new Node3D { Visible = false };
                _below.AddChild(spurt);
                var jet = new StandardMaterial3D { AlbedoColor = new Color(0.75f, 0.85f, 0.9f, 0.75f), Transparency = BaseMaterial3D.TransparencyEnum.Alpha };
                spurt.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 0.03f, BottomRadius = 0.12f, Height = 0.8f }, MaterialOverride = jet, Position = hull + new Vector3(-outward * 0.35f, -0.25f, 0), RotationDegrees = new Vector3(0, 0, outward * 60) });
                var plug = new Node3D { Visible = false };
                _below.AddChild(plug);
                plug.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.08f, 0.25f, 0.35f) }, MaterialOverride = Plain(new Color(0.78f, 0.7f, 0.5f)), Position = hull });
                _leakMarks[spot.Id] = (spurt, plug);
            }
        }

        // Lantern light below, warm and close: the hold lies in the hull's own shadow.
        foreach (var (z, y, range) in new[] { (2.5f, 1.2f, 4.5f), (10f, -0.6f, 6f), (15.5f, -0.6f, 5f), (20f, 1.1f, 4f), (24.6f, 3.0f, 3f) })
        {
            _below.AddChild(new OmniLight3D { Position = new Vector3(CentreX, y, z), LightColor = new Color(1f, 0.78f, 0.5f), LightEnergy = 1.6f, OmniRange = range, ShadowEnabled = false });
        }

        // The decks' beams, left where the planking is taken away: they keep each deck's place and height,
        // and their shadows fall into the hold so its depth can be read.
        var beam = new StandardMaterial3D { AlbedoColor = new Color(0.36f, 0.26f, 0.17f), Roughness = 0.9f };
        var centre = (location.MainWidth - 1) / 2f;
        for (var y = 0; y < location.Height; y++)
        {
            if (!Enumerable.Range(0, location.MainWidth).Any(x => location.IsWalkable(new GridPosition(x, y))))
            {
                continue;
            }

            var half = HalfWidthAt(y) - WallThickness;
            AddBelow(new BoxMesh { Size = new Vector3(half * 2f, 0.14f, 0.18f) }, beam, new Vector3(CentreX, HeightAt(centre, y) - 0.08f, y));
        }

        for (var z = _sternZ + 0.4f; z < Length.Stern - 0.2f; z += 0.8f)
        {
            AddBelow(new BoxMesh { Size = new Vector3((HalfWidthAt(z) - WallThickness) * 2f, 0.14f, 0.18f) }, beam, new Vector3(CentreX, PoopDeck - 0.08f, z));
        }

        // The carlings: two fore-and-aft timbers tying the beams, either side of the hatches.
        foreach (var side in new[] { -1f, 1f })
        {
            _below.AddChild(new MeshInstance3D
            {
                Mesh = new BoxMesh { Size = new Vector3(0.14f, 0.12f, location.Height - 2f) }, MaterialOverride = beam,
                Position = new Vector3(CentreX + side * 1.1f, -0.1f, (location.Height - 2f) / 2f),
            });
        }
    }

    private bool IsMastStep(LocationDefinition location, GridPosition cell) =>
        location.LevelAt(cell) is not null && new[] { cell with { X = cell.X - 1 }, cell with { X = cell.X + 1 } }.All(location.IsWalkable);

    private void AddBelow(Mesh mesh, Material material, Vector3 position) =>
        _below!.AddChild(new MeshInstance3D { Mesh = mesh, MaterialOverride = material, Position = position });

    /// <summary>
    /// The cutaway: the decks' planking and their breaks are taken away, leaving the beams, so the hold, the spaces under the
    /// raised decks and the cabin can be seen, with whoever is in them.
    /// </summary>
    public void SetCutaway(bool on)
    {
        if (_below is null || _cutaway == on)
        {
            return;
        }

        _cutaway = on;
        _below.Visible = on;
        _breaks.Visible = !on;
        foreach (var deck in _deckMeshes)
        {
            deck.Visible = !on;
        }
    }

    /// <summary>Whether the cutaway is showing what is below.</summary>
    public bool Cutaway => _cutaway;

    /// <summary>
    /// Below, as the voyage has it: the bilge water risen in the hold (0..100), the leaks by their places
    /// (spot ID to open, plugged or made good), and how much of the water and the food is left (0..1).
    /// </summary>
    public void ShowBelow(float bilge, IReadOnlyDictionary<string, int> leaks, float water, float food)
    {
        if (_below is null || !_cutaway)
        {
            return;
        }

        if (_bilgeWater is not null)
        {
            _bilgeWater.Position = _bilgeWater.Position with { Y = _holdFloor - 0.12f + Mathf.Clamp(bilge, 0, 100) / 100f * 1.7f };
            _bilgeWater.Visible = bilge > 2;
        }

        foreach (var (id, (spurt, plug)) in _leakMarks)
        {
            var state = leaks.TryGetValue(id, out var s) ? s : -1;
            spurt.Visible = state == 0;
            plug.Visible = state > 0;
        }

        // The stores go as they are used: the casks nearest the hatch first.
        var casks = Mathf.CeilToInt(Mathf.Clamp(water, 0, 1) * _casks.Count);
        foreach (var (node, order) in _casks)
        {
            node.Visible = order < casks;
        }

        var barrels = Mathf.CeilToInt(Mathf.Clamp(food, 0, 1) * _barrels.Count);
        foreach (var (node, order) in _barrels)
        {
            node.Visible = order < barrels;
        }
    }

    // The ship's boat, carried right way up on chocks over the main hatch (owner: "boat in waist"):
    // clinker-built, about 4.2 m, with thwarts and her oars laid in. Away while she is ashore.
    private Node3D? _boat;

    private void BuildBoat()
    {
        var hatch = _hatches.Aggregate(Vector3.Zero, (sum, h) => sum + h) / _hatches.Count;
        _boat = new Node3D { Name = "Boat", Position = new Vector3(hatch.X, 0.36f, hatch.Z) };
        AddChild(_boat);
        const float length = 4.2f, beam = 1.55f, depth = 0.62f;
        var planks = new StandardMaterial3D { AlbedoColor = new Color(0.5f, 0.36f, 0.22f), Roughness = 0.9f, CullMode = BaseMaterial3D.CullModeEnum.Disabled };
        var inside = new StandardMaterial3D { AlbedoColor = new Color(0.62f, 0.47f, 0.3f), Roughness = 0.9f, CullMode = BaseMaterial3D.CullModeEnum.Disabled };
        var vertices = new List<Vector3>();
        var normals = new List<Vector3>();
        const int stations = 14, strakes = 5;
        // Half-breadth and sheer along her: fine at the stem, fuller at the transom.
        Vector3 Point(int i, int k)
        {
            var t = i / (float)stations;
            var z = (t - 0.5f) * length;
            var fullness = Mathf.Sin(Mathf.Pi * Mathf.Clamp(t * 0.92f + 0.06f, 0, 1));
            var half = beam / 2 * Mathf.Pow(fullness, t < 0.5f ? 0.8f : 0.45f);
            var s = k / (float)strakes;
            var y = depth * s + 0.12f * Mathf.Pow(Mathf.Abs(t - 0.5f) * 2, 2) * s;
            // Each strake lapped a little outboard of the one below: clinker.
            var x = half * Mathf.Sin(s * Mathf.Pi / 2 * 0.95f + 0.05f) + (k % 2) * 0.012f;
            return new Vector3(x, y, z);
        }

        for (var side = -1; side <= 1; side += 2)
        {
            for (var i = 0; i < stations; i++)
            {
                for (var k = 0; k < strakes; k++)
                {
                    var a = Point(i, k); var b = Point(i + 1, k); var c = Point(i + 1, k + 1); var d = Point(i, k + 1);
                    Vector3 Side(Vector3 p) => new(p.X * side, p.Y, p.Z);
                    var normal = (Side(b) - Side(a)).Cross(Side(d) - Side(a)).Normalized() * side;
                    foreach (var p in new[] { a, b, c, a, c, d })
                    {
                        vertices.Add(Side(p));
                        normals.Add(normal);
                    }
                }
            }
        }

        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = vertices.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] = normals.ToArray();
        var shell = new ArrayMesh();
        shell.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        _boat.AddChild(new MeshInstance3D { Mesh = shell, MaterialOverride = planks });
        // Her transom, keel and gunwales; three thwarts; the oars laid along them; the chocks under her.
        var aft = Point(stations, strakes);
        _boat.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(aft.X * 2 + 0.05f, depth, 0.05f) }, MaterialOverride = planks, Position = new Vector3(0, depth / 2, length / 2) });
        _boat.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.08f, 0.08f, length) }, MaterialOverride = planks, Position = new Vector3(0, -0.02f, 0) });
        foreach (var z in new[] { -1.1f, 0f, 1.05f })
        {
            var t = z / length + 0.5f;
            var half = Point((int)(t * stations), strakes).X;
            _boat.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(half * 1.9f, 0.04f, 0.22f) }, MaterialOverride = inside, Position = new Vector3(0, depth * 0.72f, z) });
        }

        foreach (var x in new[] { -0.32f, -0.12f, 0.12f, 0.32f })
        {
            _boat.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.05f, 0.04f, 3.4f) }, MaterialOverride = inside, Position = new Vector3(x, depth * 0.78f, 0.1f) });
        }

        foreach (var z in new[] { -1.2f, 1.2f })
        {
            _boat.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(1.2f, 0.12f, 0.16f) }, MaterialOverride = Plain(Spar), Position = new Vector3(0, -0.05f, z) });
        }
    }

    /// <summary>Whether the ship's boat is aboard, on its chocks in the waist, or away (ashore, or lost).</summary>
    public void ShowBoat(bool aboard)
    {
        if (_boat is not null && _boat.Visible != aboard)
        {
            _boat.Visible = aboard;
        }
    }

    // The fittings on her 'o' cells (the guns, the capstan, the bell): props made with tools/props from
    // Artlist models, flat-shaded in the ship's palette. Guns run out through their ports; the bell
    // hangs by the rail at the forecastle break.
    private void BuildFittings(LocationDefinition location)
    {
        foreach (var fitting in location.Features.Where(f => f.Kind == "fitting"))
        {
            var path = $"res://Assets/Props/{fitting.Style}.glb";
            if (!ResourceLoader.Exists(path))
            {
                continue;
            }

            var x = (fitting.X0 + fitting.X1) / 2f;
            var z = (fitting.Y0 + fitting.Y1) / 2f;
            var side = x < CentreX - 0.5f ? -1f : x > CentreX + 0.5f ? 1f : 0f;
            var inner = HalfWidthAt(z) - WallThickness;
            var prop = GD.Load<PackedScene>(path).Instantiate<Node3D>();
            prop.Name = $"Fitting_{fitting.Style}_{fitting.X0}_{fitting.Y0}";
            switch (fitting.Style)
            {
                case "gun":
                    // Muzzle (the model's +z) out through the port.
                    x = CentreX + side * (inner - 0.62f);
                    prop.RotationDegrees = new Vector3(0, side * 90f, 0);
                    break;
                case "bell" when side != 0:
                    x = CentreX + side * (inner - 0.3f);
                    break;
                case "galley":
                    // Backed against the forecastle break, its open front (+z) to the cook; the fire lights the deck.
                    z -= 0.12f;
                    _galleyFire = new OmniLight3D { Position = new Vector3(x, HeightAt(x, z) + 0.9f, z + 0.3f), LightColor = new Color(1f, 0.6f, 0.3f), OmniRange = 3.5f };
                    AddChild(_galleyFire);
                    break;
            }

            prop.Position = new Vector3(x, HeightAt(Mathf.Round(x), z), z);
            AddChild(prop);
            foreach (var mesh in prop.FindChildren("*", "MeshInstance3D", true, false).OfType<MeshInstance3D>())
            {
                mesh.MaterialOverride = SceneryMaterial.Shared;
            }
        }
    }

    // Static parts of the ship (hull, fittings, spars, rigging) merged into a few meshes; the sails,
    // lanterns and fire stay separate because they change.
    private readonly MeshBatcher _batch = new();
    private readonly Dictionary<Color, StandardMaterial3D> _plain = [];

    /// <summary>
    /// Sets things that change with time: lantern light at night, the galley fire, and how see-through
    /// the sails are (they fade when the camera is close, so the crew stay visible).
    /// </summary>
    /// <param name="darkness">0 in daylight, 1 at full night.</param>
    /// <param name="sailOpacity">1 for solid sails.</param>
    /// <param name="time">Seconds, for flicker.</param>
    /// <param name="galleyLit">Whether someone is cooking.</param>
    /// <param name="seaState">0 calm .. 3 storm: topsails are furled from a gale, courses reefed in a storm.</param>
    /// <param name="delta">Seconds since the last frame, so sail changes take a moment.</param>
    /// <param name="furled">At her berth: every sail furled on its yard, the lateen stowed.</param>
    public void UpdateLook(float darkness, float sailOpacity, float time, bool galleyLit, float seaState = 1f, float delta = 0f, bool furled = false)
    {
        foreach (var (set, stowed) in _lateens)
        {
            set.Visible = !furled;
            stowed.Visible = furled;
        }

        foreach (var furl in _furls)
        {
            furl.Visible = furled;
        }

        // The ends of parted lines swing as she rolls.
        foreach (var (_, _, ends) in _lines)
        {
            for (var i = 0; i < ends.Count; i++)
            {
                var phase = i * 1.7f + ends[i].Position.Z;
                ends[i].Rotation = new Vector3(Mathf.Sin(time * 1.3f + phase) * 0.18f, 0, Mathf.Cos(time * 1.05f + phase) * 0.14f) * Mathf.Clamp(seaState, 0.4f, 2f);
            }
        }

        foreach (var (sail, tier) in _squareSails)
        {
            // A sprung yard carries no sail: the topsail went with it.
            sail.Visible = !furled && !((_sprung || _struck) && sail == _topsail);
            var set = furled ? 0.05f : tier == 1 ? Mathf.Clamp(1.9f - seaState * 0.75f, 0.08f, 1f) : Mathf.Clamp(2.3f - seaState * 0.65f, 0.4f, 1f);
            var scale = Mathf.Lerp(sail.Scale.Y, set, Mathf.Clamp(delta * 1.5f, 0, 1));
            sail.Scale = new Vector3(1, delta == 0 ? set : scale, furled ? 0.12f : Mathf.Lerp(0.3f, 1f, Mathf.Clamp(seaState, 0.2f, 1f)));
        }

        var flicker = 0.9f + 0.1f * Mathf.Sin(time * 11f) * Mathf.Sin(time * 4.3f);
        foreach (var (light, glass) in _lanterns)
        {
            light.LightEnergy = darkness * 2.2f * flicker;
            glass.EmissionEnergyMultiplier = 0.2f + darkness * 3f;
        }

        if (_galleyFire is not null)
        {
            _galleyFire.LightEnergy = galleyLit ? (0.6f + darkness * 1.5f) * flicker : 0f;
        }

        foreach (var sail in _sails)
        {
            sail.SetShaderParameter("opacity", sailOpacity);
        }
    }

    /// <summary>
    /// What the voyage has done to her, shown (ART_BIBLE.md 6.3): worn sails go thin, holed and ragged as
    /// the rigging falls; shot and strike damage to the hull shows as stove-in, splintered planks on her
    /// sides, one for every tenth of the hull lost, and those the carpenter has since made good stay as
    /// pale new planks. The simulation keeps the numbers; this only reads them.
    /// </summary>
    /// <param name="hull">Hull condition, 0..100.</param>
    /// <param name="rigging">Rigging condition, 0..100.</param>
    /// <param name="parted">Lines carried away in heavy weather, by number (VoyageState.PartedLines).</param>
    /// <param name="sprung">Whether the main topsail yard has been sprung (VoyageState.YardSprung).</param>
    /// <param name="struck">Whether the topmasts are struck for heavy weather: the topsail and its yard sent down.</param>
    public void ShowCondition(double hull, double rigging, IReadOnlySet<int>? parted = null, bool sprung = false, bool struck = false)
    {
        var wear = (float)Math.Clamp(1 - rigging / 100, 0, 1);
        if (Math.Abs(wear - _wear) > 0.004f)
        {
            _wear = wear;
            foreach (var sail in _sails)
            {
                sail.SetShaderParameter("wear", wear);
            }
        }

        // What squalls have carried away: parted lines, numbered in the order they are rigged, and the yard.
        for (var i = 0; i < _lines.Count; i++)
        {
            var gone = parted?.Contains(i) == true;
            _lines[i].Whole.Visible = !gone;
            _lines[i].Parted.Visible = gone;
        }

        _sprung = sprung;
        _struck = struck;
        if (_topYard is not null && _topYardBroken is not null)
        {
            // Struck for heavy weather, the topsail yard is sent down on deck: gone from aloft.
            _topYard.Visible = !_sprung && !_struck;
            _topYardBroken.Visible = _sprung;
        }

        var holes = (int)Math.Clamp(Math.Round((100 - hull) / 10), 0, Wounds.Length);
        _worstHoles = Math.Max(_worstHoles, holes);
        if (holes == _holes && _worstHoles == _patches + holes)
        {
            return;
        }

        _holes = holes;
        _patches = _worstHoles - holes;
        foreach (var child in _damage.GetChildren())
        {
            child.QueueFree();
        }

        // The worst wounds stay open longest: holes are the first of the list, patches the next.
        for (var i = 0; i < _worstHoles; i++)
        {
            AddWound(Wounds[i], open: i < holes);
        }
    }

    // Where the hull takes its wounds, in order: (side, row, height above the waterline).
    private static readonly (float Side, float Z, float Y)[] Wounds =
    [
        (1, 11.5f, 0.45f), (-1, 8.2f, 0.25f), (1, 15.6f, 0.1f), (-1, 13.4f, 0.55f), (1, 6.4f, 0.3f),
        (-1, 17.2f, 0.4f), (1, 9.4f, 0.0f), (-1, 4.8f, 0.5f), (1, 13.6f, 0.75f), (-1, 10.8f, 0.05f),
    ];

    private void AddWound((float Side, float Z, float Y) at, bool open)
    {
        var width = HalfWidthAt(at.Z) * 1.03f + 0.03f;
        var centre = new Vector3(CentreX + at.Side * width, at.Y, at.Z);
        var random = new Random((int)(at.Z * 100));
        if (!open)
        {
            // Made good: two lengths of new plank, paler than the weathered strakes, nailed over the hole.
            for (var k = 0; k < 2; k++)
            {
                WoundBox(centre + new Vector3(at.Side * 0.02f, k * 0.17f - 0.08f, (float)random.NextDouble() * 0.2f - 0.1f),
                    new Vector3(0.04f, 0.17f, 1.0f + k * 0.25f), new Color(0.62f, 0.5f, 0.34f));
            }

            return;
        }

        // Stove in: a dark hole, and splinters standing out round it.
        WoundBox(centre, new Vector3(0.05f, 0.4f, 0.75f), new Color(0.06f, 0.045f, 0.03f));
        for (var k = 0; k < 7; k++)
        {
            var angle = (float)(k * Math.Tau / 7 + random.NextDouble() * 0.5);
            var foot = centre + new Vector3(at.Side * 0.03f, Mathf.Sin(angle) * 0.23f, Mathf.Cos(angle) * 0.4f);
            var tip = foot + new Vector3(at.Side * (0.12f + (float)random.NextDouble() * 0.12f), Mathf.Sin(angle) * 0.08f, Mathf.Cos(angle) * (0.1f + (float)random.NextDouble() * 0.12f));
            var direction = tip - foot;
            _damage.AddChild(new MeshInstance3D
            {
                Mesh = new CylinderMesh { TopRadius = 0.004f, BottomRadius = 0.03f, Height = direction.Length(), RadialSegments = 4, Rings = 1 },
                MaterialOverride = Plain(new Color(0.7f, 0.58f, 0.4f)),
                Transform = new Transform3D(new Basis(new Quaternion(Vector3.Up, direction.Normalized())), (foot + tip) / 2f),
            });
        }
    }

    // A line that can part: drawn whole, and parted, with both ends hanging from where they are made
    // fast, slack, swinging.
    private void AddLine(Vector3 from, Vector3 to)
    {
        var whole = new Node3D();
        AddChild(whole);
        whole.AddChild(RopePiece(from, to));
        var parted = new Node3D { Visible = false };
        AddChild(parted);
        var ends = new List<Node3D>();
        var length = (to - from).Length();
        var at = 0.35f + 0.3f * (_lines.Count * 0.618f % 1f);
        foreach (var (end, share) in new[] { (from, at), (to, 1 - at) })
        {
            // Each end hangs straight down, as far as its share of the line, but not through the deck.
            var drop = Mathf.Clamp(Mathf.Min(length * share, end.Y - HeightAt(Mathf.Clamp(end.X, 0, _location.Width - 1), Mathf.Clamp(end.Z, 0, _location.Height - 1)) - 0.3f), 0.25f, 6f);
            var pivot = new Node3D { Position = end };
            parted.AddChild(pivot);
            pivot.AddChild(RopePiece(Vector3.Zero, new Vector3(0.05f, -drop, 0.08f)));
            // The frayed end: a little tuft of loose yarn.
            pivot.AddChild(new MeshInstance3D
            {
                Mesh = new CylinderMesh { TopRadius = 0.025f, BottomRadius = 0.06f, Height = 0.14f, RadialSegments = 5, Rings = 1 },
                MaterialOverride = Plain(new Color(0.62f, 0.52f, 0.36f)),
                Position = new Vector3(0.05f, -drop - 0.05f, 0.08f),
            });
            ends.Add(pivot);
        }

        _lines.Add((whole, parted, ends));
    }

    private MeshInstance3D RopePiece(Vector3 from, Vector3 to)
    {
        var direction = to - from;
        return new MeshInstance3D
        {
            Mesh = new CylinderMesh { TopRadius = 0.018f, BottomRadius = 0.018f, Height = direction.Length(), RadialSegments = 4, Rings = 1 },
            MaterialOverride = Plain(Rope),
            Transform = new Transform3D(new Basis(new Quaternion(Vector3.Up, direction.Normalized())), (from + to) / 2f),
        };
    }

    // A course yard: tapered to the arms, slung at the middle, with the blocks for its sheets and clews.
    private void AddCourseYard(Vector3 centre, float half)
    {
        var yard = new Node3D();
        AddChild(yard);
        foreach (var side in new[] { -1f, 1f })
        {
            yard.AddChild(SparPiece(centre, centre + new Vector3(side * half, 0, 0), 0.1f, 0.045f));
            yard.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.08f, 0.14f, 0.1f) }, MaterialOverride = Plain(Wale), Position = centre + new Vector3(side * (half - 0.18f), -0.06f, 0) });
            yard.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.1f, 0.16f, 0.1f) }, MaterialOverride = Plain(Wale), Position = centre + new Vector3(side * half * 0.5f, -0.12f, 0) });
        }

        yard.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.3f, 0.24f, 0.16f) }, MaterialOverride = Plain(Iron), Position = centre + new Vector3(0, 0, 0.12f) });
    }

    /// <summary>
    /// The wind on her: the yards braced round to it (square before the wind, sharp up close-hauled, the
    /// windward yardarm forward) and the flag and pennant streaming away from it, with the air her own way
    /// makes. <paramref name="relativeWind"/> is where the wind blows from, degrees clockwise from her bow;
    /// null at her berth, where the yards are squared and the colours hang astern.
    /// </summary>
    public void SetWind(float? relativeWind, float delta)
    {
        var brace = 0f;
        var stream = 0f;
        if (relativeWind is { } r)
        {
            var off = Mathf.Abs(Mathf.Wrap(r, -180f, 180f));
            brace = Mathf.Sign(Mathf.Wrap(r, -180f, 180f)) * Mathf.Min(40f, (180f - off) * 0.35f);
            var radians = Mathf.DegToRad(r);
            // Blowing towards the far side from where it comes, plus the headwind of her own way.
            stream = Mathf.RadToDeg(Mathf.Atan2(-Mathf.Sin(radians), Mathf.Cos(radians) + 0.5f));
        }

        var step = delta <= 0 ? 1f : Mathf.Clamp(delta * 0.6f, 0, 1);
        _brace = Mathf.Lerp(_brace, brace, step);
        _stream = Mathf.LerpAngle(Mathf.DegToRad(_stream), Mathf.DegToRad(stream), step) * 180f / Mathf.Pi;
        foreach (var braces in _braced)
        {
            braces.RotationDegrees = new Vector3(0, _brace, 0);
        }

        foreach (var streamer in _streamers)
        {
            streamer.RotationDegrees = new Vector3(0, _stream, 0);
        }
    }

    // The main topsail yard, whole and sprung. Sprung, it has snapped in the slings: each half still
    // hangs from its lift at the yardarm, the broken ends dropped towards the top, splintered.
    private void AddTopsailYard(Vector3 centre, float half)
    {
        _topYard = new Node3D();
        AddChild(_topYard);
        foreach (var side in new[] { -1f, 1f })
        {
            _topYard.AddChild(SparPiece(centre, centre + new Vector3(side * half, 0, 0), 0.07f, 0.035f));
        }

        _topYard.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.28f, 0.16f, 0.14f) }, MaterialOverride = Plain(Iron), Position = centre + new Vector3(0, 0, 0.12f) });
        _topYardBroken = new Node3D { Visible = false };
        AddChild(_topYardBroken);
        foreach (var (side, drop) in new[] { (-1f, 1.9f), (1f, 2.6f) })
        {
            var arm = centre + new Vector3(side * half, 0, 0);
            var broken = centre + new Vector3(side * 0.25f, -drop, side * 0.2f);
            _topYardBroken.AddChild(SparPiece(arm, broken, 0.035f, 0.065f));
            var along = (broken - arm).Normalized();
            for (var k = 0; k < 4; k++)
            {
                var spread = new Vector3(Mathf.Cos(k * 1.7f), 0, Mathf.Sin(k * 1.7f)) * 0.05f;
                _topYardBroken.AddChild(SparPiece(broken - along * 0.05f + spread, broken + along * (0.12f + k * 0.04f) + spread * 1.6f, 0.02f, 0.004f, new Color(0.7f, 0.58f, 0.4f)));
            }

            // The torn head of the topsail, still bent to the half-yard.
            var rag = new MeshInstance3D
            {
                Mesh = new QuadMesh { Size = new Vector2((broken - arm).Length() * 0.7f, 0.5f) },
                MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(0.8f, 0.74f, 0.62f), CullMode = BaseMaterial3D.CullModeEnum.Disabled, Roughness = 0.95f },
            };
            var mid = (arm + broken) / 2f + new Vector3(0, -0.28f, 0.08f);
            rag.Transform = new Transform3D(new Basis(new Vector3(0, 0, 1), Mathf.Atan2(broken.Y - arm.Y, broken.X - arm.X)), mid);
            _topYardBroken.AddChild(rag);
        }
    }

    private MeshInstance3D SparPiece(Vector3 from, Vector3 to, float r0, float r1, Color? colour = null)
    {
        var direction = to - from;
        // CylinderMesh's top is +Y: point it from 'from' to 'to'.
        return new MeshInstance3D
        {
            Mesh = new CylinderMesh { TopRadius = r1, BottomRadius = r0, Height = direction.Length(), RadialSegments = 8, Rings = 1 },
            MaterialOverride = Plain(colour ?? Spar),
            Transform = new Transform3D(new Basis(new Quaternion(Vector3.Up, direction.Normalized())), (from + to) / 2f),
        };
    }

    private void WoundBox(Vector3 position, Vector3 size, Color colour) =>
        _damage.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = size }, MaterialOverride = Plain(colour), Position = position });

    // Half beam per deck row: the deck's span (fittings included) plus the bulwark, so the hull hugs the deck.
    private void MeasureHull(LocationDefinition location)
    {
        _halfWidth = new float[location.Height];
        var lastWalkableRow = 0;
        var left = location.MainWidth;
        var right = 0;
        for (var y = 0; y < location.Height; y++)
        {
            var walkable = Enumerable.Range(0, location.MainWidth).Where(x => location.IsDeck(new GridPosition(x, y))).ToList();
            if (walkable.Count == 0)
            {
                continue;
            }

            lastWalkableRow = y;
            left = Math.Min(left, walkable.Min());
            right = Math.Max(right, walkable.Max());
            _halfWidth[y] = (walkable.Max() - walkable.Min()) / 2f + 0.5f + WallThickness;
        }

        for (var y = lastWalkableRow + 1; y < location.Height; y++)
        {
            _halfWidth[y] = _halfWidth[lastWalkableRow];
        }

        CentreX = (left + right) / 2f;
        _sternZ = lastWalkableRow + 0.5f;
        Length = (-1.9f, _sternZ + 1.9f);
        HalfBeam = _halfWidth.Max();
    }

    private float HalfWidthAt(float z)
    {
        if (z <= 0)
        {
            // The bow: from the first row's width to a sharp stem.
            var t = Mathf.Clamp((z - Length.Bow) / (0 - Length.Bow), 0, 1);
            return Mathf.Lerp(0.04f, _halfWidth[0], Mathf.Sin(t * Mathf.Pi / 2f));
        }

        var row = Mathf.Clamp(z, 0, _halfWidth.Length - 1);
        var below = (int)Mathf.Floor(row);
        var above = Math.Min(below + 1, _halfWidth.Length - 1);
        return Mathf.Lerp(_halfWidth[below], _halfWidth[above], row - below);
    }

    /// <summary>The deck's height at a point in cell coordinates: 0 in the waist, more on a raised deck or ladder.</summary>
    public float HeightAt(float x, float z)
    {
        foreach (var area in _location.Ground)
        {
            if (area.HeightAt(x, z) is { } height)
            {
                return (float)height;
            }
        }

        return 0f;
    }

    // How high the deck is at the ship's side in a row: what the bulwark there stands on.
    private float SideDeck(float z) => _location.Ground.Count == 0 ? 0f : HeightAt(CentreX - HalfWidthAt(z) + 0.8f, Mathf.Clamp(z, 0, _halfWidth.Length - 1));

    // Bulwark height above the waist: the sheer rises towards bow and stern, and over a raised deck the
    // bulwark stands a rail's height above it.
    private float BulwarkTop(float z)
    {
        var bow = 1f - Mathf.SmoothStep(-2f, 4f, z);
        var stern = Mathf.SmoothStep(_sternZ - 6f, _sternZ, z);
        var sheer = 0.7f + bow * 0.7f + stern * 0.45f;
        return _location.Ground.Count == 0 ? sheer : Mathf.Max(sheer, SideDeck(z) + 0.85f);
    }

    // The forecastle and quarterdeck: deck planking at their height over a stout front face, the
    // break's rail, and a ladder down where the ground ramps.
    private void BuildRaisedDecks(LocationDefinition location)
    {
        var tool = new SurfaceTool();
        tool.Begin(Mesh.PrimitiveType.Triangles);
        foreach (var area in location.Ground.Where(a => a.ToHeight is null && a.Height > 0.01 && a.X0 < location.MainWidth))
        {
            var h = (float)area.Height;
            var z0 = Mathf.Max(area.Y0 - 0.5f, Length.Bow);
            var z1 = Mathf.Min(area.Y1 + 0.5f, _sternZ);
            for (var z = z0; z < z1 - 0.01f; z += 0.25f)
            {
                var zn = Mathf.Min(z + 0.25f, z1);
                var (w0, w1) = (Mathf.Max(HalfWidthAt(z) - WallThickness, 0.02f), Mathf.Max(HalfWidthAt(zn) - WallThickness, 0.02f));
                DeckQuad(tool, new(CentreX - w0, h, z), new(CentreX + w0, h, z), new(CentreX + w1, h, zn), new(CentreX - w1, h, zn));
            }

            // The break: the face of the raised deck towards the waist, with its rail along the top.
            var breakZ = area.Y0 > 0 ? z0 : z1;
            var width = (HalfWidthAt(breakZ) - WallThickness) * 2f;
            // The break's face, on its own so the cutaway can take it away and show the space under the deck.
            _breaks.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(width, h, 0.1f) }, MaterialOverride = Plain(HullWood.Lightened(0.08f)), Position = new Vector3(CentreX, h / 2f, breakZ) });
            // The rail along the break stops either side of the ladder: a gap where it comes up.
            var ladder = location.Ground.FirstOrDefault(r => r.ToHeight is not null && (Mathf.Abs(r.Y0 - 0.5f - breakZ) < 0.6f || Mathf.Abs(r.Y1 + 0.5f - breakZ) < 0.6f));
            var (gapL, gapR) = ladder is null ? (CentreX, CentreX) : (ladder.X0 - 0.6f, ladder.X1 + 0.6f);
            var (left, right) = (CentreX - width / 2f, CentreX + width / 2f);
            foreach (var (from, to) in new[] { (left, gapL), (gapR, right) })
            {
                if (to - from < 0.1f)
                {
                    continue;
                }

                AddBox(new Vector3((from + to) / 2f, h + 0.5f, breakZ), new Vector3(to - from, 0.06f, 0.08f), RailCap);
                for (var x = from; x <= to + 0.01f; x += Mathf.Max((to - from) / 3f, 0.4f))
                {
                    AddBox(new Vector3(x, h + 0.25f, breakZ), new Vector3(0.07f, 0.5f, 0.07f), RailCap);
                }
            }
        }

        tool.GenerateNormals();
        tool.GenerateTangents();
        AddMesh(tool.Commit(), _deckMaterial);

        // Ladders where the deck ramps between levels: two stringers and steps.
        foreach (var ramp in location.Ground.Where(a => a.ToHeight is not null && a.X0 < location.MainWidth))
        {
            var (low, high) = ((float)Math.Min(ramp.Height, ramp.ToHeight!.Value), (float)Math.Max(ramp.Height, ramp.ToHeight.Value));
            var upAtStart = ramp.Height > ramp.ToHeight;
            var zLow = upAtStart ? ramp.Y1 + 0.5f : ramp.Y0 - 0.5f;
            var zHigh = upAtStart ? ramp.Y0 - 0.5f : ramp.Y1 + 0.5f;
            foreach (var x in new[] { ramp.X0 - 0.4f, ramp.X1 + 0.4f })
            {
                AddSpar(new Vector3(x, low, zLow), new Vector3(x, high, zHigh), 0.05f, Spar);
            }

            for (var t = 0.15f; t < 1f; t += 0.22f)
            {
                var z = Mathf.Lerp(zLow, zHigh, t);
                AddBox(new Vector3((ramp.X0 + ramp.X1) / 2f, Mathf.Lerp(low, high, t), z), new Vector3(ramp.X1 - ramp.X0 + 0.8f, 0.05f, 0.2f), Spar.Lightened(0.1f));
            }
        }
    }

    private void BuildHull()
    {
        // Cross-section from the gunwale (deck level) down to the keel, as fractions of half beam and depth.
        (float X, float Y, Color Colour)[] profile =
        [
            (1.00f, 0.00f, Band), (1.015f, -0.1f, Red), (1.03f, -0.18f, Wale), (1.03f, -0.32f, Wale), (1.02f, -0.5f, HullWood),
            (0.97f, -0.95f, HullWood), (0.93f, -1.08f, Bottom), (0.84f, -1.45f, Bottom), (0.62f, -1.88f, Bottom),
            (0.32f, -2.2f, Bottom), (0.0f, -KeelDepth, Bottom),
        ];

        var stations = Stations(Length.Bow, _modelled ? _sternZ : _sternZ + 0.6f, 0.25f);
        var hull = new SurfaceTool();
        hull.Begin(Mesh.PrimitiveType.Triangles);
        var deck = new SurfaceTool();
        deck.Begin(Mesh.PrimitiveType.Triangles);
        var walls = new SurfaceTool();
        walls.Begin(Mesh.PrimitiveType.Triangles);

        for (var i = 0; i + 1 < stations.Count; i++)
        {
            var (z0, z1) = (stations[i], stations[i + 1]);
            var (w0, w1) = (HalfWidthAt(z0), HalfWidthAt(z1));
            var (d0, d1) = (DepthScale(z0), DepthScale(z1));
            foreach (var side in new[] { -1f, 1f })
            {
                for (var j = 0; j + 1 < profile.Length; j++)
                {
                    var a = new Vector3(CentreX + side * w0 * profile[j].X, profile[j].Y * d0, z0);
                    var b = new Vector3(CentreX + side * w1 * profile[j].X, profile[j].Y * d1, z1);
                    var c = new Vector3(CentreX + side * w1 * profile[j + 1].X, profile[j + 1].Y * d1, z1);
                    var d = new Vector3(CentreX + side * w0 * profile[j + 1].X, profile[j + 1].Y * d0, z0);
                    if (!_modelled)
                    {
                        Quad(hull, a, b, c, d, profile[j].Colour, side < 0);
                    }
                }

                // Bulwark: outer face continues the hull up, inner face is set in by the wall thickness.
                var (t0, t1) = (BulwarkTop(z0), BulwarkTop(z1));
                var inner0 = Mathf.Max(w0 - WallThickness, 0.02f);
                var inner1 = Mathf.Max(w1 - WallThickness, 0.02f);
                if (!_modelled)
                {
                    Quad(walls, new(CentreX + side * w0, 0, z0), new(CentreX + side * w1, 0, z1),
                        new(CentreX + side * w1, t1, z1), new(CentreX + side * w0, t0, z0), HullWood, side > 0);
                }
                Quad(walls, new(CentreX + side * inner0, 0, z0), new(CentreX + side * inner1, 0, z1),
                    new(CentreX + side * inner1, t1, z1), new(CentreX + side * inner0, t0, z0), HullWood.Lightened(0.15f), side < 0);
                Quad(walls, new(CentreX + side * inner0, t0, z0), new(CentreX + side * inner1, t1, z1),
                    new(CentreX + side * w1, t1, z1), new(CentreX + side * w0, t0, z0), RailCap, side < 0);
            }

            // Deck between the bulwarks, with UVs in metres for the plank shader.
            var l0 = CentreX - Mathf.Max(w0 - WallThickness, 0.02f);
            var r0 = CentreX + Mathf.Max(w0 - WallThickness, 0.02f);
            var l1 = CentreX - Mathf.Max(w1 - WallThickness, 0.02f);
            var r1 = CentreX + Mathf.Max(w1 - WallThickness, 0.02f);
            DeckQuad(deck, new(l0, 0, z0), new(r0, 0, z0), new(r1, 0, z1), new(l1, 0, z1));
        }

        // Close the stern below the transom.
        // Hull and bulwarks in the shared scenery material: palette colours with photographed timber.
        // (With the Garza's model there is no generated outer hull.)
        if (!_modelled)
        {
            AddMesh(Finish(hull), SceneryMaterial.Shared);
        }

        AddMesh(Finish(walls), SceneryMaterial.Shared);
        _deckMaterial = new ShaderMaterial { Shader = GD.Load<Shader>("res://Shaders/deck.gdshader") };
        _deckMaterial.SetShaderParameter("planks", GD.Load<Texture2D>("res://Assets/Textures/wood_floor_deck/wood_floor_deck_diff_1k.jpg"));
        _deckMaterial.SetShaderParameter("planks_normal", GD.Load<Texture2D>("res://Assets/Textures/wood_floor_deck/wood_floor_deck_nor_gl_1k.jpg"));
        _deckMaterial.SetShaderParameter("planks_rough", GD.Load<Texture2D>("res://Assets/Textures/wood_floor_deck/wood_floor_deck_rough_1k.jpg"));
        deck.GenerateNormals();
        deck.GenerateTangents();
        AddMesh(deck.Commit(), _deckMaterial);

        // The test deck's small raised deck in the bows (the Garza's forecastle is in her deck plan).
        if (_modelled)
        {
            return;
        }

        var foreBack = -0.5f;
        var foreFront = Length.Bow + 0.5f;
        var foreWidth = HalfWidthAt((foreBack + foreFront) / 2f) * 2f;
        AddBox(new Vector3(CentreX, 0.65f, (foreBack + foreFront) / 2f), new Vector3(foreWidth, 1.3f, foreBack - foreFront), HullWood);
        AddBox(new Vector3(CentreX, 1.32f, (foreBack + foreFront) / 2f), new Vector3(foreWidth + 0.08f, 0.06f, foreBack - foreFront + 0.08f), RailCap);
        AddBox(new Vector3(CentreX, 1.05f, foreBack + 0.02f), new Vector3(foreWidth, 0.5f, 0.06f), Band);
        for (var i = 0; i <= 4; i++)
        {
            var x = CentreX - foreWidth / 2f + i * foreWidth / 4f;
            AddBox(new Vector3(x, 1.55f, foreBack), new Vector3(0.07f, 0.45f, 0.07f), RailCap);
        }

        AddBox(new Vector3(CentreX, 1.78f, foreBack), new Vector3(foreWidth, 0.05f, 0.07f), RailCap);

        // Stem post and bowsprit.
        AddSpar(new Vector3(CentreX, -1.6f, Length.Bow + 0.2f), new Vector3(CentreX, BulwarkTop(Length.Bow) + 0.15f, Length.Bow - 0.15f), 0.1f, HullWood);
        AddSpar(new Vector3(CentreX, 0.9f, 0.6f), new Vector3(CentreX, 2.6f, Length.Bow - 4.5f), 0.12f, Spar);
    }

    // The keel rises a little towards bow and stern.
    private float DepthScale(float z)
    {
        var t = Mathf.Clamp((z - Length.Bow) / (_sternZ + 0.6f - Length.Bow), 0, 1);
        return 0.72f + 0.28f * Mathf.Sin(t * Mathf.Pi);
    }

    // Hatch gratings and other fittings: non-walkable cells inside the deck that are not masts.
    private void BuildDeckFittings(LocationDefinition location)
    {
        for (var y = 0; y < location.Height; y++)
        {
            var walkable = Enumerable.Range(0, location.MainWidth).Where(x => location.IsWalkable(new GridPosition(x, y))).ToList();
            if (walkable.Count == 0)
            {
                continue;
            }

            for (var x = walkable.Min() + 1; x < walkable.Max(); x++)
            {
                var cell = new GridPosition(x, y);
                if (location.IsDeck(cell) || IsMast(location, cell))
                {
                    continue;
                }

                var hatch = location.IsWalkable(cell with { X = x - 1 }) != location.IsWalkable(cell with { X = x + 1 })
                    || !location.IsWalkable(cell with { X = x - 1 }) && !location.IsWalkable(cell with { X = x + 1 }) && location.Ground.Count > 0;
                if (hatch)
                {
                    // Hatch coaming with a grating on top.
                    _hatches.Add(new Vector3(x, HeightAt(x, y), y));
                    AddBox(new Vector3(x, 0.14f, y), new Vector3(1f, 0.28f, 1f), Spar);
                    AddBox(new Vector3(x, 0.285f, y), new Vector3(0.86f, 0.02f, 0.86f), new Color(0.12f, 0.09f, 0.07f));
                }
                else
                {
                    // Lashed water casks.
                    _caskGroups.Add(new Vector3(x, HeightAt(x, y), y));
                    AddCask(new Vector3(x - 0.2f, 0, y - 0.2f));
                    AddCask(new Vector3(x + 0.22f, 0, y + 0.15f));
                    AddCask(new Vector3(x - 0.15f, 0, y + 0.3f), small: true);
                }
            }
        }
    }

    private static bool IsMast(LocationDefinition location, GridPosition cell) =>
        !location.IsDeck(cell)
        && new[] { cell with { Y = cell.Y - 1 }, cell with { X = cell.X + 1 }, cell with { Y = cell.Y + 1 }, cell with { X = cell.X - 1 } }
            .All(location.IsWalkable);

    // A raised stern deck behind the walkable area, with the transom, windows and the stern lantern.
    private void BuildStern()
    {
        if (_modelled)
        {
            // The model has the stern; the lanterns stay here, on brackets at the poop rail (4.2 m), lit at night.
            foreach (var x in new[] { -0.55f, 0.55f })
            {
                AddSpar(new Vector3(CentreX + x * 0.6f, 4.2f, Length.Stern), new Vector3(CentreX + x, 4.7f, Length.Stern + 0.45f), 0.03f, Iron);
                AddLantern(new Vector3(CentreX + x, 4.85f, Length.Stern + 0.45f), large: true);
            }

            return;
        }

        var width = HalfWidthAt(_sternZ) * 2f;
        var depth = Length.Stern - _sternZ;
        var centre = new Vector3(CentreX, 0.75f, _sternZ + depth / 2f);
        AddBox(centre, new Vector3(width, 1.5f, depth), HullWood);
        AddBox(centre + new Vector3(0, 0.77f, 0), new Vector3(width + 0.1f, 0.06f, depth + 0.1f), RailCap);
        AddBox(centre + new Vector3(0, 0.45f, depth / 2f + 0.03f), new Vector3(width * 0.92f, 0.4f, 0.04f), Band);
        AddBox(new Vector3(CentreX, 0.2f, Length.Stern - 0.02f), new Vector3(width * 0.85f, 0.3f, 0.06f), Red);
        AddBox(new Vector3(CentreX, -0.6f, Length.Stern - 0.05f), new Vector3(width * 0.9f, 2.6f, 0.12f), HullWood.Darkened(0.15f));

        // Cabin door and windows facing the waist.
        AddBox(new Vector3(CentreX, 0.6f, _sternZ - 0.01f), new Vector3(0.7f, 1.2f, 0.04f), Wale);
        foreach (var x in new[] { -1.4f, 1.4f })
        {
            AddBox(new Vector3(CentreX + x, 0.85f, _sternZ - 0.01f), new Vector3(0.4f, 0.32f, 0.04f), new Color(0.1f, 0.09f, 0.08f));
        }

        // Rail posts around the stern deck.
        for (var i = 0; i <= 6; i++)
        {
            var x = CentreX - width / 2f + i * width / 6f;
            AddBox(new Vector3(x, 1.75f, Length.Stern - 0.1f), new Vector3(0.08f, 0.45f, 0.08f), RailCap);
        }

        AddBox(new Vector3(CentreX, 1.98f, Length.Stern - 0.1f), new Vector3(width, 0.06f, 0.08f), RailCap);

        // The poop: a second, narrower tier on the stern castle, its transom with windows, and the two
        // stern lanterns on their brackets; it is what makes her a ship in the harbour's skyline.
        var poopWidth = width * 0.86f;
        var poopDepth = depth * 0.8f;
        var poop = new Vector3(CentreX, 1.5f + 0.55f, Length.Stern - poopDepth / 2f);
        AddBox(poop, new Vector3(poopWidth, 1.1f, poopDepth), HullWood.Lightened(0.03f));
        AddBox(poop + new Vector3(0, 0.58f, 0), new Vector3(poopWidth + 0.1f, 0.06f, poopDepth + 0.1f), RailCap);
        AddBox(poop + new Vector3(0, 0.15f, poopDepth / 2f + 0.03f), new Vector3(poopWidth * 0.95f, 0.26f, 0.04f), Band);
        AddBox(new Vector3(CentreX, 2.0f, Length.Stern - poopDepth - 0.01f), new Vector3(0.6f, 0.9f, 0.04f), Wale);
        foreach (var x in new[] { -0.9f, -0.3f, 0.3f, 0.9f })
        {
            AddBox(new Vector3(CentreX + x * poopWidth / 2.2f, 1.0f, Length.Stern + 0.01f), new Vector3(0.32f, 0.38f, 0.05f), new Color(0.1f, 0.09f, 0.08f));
            AddBox(new Vector3(CentreX + x * poopWidth / 2.2f, 1.0f, Length.Stern + 0.04f), new Vector3(0.38f, 0.05f, 0.03f), Band);
        }

        for (var i = 0; i <= 5; i++)
        {
            var x = CentreX - poopWidth / 2f + i * poopWidth / 5f;
            AddBox(new Vector3(x, 2.85f, Length.Stern - 0.08f), new Vector3(0.07f, 0.45f, 0.07f), RailCap);
        }

        AddBox(new Vector3(CentreX, 3.08f, Length.Stern - 0.08f), new Vector3(poopWidth, 0.05f, 0.07f), RailCap);
        foreach (var x in new[] { -0.55f, 0.55f })
        {
            AddSpar(new Vector3(CentreX + x * 0.6f, 2.6f, Length.Stern), new Vector3(CentreX + x, 3.3f, Length.Stern + 0.45f), 0.03f, Iron);
            AddLantern(new Vector3(CentreX + x, 3.45f, Length.Stern + 0.45f), large: true);
        }

        // Tiller and rudder head.
        AddSpar(new Vector3(CentreX, 1.6f, Length.Stern - 0.3f), new Vector3(CentreX, 1.65f, Length.Stern - 2.0f), 0.05f, Spar);
        AddBox(new Vector3(CentreX, -0.8f, Length.Stern + 0.15f), new Vector3(0.18f, 2.8f, 0.5f), HullWood.Darkened(0.2f));
    }

    private void BuildMastsAndRigging(LocationDefinition location)
    {
        var masts = new List<Vector3>();
        for (var y = 0; y < location.Height; y++)
        {
            for (var x = 0; x < location.MainWidth; x++)
            {
                if (IsMast(location, new GridPosition(x, y)))
                {
                    masts.Add(new Vector3(x, 0, y));
                }
            }
        }

        masts.Sort((a, b) => a.Z.CompareTo(b.Z));
        _mastFeet.Clear();
        _mastFeet.AddRange(masts);
        // Three masts in the grid: the last is the mizzen, on the quarterdeck, lateen-rigged.
        Vector3? steppedMizzen = masts.Count >= 3 ? masts[^1] : null;
        if (steppedMizzen is not null)
        {
            masts.RemoveAt(masts.Count - 1);
        }

        for (var i = 0; i < masts.Count; i++)
        {
            masts[i] = masts[i] with { Y = HeightAt(masts[i].X, masts[i].Z) };
            // The mainmast (the second, or the only one) is the tallest.
            var main = i == Math.Min(1, masts.Count - 1);
            var height = main ? 12f : 9.5f;
            var beam = HalfWidthAt(masts[i].Z);
            AddMast(masts[i], height, beam, main, i == 0 && masts.Count > 1);
        }

        // Mizzen on the stern deck with a lateen sail.
        var mizzenFoot = steppedMizzen is { } stepped
            ? stepped with { Y = HeightAt(stepped.X, stepped.Z) }
            : new Vector3(CentreX, 2.6f, (_sternZ + Length.Stern) / 2f);
        var yardLow = mizzenFoot + new Vector3(0, 1.4f, 2.2f);
        var yardHigh = mizzenFoot + new Vector3(0, 7.6f, -3.2f);
        // The Garza's spars are in her model (tools/ship/build_ship.py); the sails and rigging stay here.
        if (!_modelled)
        {
            AddSpar(mizzenFoot, mizzenFoot + new Vector3(0, 6.5f, 0), 0.12f, Spar);
            AddSpar(yardLow, yardHigh, 0.06f, Spar);
        }

        AddLateenSail(yardLow, yardHigh, mizzenFoot + new Vector3(0, 0.6f, -0.9f));

        // Forestay from the foremast head to the bowsprit, and a stay between the masts.
        if (masts.Count > 0)
        {
            AddLine(masts[0] + new Vector3(0, 9f, 0), new Vector3(CentreX, 2.5f, Length.Bow - 4.2f));
        }

        if (masts.Count > 1)
        {
            AddLine(masts[1] + new Vector3(0, 11.5f, 0), masts[0] + new Vector3(0, 7.5f, 0));
            AddLine(masts[1] + new Vector3(0, 10f, 0), mizzenFoot + new Vector3(0, 5.5f, 0));
        }
    }

    private void AddMast(Vector3 foot, float height, float beam, bool main, bool fore)
    {
        if (!_modelled)
        {
            AddSpar(foot, foot + new Vector3(0, height, 0), main ? 0.2f : 0.16f, Spar);
        }

        // Fighting top on the mainmast.
        if (main && !_modelled)
        {
            AddMesh(new CylinderMesh { TopRadius = 0.55f, BottomRadius = 0.4f, Height = 0.35f }, Plain(Spar), foot + new Vector3(0, height * 0.72f, 0));
        }

        // Course yard and sail, plus a small topsail on the mainmast.
        // The yards and their sails swing together about the mast, braced round to the wind.
        var courseYard = height * (main ? 0.66f : 0.8f);
        var yardHalf = beam * (main ? 1.45f : 1.2f);
        var first = GetChildCount();
        AddCourseYard(foot + new Vector3(0, courseYard, 0), yardHalf);
        AddSquareSail(foot + new Vector3(0, courseYard, 0.15f), yardHalf * 1.9f, courseYard - 1.9f, belly: 1.2f, tier: 0);
        if (main)
        {
            var topYard = height * 0.9f;
            AddTopsailYard(foot + new Vector3(0, topYard, 0), yardHalf * 0.55f);
            AddSquareSail(foot + new Vector3(0, topYard, 0.1f), yardHalf * 1.05f, topYard - courseYard - 0.6f, belly: 0.6f, tier: 1);
            _topsail = _squareSails[^1].Sail;
        }

        var braces = new Node3D { Position = new Vector3(foot.X, 0, foot.Z) };
        foreach (var child in GetChildren().Skip(first).OfType<Node3D>().ToList())
        {
            RemoveChild(child);
            child.Position -= braces.Position;
            braces.AddChild(child);
        }

        AddChild(braces);
        _braced.Add(braces);
        if (main)
        {
            AddPennant(foot + new Vector3(0, height + 0.05f, 0));
        }

        // Shrouds: three a side from below the top down to the channel outside the hull, with ratlines
        // across them every half metre, the ladders the topmen go up by.
        var head = foot + new Vector3(0, height * 0.7f, 0);
        foreach (var side in new[] { -1f, 1f })
        {
            var points = new Vector3[3];
            for (var k = 0; k < 3; k++)
            {
                points[k] = new Vector3(CentreX + side * (beam + 0.12f), BulwarkTop(foot.Z) - 0.12f, foot.Z - 0.1f + k * 0.5f);
                // The middle shroud of each three can part (the ratlines are seized to the outer two).
                if (k == 1)
                {
                    AddLine(head, points[k]);
                }
                else
                {
                    AddRope(head, points[k]);
                }
            }

            // The channel: a plank standing out from the hull where the shrouds' deadeyes are set up.
            AddBox(new Vector3(CentreX + side * (beam + 0.08f), BulwarkTop(foot.Z) - 0.2f, foot.Z + 0.4f), new Vector3(0.22f, 0.07f, 1.6f), Wale);
            foreach (var point in points)
            {
                AddMesh(new SphereMesh { Radius = 0.07f, Height = 0.12f, RadialSegments = 6, Rings = 3 }, Plain(Wale), point + new Vector3(0, 0.15f, 0));
            }

            var rise = (head - points[1]).Length();
            for (var f = 0.5f / rise; f < 0.92f; f += 0.5f / rise)
            {
                AddSpar(points[0].Lerp(head, f), points[2].Lerp(head, f), 0.009f, Rope);
            }
        }

        // A flag at the foremast head, the Crown's red and gold.
        if (fore)
        {
            AddFlag(foot + new Vector3(0, height + 0.1f, 0), new Color(0.62f, 0.13f, 0.12f), new Color(0.85f, 0.7f, 0.25f));
        }

        AddLantern(foot + new Vector3(0, 2.4f, -0.25f), large: false);
        if (fore)
        {
            // Belaying rack at the foot of the foremast.
            AddBox(foot + new Vector3(0, 0.55f, -0.45f), new Vector3(0.9f, 0.08f, 0.12f), Spar);
        }
    }

    // A square sail hanging from a yard at <paramref name="top"/>, bellied forward (towards -z) by the wind from astern.
    // Tier 0 is a course, 1 a topsail: in heavy weather topsails are furled first, then courses reefed.
    private void AddSquareSail(Vector3 top, float width, float height, float belly, int tier)
    {
        var anchor = new Node3D { Position = top };
        AddChild(anchor);
        _squareSails.Add((anchor, tier));
        const int columns = 10;
        const int rows = 8;
        var tool = new SurfaceTool();
        tool.Begin(Mesh.PrimitiveType.Triangles);
        var points = new Vector3[columns + 1, rows + 1];
        for (var r = 0; r <= rows; r++)
        {
            for (var c = 0; c <= columns; c++)
            {
                var u = c / (float)columns;
                var v = r / (float)rows;
                var x = (u - 0.5f) * width * (1f - 0.08f * v);
                var y = -v * height;
                var z = -belly * Mathf.Sin(u * Mathf.Pi) * Mathf.Sin(Mathf.Clamp(v * 1.1f, 0, 1) * Mathf.Pi * 0.85f + 0.12f);
                points[c, r] = new Vector3(x, y, z);
            }
        }

        for (var r = 0; r < rows; r++)
        {
            for (var c = 0; c < columns; c++)
            {
                SailQuad(tool, points[c, r], points[c + 1, r], points[c + 1, r + 1], points[c, r + 1],
                    new Vector2(c / (float)columns, r / (float)rows), new Vector2((c + 1) / (float)columns, (r + 1) / (float)rows));
            }
        }

        AddSailMesh(tool, anchor);

        // Furled: the canvas gathered on top of the yard, fat in the bunt at the middle and thinning to
        // the yardarms, lumpy where it bulges between the gaskets that lash it, a little forward of the
        // yard and sagging at the bunt. Duller than set canvas: the folds are in shadow.
        var furl = new Node3D { Position = top + new Vector3(0, 0.02f, -0.06f), Visible = false };
        AddChild(furl);
        _furls.Add(furl);
        var length = width * 0.92f;
        var bunt = 0.1f + 0.03f * (1 - tier) + height * 0.008f;
        var gaskets = 6;
        float Radius(float u) =>
            bunt * (0.32f + 0.68f * (1 - Mathf.Pow(Mathf.Abs(u), 1.6f)))
            * (1 + 0.14f * Mathf.Abs(Mathf.Sin(u * Mathf.Pi * gaskets / 2f)));
        var roll = new SurfaceTool();
        roll.Begin(Mesh.PrimitiveType.Triangles);
        const int along = 36;
        const int around = 10;
        var ring = new Vector3[along + 1, around];
        var shade = new Color[along + 1, around];
        for (var i = 0; i <= along; i++)
        {
            var u = i / (float)along * 2 - 1;
            var r = Radius(u);
            var sag = -bunt * 0.35f * (1 - u * u);
            for (var k = 0; k < around; k++)
            {
                var a = k * Mathf.Tau / around;
                // Flattened a little, and resting on the yard rather than wrapped round it.
                ring[i, k] = new Vector3(u * length / 2f, r * 0.62f + sag + Mathf.Sin(a) * r * 0.8f, Mathf.Cos(a) * r);
                var fold = 0.9f + 0.1f * Mathf.Sin(u * 23f + k * 1.7f);
                var under = 0.78f + 0.22f * (0.5f + 0.5f * Mathf.Sin(a));
                shade[i, k] = new Color(0.74f, 0.69f, 0.58f) * (fold * under);
            }
        }

        for (var i = 0; i < along; i++)
        {
            for (var k = 0; k < around; k++)
            {
                var k2 = (k + 1) % around;
                foreach (var (ii, kk) in new[] { (i, k), (i + 1, k2), (i + 1, k), (i, k), (i, k2), (i + 1, k2) })
                {
                    roll.SetColor(shade[ii, kk]);
                    roll.AddVertex(ring[ii, kk]);
                }
            }
        }

        roll.GenerateNormals();
        furl.AddChild(new MeshInstance3D { Mesh = roll.Commit(), MaterialOverride = VertexColoured(0.95f) });
        var gasket = new StandardMaterial3D { AlbedoColor = Rope, Roughness = 0.9f };
        for (var g = 1; g < gaskets; g++)
        {
            var u = g / (float)gaskets * 2 - 1;
            var r = Radius(u) * 0.9f;
            furl.AddChild(new MeshInstance3D
            {
                Mesh = new TorusMesh { InnerRadius = r * 0.94f, OuterRadius = r * 1.06f, Rings = 10, RingSegments = 4 },
                MaterialOverride = gasket,
                Position = new Vector3(u * length / 2f, r * 0.62f / 0.9f - bunt * 0.35f * (1 - u * u), 0),
                RotationDegrees = new Vector3(0, 0, 90),
                Scale = new Vector3(1, 1, 0.8f),
            });
        }
    }

    private void AddLateenSail(Vector3 yardLow, Vector3 yardHigh, Vector3 tack)
    {
        const int steps = 8;
        var tool = new SurfaceTool();
        tool.Begin(Mesh.PrimitiveType.Triangles);
        for (var i = 0; i < steps; i++)
        {
            var t0 = i / (float)steps;
            var t1 = (i + 1) / (float)steps;
            var a = yardLow.Lerp(yardHigh, t0);
            var b = yardLow.Lerp(yardHigh, t1);
            var bulge = new Vector3(0.9f * Mathf.Sin(t0 * Mathf.Pi), 0, 0);
            var bulge1 = new Vector3(0.9f * Mathf.Sin(t1 * Mathf.Pi), 0, 0);
            var c = tack.Lerp(b, 0.15f) + bulge1 * 0.5f;
            var d = tack.Lerp(a, 0.15f) + bulge * 0.5f;
            SailQuad(tool, a, b, c, d, new Vector2(t0, 0), new Vector2(t1, 1));
        }

        // The sail as set, and as stowed: furled along its yard, shown at her berth.
        var set = new Node3D();
        AddChild(set);
        AddSailMesh(tool, set);
        var stowed = new Node3D { Visible = false };
        AddChild(stowed);
        var along = yardHigh - yardLow;
        var bundle = new MeshInstance3D
        {
            Mesh = new CylinderMesh { TopRadius = 0.08f, BottomRadius = 0.14f, Height = along.Length() * 0.8f, RadialSegments = 6, Rings = 1 },
            MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(0.8f, 0.76f, 0.66f), Roughness = 1f },
            Position = yardLow.Lerp(yardHigh, 0.45f) + new Vector3(0, -0.12f, 0),
            Quaternion = new Quaternion(Vector3.Up, along.Normalized()),
        };
        stowed.AddChild(bundle);
        _lateens.Add((set, stowed));
    }

    private void AddSailMesh(SurfaceTool tool, Node3D? parent = null)
    {
        tool.GenerateNormals();
        var material = new ShaderMaterial { Shader = GD.Load<Shader>("res://Shaders/sail.gdshader") };
        material.SetShaderParameter("seed", _sails.Count * 3.7f);
        material.SetShaderParameter("wear", _wear);
        _sails.Add(material);
        var instance = new MeshInstance3D { Mesh = tool.Commit(), MaterialOverride = material };
        (parent ?? this).AddChild(instance);
    }

    private static void SailQuad(SurfaceTool tool, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector2 uv0, Vector2 uv1)
    {
        var uvA = uv0;
        var uvB = new Vector2(uv1.X, uv0.Y);
        var uvC = uv1;
        var uvD = new Vector2(uv0.X, uv1.Y);
        tool.SetUV(uvA); tool.AddVertex(a);
        tool.SetUV(uvB); tool.AddVertex(b);
        tool.SetUV(uvC); tool.AddVertex(c);
        tool.SetUV(uvA); tool.AddVertex(a);
        tool.SetUV(uvC); tool.AddVertex(c);
        tool.SetUV(uvD); tool.AddVertex(d);
    }

    // A small square flag flying aft from a masthead: a field and a cross.
    private void AddFlag(Vector3 top, Color field, Color cross)
    {
        var flag = new Node3D { Position = top };
        AddChild(flag);
        _streamers.Add(flag);
        var material = new StandardMaterial3D { AlbedoColor = field, CullMode = BaseMaterial3D.CullModeEnum.Disabled, Roughness = 0.9f };
        flag.AddChild(new MeshInstance3D { Mesh = new QuadMesh { Size = new Vector2(1.3f, 0.85f) }, MaterialOverride = material, Position = new Vector3(0, -0.45f, 0.68f), RotationDegrees = new Vector3(0, 90, 0) });
        var bars = new StandardMaterial3D { AlbedoColor = cross, CullMode = BaseMaterial3D.CullModeEnum.Disabled, Roughness = 0.9f };
        flag.AddChild(new MeshInstance3D { Mesh = new QuadMesh { Size = new Vector2(1.3f, 0.14f) }, MaterialOverride = bars, Position = new Vector3(0.01f, -0.45f, 0.68f), RotationDegrees = new Vector3(0, 90, 0) });
        flag.AddChild(new MeshInstance3D { Mesh = new QuadMesh { Size = new Vector2(0.14f, 0.85f) }, MaterialOverride = bars, Position = new Vector3(0.01f, -0.45f, 0.68f), RotationDegrees = new Vector3(0, 90, 0) });
        AddSpar(top + new Vector3(0, -0.9f, 0), top + new Vector3(0, 0.15f, 0), 0.02f, Spar);
    }

    private void AddPennant(Vector3 top)
    {
        var tool = new SurfaceTool();
        tool.Begin(Mesh.PrimitiveType.Triangles);
        tool.SetColor(new Color(0.62f, 0.12f, 0.1f));
        tool.AddVertex(Vector3.Zero);
        tool.AddVertex(new Vector3(0.2f, -0.05f, 2.4f));
        tool.AddVertex(new Vector3(0, -0.45f, 0));
        tool.GenerateNormals();
        var material = VertexColoured(0.9f);
        material.CullMode = BaseMaterial3D.CullModeEnum.Disabled;
        var pennant = new Node3D { Position = top };
        AddChild(pennant);
        pennant.AddChild(new MeshInstance3D { Mesh = tool.Commit(), MaterialOverride = material });
        _streamers.Add(pennant);
    }

    private void BuildSpotProps(LocationDefinition location)
    {
        foreach (var spot in location.Spots)
        {
            var at = new Vector3(spot.X, HeightAt(spot.X, spot.Y), spot.Y);
            if (spot.Tasks.Contains("task.pump_bilge"))
            {
                AddSpar(at + new Vector3(0.35f, 0, 0), at + new Vector3(0.35f, 1.0f, 0), 0.09f, Spar);
                AddSpar(at + new Vector3(0.35f, 0.95f, 0), at + new Vector3(-0.15f, 1.15f, 0), 0.03f, Iron);
            }
            else if (spot.Tasks.Contains("task.cook") && !location.Features.Any(f => f is { Kind: "fitting", Style: "galley" }))
            {
                // Galley fire box: a sand-filled box with a hood.
                AddBox(at + new Vector3(0.45f, 0.35f, 0), new Vector3(0.6f, 0.7f, 0.8f), new Color(0.45f, 0.3f, 0.22f));
                AddBox(at + new Vector3(0.45f, 0.72f, 0), new Vector3(0.5f, 0.04f, 0.7f), new Color(0.9f, 0.45f, 0.15f), emissive: true);
                AddMesh(new CylinderMesh { TopRadius = 0.16f, BottomRadius = 0.18f, Height = 0.22f }, Plain(Iron), at + new Vector3(0.45f, 0.85f, 0));
                _galleyFire = new OmniLight3D { Position = at + new Vector3(0.45f, 1.1f, 0), LightColor = new Color(1f, 0.6f, 0.3f), OmniRange = 3.5f };
                AddChild(_galleyFire);
            }
            else if (spot.Tasks.Contains("task.repair_rigging"))
            {
                AddMesh(new TorusMesh { InnerRadius = 0.12f, OuterRadius = 0.28f }, Plain(Rope), at + new Vector3(0.4f, 0.05f, 0.25f));
                AddMesh(new TorusMesh { InnerRadius = 0.1f, OuterRadius = 0.22f }, Plain(Rope), at + new Vector3(0.4f, 0.13f, 0.25f));
            }
            else if (spot.Tasks.Contains("task.patch_hull"))
            {
                AddBox(at + new Vector3(0, 0.06f, 0.45f), new Vector3(0.3f, 0.06f, 1.6f), Spar.Lightened(0.2f));
                AddBox(at + new Vector3(0.05f, 0.12f, 0.45f), new Vector3(0.3f, 0.06f, 1.5f), Spar.Lightened(0.1f));
                AddMesh(new CylinderMesh { TopRadius = 0.15f, BottomRadius = 0.13f, Height = 0.3f }, Plain(new Color(0.08f, 0.07f, 0.06f)), at + new Vector3(0.4f, 0.15f, -0.3f));
            }
        }
    }

    private void AddLantern(Vector3 at, bool large)
    {
        var glass = new StandardMaterial3D
        {
            AlbedoColor = new Color(1f, 0.8f, 0.45f),
            EmissionEnabled = true,
            Emission = new Color(1f, 0.7f, 0.35f),
            EmissionEnergyMultiplier = 0.2f,
        };
        var size = large ? 0.32f : 0.18f;
        AddMesh(new BoxMesh { Size = new Vector3(size, size * 1.4f, size) }, glass, at);
        AddMesh(new CylinderMesh { TopRadius = 0.01f, BottomRadius = size * 0.7f, Height = size * 0.5f }, Plain(Iron), at + new Vector3(0, size, 0));
        var light = new OmniLight3D
        {
            Position = at,
            LightColor = new Color(1f, 0.72f, 0.4f),
            OmniRange = large ? 9f : 6f,
            OmniAttenuation = 1.4f,
            ShadowEnabled = false,
        };
        AddChild(light);
        _lanterns.Add((light, glass));
    }

    // What the voyage shows on deck (VOYAGE_EXPERIENCE §31): tarpaulins battened over the hatches and
    // lashings over the casks before a blow, clothes drying in the shrouds after one, and the deck wet
    // with rain and spray, dirtier as the ship goes unscrubbed.
    private readonly List<Vector3> _hatches = [];
    private readonly List<Vector3> _caskGroups = [];
    private readonly List<Vector3> _mastFeet = [];
    private Node3D? _tarps;
    private Node3D? _lashings;
    private Node3D? _laundry;
    private float _deckWet = -1;
    private float _deckGrime = -1;

    private void BuildShipboardDressing()
    {
        var canvas = new StandardMaterial3D { AlbedoColor = new Color(0.2f, 0.18f, 0.14f), Roughness = 0.75f };
        var batten = new StandardMaterial3D { AlbedoColor = new Color(0.42f, 0.3f, 0.18f), Roughness = 0.9f };
        var rope = new StandardMaterial3D { AlbedoColor = Rope, Roughness = 0.9f };
        _tarps = new Node3D { Name = "Tarpaulins", Visible = false };
        AddChild(_tarps);
        foreach (var hatch in _hatches)
        {
            // Tarred canvas over the coaming, its edges turned down and held by battens.
            _tarps.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(1.12f, 0.05f, 1.12f) }, MaterialOverride = canvas, Position = hatch + new Vector3(0, 0.31f, 0) });
            foreach (var side in new[] { -1f, 1f })
            {
                _tarps.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(1.14f, 0.2f, 0.04f) }, MaterialOverride = canvas, Position = hatch + new Vector3(0, 0.2f, side * 0.55f) });
                _tarps.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(1.16f, 0.06f, 0.06f) }, MaterialOverride = batten, Position = hatch + new Vector3(0, 0.16f, side * 0.58f) });
            }
        }

        _lashings = new Node3D { Name = "Lashings", Visible = false };
        AddChild(_lashings);
        foreach (var group in _caskGroups)
        {
            // Two lines crossed over the casks, set up to the deck.
            foreach (var (from, to) in new[] { (new Vector3(-0.55f, 0.02f, -0.5f), new Vector3(0.55f, 0.02f, 0.55f)), (new Vector3(0.55f, 0.02f, -0.5f), new Vector3(-0.55f, 0.02f, 0.55f)) })
            {
                var top = group + new Vector3(0, 0.66f, 0);
                LooseRope(_lashings, rope, group + from, top + from * 0.2f);
                LooseRope(_lashings, rope, top + from * 0.2f, top + to * 0.2f);
                LooseRope(_lashings, rope, top + to * 0.2f, group + to);
            }
        }

        _laundry = new Node3D { Name = "Laundry", Visible = false };
        AddChild(_laundry);
        if (_mastFeet.Count >= 2)
        {
            // A line from the fore shrouds to the main shrouds along the starboard side (the near one in the
            // usual view), shirts pegged on it below the sails.
            var fore = _mastFeet[0];
            var main = _mastFeet[1];
            var x = CentreX + HalfWidthAt((fore.Z + main.Z) / 2) * 0.72f;
            var a = new Vector3(x, HeightAt(x, fore.Z) + 1.9f, fore.Z + 0.6f);
            var b = new Vector3(x, HeightAt(x, main.Z) + 1.9f, main.Z - 0.6f);
            LooseRope(_laundry, rope, a, b);
            var colours = new[] { new Color(0.85f, 0.82f, 0.74f), new Color(0.55f, 0.32f, 0.24f), new Color(0.8f, 0.78f, 0.7f), new Color(0.35f, 0.38f, 0.48f), new Color(0.78f, 0.7f, 0.52f) };
            var count = (int)Math.Clamp(a.DistanceTo(b) / 0.7f, 3, 9);
            for (var i = 1; i <= count; i++)
            {
                var at = a.Lerp(b, i / (count + 1f));
                var cloth = new StandardMaterial3D { AlbedoColor = colours[i % colours.Length], Roughness = 0.95f, CullMode = BaseMaterial3D.CullModeEnum.Disabled };
                _laundry.AddChild(new MeshInstance3D { Mesh = new QuadMesh { Size = new Vector2(0.5f, 0.62f) }, MaterialOverride = cloth, Position = at + new Vector3(0, -0.32f, 0), RotationDegrees = new Vector3(0, 90, 0) });
            }
        }
    }

    private static void LooseRope(Node3D parent, Material material, Vector3 from, Vector3 to)
    {
        var direction = to - from;
        var length = direction.Length();
        if (length < 0.001f)
        {
            return;
        }

        parent.AddChild(new MeshInstance3D
        {
            Mesh = new CylinderMesh { TopRadius = 0.016f, BottomRadius = 0.016f, Height = length, RadialSegments = 5, Rings = 1 },
            MaterialOverride = material,
            Transform = new Transform3D(new Basis(new Quaternion(Vector3.Up, direction / length)), (from + to) / 2f),
        });
    }

    /// <summary>
    /// What the voyage shows on deck: hatches battened and cargo lashed for heavy weather, clothes drying
    /// after it, and the deck wet (0..1) and grimy (0..1).
    /// </summary>
    public void ShowShipboard(bool battened, bool lashed, bool laundry, float wet, float grime)
    {
        if (_tarps is not null) _tarps.Visible = battened;
        if (_lashings is not null) _lashings.Visible = lashed;
        if (_laundry is not null) _laundry.Visible = laundry;
        if (Mathf.Abs(wet - _deckWet) > 0.01f || Mathf.Abs(grime - _deckGrime) > 0.01f)
        {
            _deckWet = wet;
            _deckGrime = grime;
            _deckMaterial.SetShaderParameter("wetness", wet);
            _deckMaterial.SetShaderParameter("grime", grime);
        }
    }

    private void AddCask(Vector3 foot, bool small = false)
    {
        var radius = small ? 0.18f : 0.24f;
        var height = small ? 0.45f : 0.62f;
        AddMesh(new CylinderMesh { TopRadius = radius * 0.88f, BottomRadius = radius * 0.88f, Height = height }, Plain(new Color(0.48f, 0.34f, 0.2f)), foot + new Vector3(0, height / 2f, 0));
        foreach (var h in new[] { 0.15f, 0.85f })
        {
            AddMesh(new CylinderMesh { TopRadius = radius * 0.9f, BottomRadius = radius * 0.9f, Height = 0.04f }, Plain(Iron), foot + new Vector3(0, height * h, 0));
        }
    }

    private void AddRope(Vector3 from, Vector3 to) => AddSpar(from, to, 0.018f, Rope);

    // A cylinder between two points, for masts, yards and ropes.
    private void AddSpar(Vector3 from, Vector3 to, float radius, Color colour)
    {
        var direction = to - from;
        var length = direction.Length();
        if (length < 0.001f)
        {
            return;
        }

        var mesh = new CylinderMesh { TopRadius = radius * 0.85f, BottomRadius = radius, Height = length, RadialSegments = radius > 0.05f ? 12 : 5, Rings = 1 };
        _batch.AddColoured(mesh, new Transform3D(new Basis(new Quaternion(Vector3.Up, direction / length)), (from + to) / 2f), colour);
    }

    private void AddBox(Vector3 position, Vector3 size, Color colour, bool emissive = false)
    {
        if (emissive)
        {
            var glow = new StandardMaterial3D { AlbedoColor = colour, Roughness = 0.88f, EmissionEnabled = true, Emission = colour, EmissionEnergyMultiplier = 1.5f };
            AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = size }, MaterialOverride = glow, Position = position });
            return;
        }

        _batch.AddColoured(new BoxMesh { Size = size }, new Transform3D(Basis.Identity, position), colour);
    }

    private void AddMesh(Mesh mesh, Material material, Vector3? position = null) =>
        _batch.Add(mesh, new Transform3D(Basis.Identity, position ?? Vector3.Zero), material);

    private StandardMaterial3D Plain(Color colour)
    {
        if (!_plain.TryGetValue(colour, out var material))
        {
            material = new StandardMaterial3D { AlbedoColor = colour, Roughness = 0.88f };
            _plain[colour] = material;
        }

        return material;
    }

    private static StandardMaterial3D VertexColoured(float roughness) => new() { VertexColorUseAsAlbedo = true, VertexColorIsSrgb = true, Roughness = roughness };

    private static List<float> Stations(float from, float to, float step)
    {
        var stations = new List<float>();
        for (var z = from; z < to; z += step)
        {
            stations.Add(z);
        }

        stations.Add(to);
        return stations;
    }

    // Two triangles; <paramref name="flip"/> reverses the winding so both sides of the hull face outwards.
    private static void Quad(SurfaceTool tool, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color colour, bool flip)
    {
        tool.SetColor(colour with { A = SceneryMaterial.SurfaceOf(colour) });
        if (flip)
        {
            tool.AddVertex(a); tool.AddVertex(c); tool.AddVertex(b);
            tool.AddVertex(a); tool.AddVertex(d); tool.AddVertex(c);
        }
        else
        {
            tool.AddVertex(a); tool.AddVertex(b); tool.AddVertex(c);
            tool.AddVertex(a); tool.AddVertex(c); tool.AddVertex(d);
        }
    }

    private static void DeckQuad(SurfaceTool tool, Vector3 a, Vector3 b, Vector3 c, Vector3 d)
    {
        foreach (var vertex in new[] { a, b, c, a, c, d })
        {
            tool.SetUV(new Vector2(vertex.X, vertex.Z));
            tool.AddVertex(vertex);
        }
    }

    private static ArrayMesh Finish(SurfaceTool tool)
    {
        tool.GenerateNormals();
        return tool.Commit();
    }
}
