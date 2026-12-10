using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Simulation.Population;

namespace TownWalls;

/// <summary>
/// A town of the wall table tied to the game's placed town (<see cref="TownSite"/>): its site index, centre and radius, and its gates with their names.
/// </summary>
internal sealed record TownLink(int Table, string Name, int Site, Vector2 Centre, float Radius, IReadOnlyList<GateLink> Gates);

/// <summary>
/// A new gate of the table: its building key, its town (table index) and its name ("north gate").
/// </summary>
internal sealed record GateLink(string Key, int Table, string Town, string Name);

/// <summary>
/// The table's towns tied to the game's towns, made once at start from the population data (<see cref="ModContext.Population"/>). By name (the town
/// record's), the nearest of that name to the table's pieces; else the nearest placed town within 1.5 km of them (a mod that renamed the town).
/// </summary>
internal static class Towns
{
    /// <summary>The links by table index (empty until <see cref="Link"/> ran).</summary>
    internal static volatile IReadOnlyList<TownLink> Links = [];

    /// <summary>Every new gate by key.</summary>
    internal static volatile IReadOnlyDictionary<string, GateLink> GateByKey = new Dictionary<string, GateLink>();

    /// <summary>What the last <see cref="Link"/> could not tie (for the ready line).</summary>
    internal static string Unlinked = "";

    /// <summary>1 m = 10 world units; a placed town's radius (TownBuildingBuilder.MemberOf: radius mult x 2500).</summary>
    const float RadiusUnit = 2500, Search = 15000;

