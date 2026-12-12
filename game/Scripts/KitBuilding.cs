using Godot;

namespace Expedition.Game;

/// <summary>
/// A house assembled from the Medieval Village MegaKit's modular pieces (Quaternius, CC0; in
/// Assets/Buildings/MegaKit), in place of one built from boxes. The kit is laid out on a 2 m grid: each
/// wall piece is 2 m wide and a storey (3 m) high, its outer face toward +Z, with the window, shutters or
/// door set into its opening as separate pieces. A house's front and sides are laid out in whole pieces at
/// their own width, with narrow plain strips at the ends taking up what is left, so windows and doors are
/// never stretched. The roof runs along the street, its gables at the sides. On by default; --kit=off
/// builds the old houses from boxes. See docs/BUILDINGS_KIT.md.
/// </summary>
public static class KitBuilding
{
    private const string Kit = "res://Assets/Buildings/MegaKit/glTF/";
    private const float Piece = 2f, Storey = 3f;
    private static readonly Dictionary<string, PackedScene?> Scenes = [];

    // The roofs the kit has, by footprint (across, deep).
    private static readonly (int Across, int Deep)[] Roofs = [(4, 4), (4, 6), (4, 8), (6, 6), (6, 8), (6, 10), (8, 8), (8, 10)];

    /// <summary>True when ordinary houses are built from the kit (the default).</summary>
    public static bool Enabled { get; set; } = true;

    /// <summary>With the kit on, only every other house is built from the kit, to compare them side by side.</summary>
    public static bool Alternate { get; set; }

    private static int _asked;

    /// <summary>Whether this house is to be built from the kit.</summary>
    public static bool Take() => Enabled && Available && (!Alternate || _asked++ % 2 == 0);

    /// <summary>Whether the kit's files are in the game.</summary>
    public static bool Available => ResourceLoader.Exists(Kit + "Wall_Plaster_Straight.gltf");

    /// <summary>
    /// Builds a house filling <paramref name="left"/>..<paramref name="right"/> by
    /// <paramref name="back"/>..<paramref name="front"/>, its front to the south (+Z), of so many storeys
    /// on ground at <paramref name="baseHeight"/>. <paramref name="seed"/> picks among the kit's variants.
    /// </summary>
    public static Node3D House(float left, float right, float back, float front, int storeys, float storeyHeight, float baseHeight, bool brick, int seed)
    {
        var house = new Node3D { Name = "KitHouse" };
        var along = Layout(left, right);
        var sides = Layout(back, front);
        var lift = storeyHeight / Storey;
        var rng = new RandomNumberGenerator { Seed = (ulong)seed };
        var door = along.Count(p => !p.Strip) / 2;

        for (var s = 0; s < storeys; s++)
        {
            var y = baseHeight + s * storeyHeight;
            // The front, to the south: the street door in the middle of the ground floor, windows elsewhere.
            var i = 0;
            foreach (var (x, width, strip) in along)
            {
                var at = new Vector3(x, y, front);
                var plain = s == 0 ? (brick ? "Wall_UnevenBrick_Straight" : "Wall_Plaster_Straight_Base") : "Wall_Plaster_Straight";
                if (strip)
                {
                    Add(house, plain, at, 0, width / Piece, lift);
                    continue;
                }

                var k = width / Piece;
                if (s == 0 && i == door)
                {
                    Add(house, brick ? "Wall_UnevenBrick_Door_Round" : "Wall_Plaster_Door_Round", at, 0, k, lift);
                    Add(house, "DoorFrame_Round_Brick", at, 0, k, lift);
                    Add(house, "Door_1_Round", at + new Vector3(-0.53f * k, 0, 0), 0, k, lift);
                }
                else if (s == 0)
                {
                    Add(house, brick ? "Wall_UnevenBrick_Window_Wide_Flat" : "Wall_Plaster_Straight_Base", at, 0, k, lift);
                    if (brick)
                    {
                        Add(house, "Window_Wide_Flat1", at, 0, k, lift);
                    }
                }
                else
                {
                    var round = rng.Randf() < 0.3f;
                    Add(house, round ? "Wall_Plaster_Window_Thin_Round" : "Wall_Plaster_Window_Wide_Flat", at, 0, k, lift);
                    Add(house, round ? "Window_Thin_Round1" : "Window_Wide_Flat1", at, 0, k, lift);
                    Add(house, round ? "WindowShutters_Thin_Round_Open" : "WindowShutters_Wide_Flat_Open", at, 0, k, lift);
                    if (s == 1 && i == door && along.Count(p => !p.Strip) >= 3 && rng.Randf() < 0.5f)
                    {
                        Add(house, "Balcony_Simple_Straight", at, 0, k, lift);
                    }
                }

                i++;
            }

            // The back, to the north, plain.
            foreach (var (x, width, _) in along)
            {
                Add(house, "Wall_Plaster_Straight", new Vector3(x, y, back), 180, width / Piece, lift);
            }

            // The sides: the east one faces the camera, so it has a window above the ground floor.
            var middle = sides.Count / 2;
            for (var j = 0; j < sides.Count; j++)
            {
                var (z, width, strip) = sides[j];
                var window = s > 0 && !strip && j == middle;
                var plain = s == 0 ? "Wall_Plaster_Straight_Base" : "Wall_Plaster_Straight";
                Add(house, window ? "Wall_Plaster_Window_Wide_Flat" : plain, new Vector3(right, y, z), 90, width / Piece, lift);
                if (window)
                {
                    Add(house, "Window_Wide_Flat1", new Vector3(right, y, z), 90, width / Piece, lift);
                    Add(house, "WindowShutters_Wide_Flat_Open", new Vector3(right, y, z), 90, width / Piece, lift);
                }

                Add(house, plain, new Vector3(left, y, z), -90, width / Piece, lift);
            }

            // The corners, dressed.
            foreach (var (cx, cz) in new[] { (left, front), (right, front), (left, back), (right, back) })
            {
                Add(house, s == 0 ? "Corner_Exterior_Brick" : "Corner_Exterior_Wood", new Vector3(cx, y, cz), 0, 1, lift);
            }
        }

        // The roof: the kit's nearest in size, turned a quarter so its ridge runs along the street and its
        // gables are at the sides (the kit's own roofs slope across X and have their gables at the Z ends).
        var wide = right - left;
        var depth = front - back;
        var (roofAcross, roofDeep) = Roofs.OrderBy(r => Mathf.Abs(r.Across - depth) + Mathf.Abs(r.Deep - wide)).First();
        var eave = baseHeight + storeys * storeyHeight;
        var centre = new Vector3((left + right) / 2f, eave, (back + front) / 2f);
        if (Add(house, $"Roof_RoundTiles_{roofAcross}x{roofDeep}", centre, 90, 1, 1) is { } roof)
        {
            roof.Scale = new Vector3(depth / roofAcross, 1, wide / roofDeep);
        }

        // The gable ends, brick, filled at either side.
        var gable = roofAcross switch { <= 4 => 4, <= 6 => 6, _ => 8 };
        foreach (var (x, yaw) in new[] { (right, 90f), (left, -90f) })
        {
            if (Add(house, $"Roof_Front_Brick{gable}", new Vector3(x, eave, centre.Z), yaw, 1, 1) is { } end)
            {
                end.Scale = new Vector3(depth / gable, 1, 1);
            }
        }

        // A chimney standing up through the ridge.
        if (rng.Randf() < 0.6f)
        {
            var ridge = roofAcross switch { <= 4 => 3.7f, <= 6 => 4.9f, _ => 6f };
            Add(house, "Prop_Chimney", new Vector3(right - 1.2f, eave + ridge - 1.4f, centre.Z - 0.5f), 0, 1, 1);
        }

        return house;
    }

    /// <summary>
    /// A wall from <paramref name="from"/> to <paramref name="to"/> laid out in whole pieces at their own
    /// width, centred, with a narrow plain strip at each end for what is left; a wall within a few
    /// centimetres of whole pieces has its pieces stretched that little instead. Gives each part's centre
    /// along the wall, its width, and whether it is a strip.
    /// </summary>
    public static List<(float At, float Width, bool Strip)> Layout(float from, float to)
    {
        var length = to - from;
        var whole = Mathf.Max(1, Mathf.FloorToInt(length / Piece));
        var rest = length - whole * Piece;
        var parts = new List<(float, float, bool)>();
        if (rest < 0.3f)
        {
            var width = length / whole;
            for (var i = 0; i < whole; i++)
            {
                parts.Add((from + (i + 0.5f) * width, width, false));
            }

            return parts;
        }

        var strip = rest / 2f;
        parts.Add((from + strip / 2f, strip, true));
        for (var i = 0; i < whole; i++)
        {
            parts.Add((from + strip + (i + 0.5f) * Piece, Piece, false));
        }

        parts.Add((to - strip / 2f, strip, true));
        return parts;
    }

    // One of the kit's pieces, set at a place along a wall facing out (yaw 0 = south, 90 = east), stretched
    // along the wall and lifted to the storey's height.
    private static Node3D? Add(Node3D house, string piece, Vector3 at, float yaw, float stretch, float lift)
    {
        if (!Scenes.TryGetValue(piece, out var scene))
        {
            scene = ResourceLoader.Exists(Kit + piece + ".gltf") ? GD.Load<PackedScene>(Kit + piece + ".gltf") : null;
            Scenes[piece] = scene;
        }

        if (scene?.Instantiate() is not Node3D node)
        {
            return null;
        }

        node.Position = at;
        node.RotationDegrees = new Vector3(0, yaw, 0);
        node.Scale = new Vector3(stretch, lift, 1);
        house.AddChild(node);
        return node;
    }
}