    internal static void Link(WallTable table, IReadOnlyList<TownSite> sites)
    {
        var links = new List<TownLink>();
        var gates = new Dictionary<string, GateLink>(StringComparer.Ordinal);
        var missing = new List<string>();
        for (int i = 0; i < table.Towns.Count; i++)
        {
            var t = table.Towns[i];
            var centroid = Centroid(t.Xz);
            int site = -1;
            float best = float.MaxValue;
            foreach (var s in sites)
            {
                if (!string.Equals(s.Record.Name, t.Name, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(s.Town.Name, t.Name, StringComparison.OrdinalIgnoreCase)) continue;
                float d = Vector2.Distance(Flat(s.Position), centroid);
                if (d < best) (best, site) = (d, s.Index);
            }

            if (site < 0)
            {
                foreach (var s in sites)
                {
                    if (s.Record.Type == TownType.Nest) continue;
                    float d = Vector2.Distance(Flat(s.Position), centroid);
                    if (d < Search && d < best) (best, site) = (d, s.Index);
                }
            }

            var centre = centroid;
            float radius = 0;
            if (site >= 0 && sites.FirstOrDefault(s => s.Index == site) is { } placed)
            {
                centre = Flat(placed.Position);
                radius = Math.Max(placed.Town.TownRadiusMult, 0.1f) * RadiusUnit;
            }
            else missing.Add(t.Name);

            var named = NameGates(t, centre, i);
            foreach (var g in named) gates[g.Key] = g;
            links.Add(new TownLink(i, t.Name, site, centre, radius, named));
        }

        Links = links;
        GateByKey = gates;
        Unlinked = missing.Count == 0 ? "" : string.Join(", ", missing);
    }

    /// <summary>The town's gates named by where they stand from its centre: "north gate", "south-east gate"; two on one side are numbered.</summary>
    internal static List<GateLink> NameGates(WallTable.Town t, Vector2 centre, int table = -1)
    {
        var found = new List<(string Key, string Side, float Angle)>();
        foreach (var key in t.Gates)
        {
            int i = IndexOf(t.Placements, key);
            if (i < 0 || i >= t.Xz.Count) continue;
            float angle = Compass(centre, new Vector2(t.Xz[i].X, t.Xz[i].Z));
            found.Add((key, Side(angle), angle));
        }

        var result = new List<GateLink>();
        foreach (var side in found.GroupBy(g => g.Side))
        {
            // counter-clockwise first (round the side's middle bearing, so north's 350 comes before its 10)
            float middle = Array.IndexOf(Sides, side.Key) * 45f;
            var ordered = side.OrderBy(g => (g.Angle - middle + 540) % 360).ToList();
            var (ccw, cw) = Along[side.Key];
            for (int n = 0; n < ordered.Count; n++)
            {
                string where = ordered.Count == 1 ? "" : ordered.Count == 2 ? (n == 0 ? $" ({ccw})" : $" ({cw})")
                    : ordered.Count == 3 ? (n == 0 ? $" ({ccw})" : n == 1 ? " (middle)" : $" ({cw})") : $" {n + 1}";
                result.Add(new GateLink(ordered[n].Key, table, t.Name, $"{side.Key} gate{where}"));
            }
        }

        return [.. result.OrderBy(g => IndexOf(t.Placements, g.Key))];
    }

    /// <summary>The compass bearing from <paramref name="from"/> to <paramref name="to"/>, degrees clockwise from north (+X east, +Z south).</summary>
    internal static float Compass(Vector2 from, Vector2 to)
    {
        float deg = MathF.Atan2(to.X - from.X, -(to.Y - from.Y)) * 180 / MathF.PI;
        return deg < 0 ? deg + 360 : deg;
    }

    static readonly string[] Sides = ["north", "north-east", "east", "south-east", "south", "south-west", "west", "north-west"];

    /// <summary>For two gates on one side: the words for the one counter-clockwise and the one clockwise (seen from the town's middle).</summary>
    static readonly Dictionary<string, (string Ccw, string Cw)> Along = new()
    {
        ["north"] = ("west", "east"), ["north-east"] = ("north", "east"), ["east"] = ("north", "south"), ["south-east"] = ("east", "south"),
        ["south"] = ("east", "west"), ["south-west"] = ("south", "west"), ["west"] = ("south", "north"), ["north-west"] = ("west", "north"),
    };

    /// <summary>One of the eight sides for a bearing.</summary>
    internal static string Side(float bearing) => Sides[(int)MathF.Floor((bearing + 22.5f) % 360 / 45f) % 8];

    /// <summary>The palette shade a faction's walls take when shades follow the ruling faction: the big factions by name, any other by its id.</summary>
    internal static string FactionShade(string factionId, string factionName)
    {
        string n = factionName.ToLowerInvariant();
        string? named =
            n.Contains("holy nation") ? "Ice" :
            n.Contains("united cities") || n.Contains("traders guild") || n.Contains("traders' guild") ? "Sand" :
            n.Contains("shek") ? "Rust" :
            n.Contains("tech hunter") ? "Slate" :
            n.Contains("swamp") ? "Moss" :
            n.Contains("skeleton") || n.Contains("machinist") || n.Contains("second empire") ? "Ash" :
            n.Contains("fish") ? "Teal" :
            n.Contains("flotsam") || n.Contains("anti-slaver") || n.Contains("antislaver") ? "Olive" :
            n.Contains("hive") ? "Clay" :
            n.Contains("hub") || n.Contains("nomad") || n.Contains("drifter") ? "Ochre" :
            n.Contains("slaver") || n.Contains("bandit") || n.Contains("reaver") || n.Contains("dust") ? "Rose" : null;
        return named ?? TownWallsSettings.PaletteOrder[(int)(Fnv(factionId) % (uint)TownWallsSettings.PaletteOrder.Length)];
    }

    /// <summary>FNV-1a of a string (the same answer on every machine and run).</summary>
    internal static uint Fnv(string s)
    {
        uint h = 2166136261;
        foreach (char c in s) h = (h ^ c) * 16777619;
        return h;
    }

    static Vector2 Centroid(IReadOnlyList<(float X, float Z)> xz)
    {
        if (xz.Count == 0) return Vector2.Zero;
        double x = 0, z = 0;
        foreach (var p in xz) { x += p.X; z += p.Z; }
        return new Vector2((float)(x / xz.Count), (float)(z / xz.Count));
    }

    static int IndexOf(IReadOnlyList<string> list, string key)
    {
        for (int i = 0; i < list.Count; i++)
            if (list[i] == key) return i;
        return -1;
    }

    internal static Vector2 Flat(Vector3 v) => new(v.X, v.Z);
}

/// <summary>
/// What the shades read of each table town now (by table index): the ruling faction's shade, or null when none; whether the town lies in ruins.
/// Published whole by <see cref="GateKeeper"/> when it changes.
/// </summary>
internal sealed record TownStates(string?[] FactionShade, bool[] Ruined, string?[] FactionName, string?[] FactionId)
{
    internal static volatile TownStates? Current;

    internal bool SameAs(TownStates? other) =>
        other is not null && FactionShade.SequenceEqual(other.FactionShade) && Ruined.SequenceEqual(other.Ruined)
            && FactionId.SequenceEqual(other.FactionId) && FactionName.SequenceEqual(other.FactionName);
}
