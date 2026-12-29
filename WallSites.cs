using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Population;

namespace TownWalls;

/// <summary>
/// One breakable wall piece: a full-length section of a new wall whose record has the game's rubble art, as this mod's map files place it. The
/// placement is the level's own (zone, instance id, record, instance position, rotation, state, ground height), so the game draws its rubble and builds
/// its walking map at exactly the spot of the standing piece.
/// </summary>
internal sealed record WallPiece(string Key, int Table, string Record, string Name, BuildingPlacement Placement, Vector3 Position, float Target,
    float Rate, IReadOnlyList<MaterialCost> Materials, float Link);

/// <summary>
/// The breakable pieces, read once at start from the wall table (which pieces are new) and this mod's own map files (where each stands), and decided BY
/// DATA from the game's records: a piece breaks when its record links together, is not a wall gate, has build materials, and every part names a
/// <c>destroyed mesh</c> that exists. On the base game that is 260 of the 853 new pieces (Defensive Wall II, III, IV, Makeshift Wall, Swamp Fence and
/// Swamp Fence Short); the short pieces, joints and gates have no rubble art and stay as they are.
/// </summary>
internal static class WallCatalog
{
    internal static volatile IReadOnlyList<WallPiece> Pieces = [];
    internal static volatile IReadOnlyDictionary<string, WallPiece> ByKey = new Dictionary<string, WallPiece>();
    internal static string Summary = "not read";

    internal static void Load(WallTable table, string folder, GameDatabase db)
    {
        var (pieces, summary) = Read(table, folder, db, MeshCheck(folder, null));
        ByKey = pieces.ToDictionary(p => p.Key, StringComparer.Ordinal);
        Pieces = pieces;
        Summary = summary;
    }

    sealed record ZoneData(Dictionary<string, FcsInstance> Instances, Dictionary<string, float> WorldY);

    /// <summary>The breakable pieces in table order (town by town, the table's order inside a town), and a line saying what was found.</summary>
    internal static (List<WallPiece> Pieces, string Summary) Read(WallTable table, string folder, GameDatabase db, Func<string, bool>? meshFound)
    {
        var zones = new Dictionary<ZoneCoordinate, ZoneData?>();
        var verdicts = new Dictionary<string, string?>(StringComparer.Ordinal);
        var pieces = new List<WallPiece>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int newPieces = 0, gates = 0, plain = 0, missing = 0;
        for (int t = 0; t < table.Towns.Count; t++)
        {
            var town = table.Towns[t];
            var gateKeys = town.Gates.ToHashSet(StringComparer.Ordinal);
            for (int i = town.Old; i < town.Placements.Count; i++)
            {
                string key = town.Placements[i];
                if (!seen.Add(key)) continue;
                newPieces++;
                if (gateKeys.Contains(key))
                {
                    gates++;
                    continue;
                }

                if (!ParseKey(key, out var zone, out string iid))
                {
                    missing++;
                    continue;
                }

                if (!zones.TryGetValue(zone, out var z)) zones[zone] = z = ReadZone(folder, zone);
                if (z is null || !z.Instances.TryGetValue(iid, out var instance) || instance.IsRemoved)
                {
                    missing++;
                    continue;
                }

                if (!verdicts.TryGetValue(instance.Target, out string? why)) verdicts[instance.Target] = why = WhyNot(db, instance.Target, meshFound);
                if (why is not null)
                {
                    plain++;
                    continue;
                }

                string? state = instance.States.Count > 0 ? instance.States[0] : null;
                if (state is null || !z.WorldY.TryGetValue(state, out float worldY) || db.Find(instance.Target) is not { } record)
                {
                    missing++;
                    continue;
                }

                var data = BuildingBuildData.From(record);
                var placement = new BuildingPlacement(zone, iid, instance.Target, instance.Position, instance.Rotation, state, worldY);
                pieces.Add(new WallPiece(key, t, instance.Target, record.Name, placement, new Vector3(instance.Position.X, worldY, instance.Position.Z),
                    data.Target, data.Rate, data.Materials, data.LinkLength));
            }
        }

        string summary = $"{pieces.Count} of {newPieces} new pieces breakable ({plain} without rubble art, {gates} gates"
            + (missing > 0 ? $", {missing} not found in the map files" : "") + (meshFound is null ? "; rubble files not checked" : "") + ")";
        return (pieces, summary);
    }

    /// <summary>Why a BUILDING record cannot break (null: it can): see the class summary.</summary>
    internal static string? WhyNot(GameDatabase db, string recordId, Func<string, bool>? meshFound)
    {
        if (db.Find(recordId) is not { } record) return "no such record";
        var data = BuildingBuildData.From(record);
        if (!data.LinksTogether) return "not a wall";
        if (data.IsWallGate) return "a gate";
        if (!(data.Target > 0)) return "no build materials";
        int parts = 0;
        foreach (var r in record.GetReferences("parts"))
        {
            if (db.Find(r.TargetStringId) is not { } part) continue;
            parts++;
            string mesh = part.GetPath("destroyed mesh");
            if (mesh.Length == 0) return "a part without rubble art";
            if (meshFound is not null && !meshFound(mesh)) return $"its rubble model is missing ({mesh})";
        }

        return parts == 0 ? "no parts" : null;
    }

    /// <summary>"X.Y:instance" (BuildingKey.Of) back into its zone and instance id.</summary>
    internal static bool ParseKey(string key, out ZoneCoordinate zone, out string instance)
    {
        zone = default;
        instance = "";
        int colon = key.IndexOf(':'), dot = key.IndexOf('.');
        if (colon <= 0 || dot <= 0 || dot > colon || colon == key.Length - 1) return false;
        if (!int.TryParse(key.AsSpan(0, dot), out int x) || !int.TryParse(key.AsSpan(dot + 1, colon - dot - 1), out int y)) return false;
        zone = new ZoneCoordinate(x, y);
        instance = key[(colon + 1)..];
        return true;
    }

    /// <summary>One of this mod's zone files: its building list's instances by id and its state records' ground heights.</summary>
    static ZoneData? ReadZone(string folder, ZoneCoordinate zone)
    {
        string path = Path.Combine(folder, "leveldata", $"zone.{zone.X}.{zone.Y}.zone");
        if (!File.Exists(path)) return null;
        try
        {
            var file = LevelFile.ReadFile(path);
            var instances = new Dictionary<string, FcsInstance>(StringComparer.Ordinal);
            var worldY = new Dictionary<string, float>(StringComparer.Ordinal);
            foreach (var r in file.Data.Records)
            {
                if (r.StringId == WorldLevelData.BuildingListId)
                {
                    foreach (var i in r.Instances) instances[i.Id] = i;
                }
                else if (r.Floats.TryGetValue("world Y pos", out float y)) worldY[r.StringId] = y;
            }

            return new ZoneData(instances, worldY);
        }
        catch (Exception e)
        {
            TownWallsMod.Context?.LogError($"breakable walls: {Path.GetFileName(path)} unreadable ({e.GetType().Name}: {e.Message}); its pieces stay as they are");
            return null;
        }
    }

    /// <summary>
    /// Whether a model path exists in the install (<paramref name="root"/>, else the one holding a mod folder inside Kenshi\mods, else the one Meitou
    /// finds); null when no install is found.
    /// </summary>
    internal static Func<string, bool>? MeshCheck(string modFolder, string? root)
    {
        try
        {
            var parent = Directory.GetParent(Path.GetFullPath(modFolder));
            if (root is null && parent is not null && parent.Name.Equals("mods", StringComparison.OrdinalIgnoreCase) && parent.Parent is { } kenshi
                    && Directory.Exists(Path.Combine(kenshi.FullName, "data")))
                root = kenshi.FullName;
            root ??= GameInstall.Locate()?.Root;
        }
        catch
        {
            // no install: the rubble files are not checked
        }

        if (root is null) return null;
        string kenshiRoot = root;
        return path =>
        {
            try
            {
                return File.Exists(GameFiles.Resolve(Path.Combine(kenshiRoot, path.TrimStart('.', '\\', '/').Replace('\\', '/'))));
            }
            catch
            {
                return false;
            }
        };
    }
}

/// <summary>A console or test order about walls and gates, applied by the simulation in its next tick.</summary>
internal sealed record WallOrder(WallOrderKind Kind, string Target, float X = 0, float Z = 0) : SimCommand;

internal enum WallOrderKind : byte
{
    /// <summary>Break a piece (by key, or the nearest to X/Z within 60 m) at once, as if its last blow fell.</summary>
    Break,
    /// <summary>Make a town's broken pieces and gates due now (the rebuild rule still decides whether it happens).</summary>
    Hurry,
    /// <summary>Break the doors of a town's loaded new gates, as a bashing does.</summary>
    GateBreak,
}

/// <summary>A damaged or broken piece as the console and the F10 rows show it (published whole each check).</summary>
internal sealed record WallView(string Key, int Table, string Town, bool Broken, float Health, float Target, double HoursSince, double HoursLeft, string? Waits);

/// <summary>What the wall keeper shows (published whole each check).</summary>
internal sealed record WallReport(int Registered, IReadOnlyList<WallView> Hurt, int[] Broken, int[] Damaged)
{
    internal static volatile WallReport? Current;
}

/// <summary>
/// The pure rules of the rebuild, in one place for the keeper and the check program.
/// </summary>
internal static class RebuildRule
{
    /// <summary>How far outside a town's radius a character of yours still counts as in the town (300 m).</summary>
    internal const float PlayerReach = 3000;

    /// <summary>Whether something that broke at <paramref name="since"/> (game hours) is due at <paramref name="now"/>.</summary>
    internal static bool Due(double now, double since, double days) => !double.IsNaN(since) && now - since >= days * 24;

    /// <summary>The game hours left until it is due (0 when it is).</summary>
    internal static double HoursLeft(double now, double since, double days) => double.IsNaN(since) ? 0 : Math.Max(0, since + days * 24 - now);

    /// <summary>Which towns (by table index) have one of <paramref name="people"/> within their radius + <see cref="PlayerReach"/>; a town with no radius never.</summary>
    internal static bool[] Near(IReadOnlyList<TownLink> links, IEnumerable<Vector2> people)
    {
        var near = new bool[links.Count];
        foreach (var p in people)
        {
            for (int i = 0; i < links.Count; i++)
            {
                var l = links[i];
                if (!near[i] && l.Radius > 0 && Vector2.Distance(p, l.Centre) <= l.Radius + PlayerReach) near[i] = true;
            }
        }

        return near;
    }

    /// <summary>A gate the gate-code pass counts: two different known codes (0 and up), one of them a walled region (above 0).</summary>
    internal static bool IsRealGate(IReadOnlyList<int> codes)
    {
        int first = -1;
        bool two = false, walled = false;
        foreach (int c in codes)
        {
            if (c < 0) continue;
            if (c > 0) walled = true;
            if (first < 0) first = c;
            else if (c != first) two = true;
        }

        return two && walled;
    }

    /// <summary>Game hours as words for the console and labels ("under an hour", "3 h", "1.5 days").</summary>
    internal static string Hours(double h) => h < 1 ? "under an hour" : h < 48 ? $"{Math.Round(h):0} h" : $"{h / 24:0.#} days";
}

/// <summary>
/// The breakable walls of one world, kept by <see cref="GateKeeper"/> (its serial step). Each breakable piece becomes one of the game's own town
/// construction sites (the kind a bought town house becomes): it keeps its map placement, belongs to the town's ruling faction, has no player town and is
/// complete at full health. The game then does the rest itself: blows in a fight that reach it chip it (CombatSystem.StrikeWall), raiders with no gate
/// to bash may smash it (LockSystem), and at 0 it is destroyed with the wall-broken sound; the host then draws the game's rubble and builds the walking
/// map from the rubble (a gap anyone can walk through). The mod adds the rules: only the town's enemies hurt it (<see cref="WallStrikes"/>), whole ones
/// are not shown to the host as sites (<see cref="WallFilter"/>, so the map's own wall stays and nothing is rebuilt at load), and a broken or damaged
/// piece is made whole again some days later, once none of the player's people are in the town and no army is attacking it. The game does not save
/// such sites; their state is saved here (<see cref="GateKeeper"/> save format 2).
/// </summary>
internal sealed class WallKeeper(PopulationData? data)
{
    sealed class Wall(WallPiece piece, BuildSite site)
    {
        public readonly WallPiece Piece = piece;
        public readonly BuildSite Site = site;
        /// <summary>The game hour it broke, or was first seen damaged; NaN while whole.</summary>
        public double Since = double.NaN;
        /// <summary>Destroyed as the last check saw it.</summary>
        public bool WasDestroyed;
    }

    /// <summary>A piece's saved state.</summary>
    internal readonly record struct Saved(float Progress, bool Destroyed, double Since);

    readonly List<Wall> _walls = [];
    readonly Dictionary<string, Wall> _byKey = new(StringComparer.Ordinal);

    /// <summary>Saved states of pieces not registered (read from the save before the first check, or of a town no faction holds now).</summary>
    readonly SortedDictionary<string, Saved> _pending = new(StringComparer.Ordinal);

    object? _hidden;

    internal int Count => _walls.Count;

    internal bool IsOurs(BuildSite site) => _byKey.TryGetValue(site.Id, out var w) && ReferenceEquals(w.Site, site);

    /// <summary>Whether <paramref name="attacker"/> (a character slot) may hurt the piece: its faction is hostile to the piece's owner, the town's ruler.</summary>
    internal bool MayStrike(World world, BuildSite site, int attacker)
    {
        if (data is null) return true;
        var table = world.Characters;
        if (attacker < 0 || attacker >= table.HighWater || table.Cold(attacker) is not { } cold) return false;
        var relations = data.Relations;
        return relations.Contains(cold.Faction) && relations.Contains(site.Owner) && relations.IsHostile(cold.Faction, site.Owner);
    }

    /// <summary>Registers the pieces not registered yet whose town a faction holds (setting on), or takes every piece away (off).</summary>
    internal void Sync(World world, bool on, Func<int, int> ownerOf)
    {
        if (!on)
        {
            if (_walls.Count > 0) Unregister(world);
            return;
        }

        var pieces = WallCatalog.Pieces;
        if (pieces.Count == 0 || data is null || _walls.Count == pieces.Count) return;
        var reg = world.Buildings;
        var links = Towns.Links;
        int added = 0;
        foreach (var p in pieces)
        {
            if (_byKey.ContainsKey(p.Key) || p.Table >= links.Count) continue;
            int owner = ownerOf(p.Table);
            if (owner < 0 || reg.Find(p.Key) is not null) continue;   // no ruler (asked again when the towns change), or another mod's site
            var site = new BuildSite
            {
                Id = p.Key,
                Record = p.Record,
                Name = p.Name,
                Position = p.Position,
                Rotation = p.Placement.Rotation,
                LevelPlacement = p.Placement,
                LevelTown = TownOf(links[p.Table]),
                Owner = owner,
                Target = p.Target,
                Rate = p.Rate,
                Complete = true,
                Progress = p.Target,
                Public = true,
                Materials = [.. p.Materials.Select(m => new MaterialSlot(m.Item, m.Required) { Delivered = m.Required })],
            };
            var wall = new Wall(p, site);
            if (_pending.Remove(p.Key, out var saved))
            {
                site.Destroyed = saved.Destroyed;
                site.Progress = saved.Destroyed ? 0 : float.IsFinite(saved.Progress) ? Math.Clamp(saved.Progress, 0, p.Target) : p.Target;
                wall.Since = saved.Since;
                wall.WasDestroyed = saved.Destroyed;
            }

            reg.Add(site);
            _walls.Add(wall);
            _byKey[p.Key] = wall;
            added++;
        }

        if (added == 0) return;
        _walls.Sort((a, b) => a.Piece.Table != b.Piece.Table ? a.Piece.Table.CompareTo(b.Piece.Table) : string.CompareOrdinal(a.Piece.Key, b.Piece.Key));
        WallFilter.Set(reg, _byKey.Keys);
        if (_walls.Count == added)
            TownWallsMod.Context?.Log($"breakable walls: {added} pieces registered{(_walls.Any(w => w.Site.Destroyed) ? $", {_walls.Count(w => w.Site.Destroyed)} of them broken (from the save)" : "")}");
    }

    /// <summary>
    /// The town record a wall site carries (<c>BuildSite.LevelTown</c>; the registry publishes its name as the building's TownName), as the game's
    /// own house repairs set it: the placed town's <c>Town</c>; for a link whose site index is not in the data, the data's town of the link's name;
    /// else none.
    /// </summary>
    TownData? TownOf(TownLink link)
    {
        if (data is null) return null;
        if (link.Site >= 0 && link.Site < data.Sites.Count && data.Sites[link.Site].Index == link.Site) return data.Sites[link.Site].Town;
        foreach (var s in data.Sites)
            if (s.Town is { } town && town.Name == link.Name) return town;
        return null;
    }

    /// <summary>Takes the pieces away: each becomes the map's whole wall again (nothing of a broken piece stays).</summary>
    void Unregister(World world)
    {
        var reg = world.Buildings;
        foreach (var w in _walls)
        {
            w.Site.Destroyed = false;
            w.Site.Progress = w.Site.Target;
            reg.Remove(w.Site);
        }

        int n = _walls.Count;
        _walls.Clear();
        _byKey.Clear();
        _pending.Clear();
        WallFilter.Set(reg, []);
        TownWallsMod.Context?.Log($"breakable walls switched off: {n} pieces taken away, every new wall whole");
    }

    /// <summary>
    /// One check: each piece's owner follows its town's ruler; a piece that broke is noted (and the player told when one of theirs is in the town);
    /// a broken or damaged piece whose time has come is made whole when <paramref name="waits"/> says nothing stands in the way.
    /// </summary>
    internal void Check(World world, double days, bool[] near, Func<int, int> ownerOf, Func<int, string?> waits)
    {
        var reg = world.Buildings;
        double now = world.GameHours;
        bool changed = false;
        var breached = new SortedDictionary<int, int>();
        int rebuilt = 0;
        foreach (var w in _walls)
        {
            var s = w.Site;
            if (!ReferenceEquals(reg.Find(s.Id), s)) continue;
            int owner = ownerOf(w.Piece.Table);
            if (owner >= 0 && owner != s.Owner)
            {
                s.Owner = owner;
                reg.Touch();
            }

            // The player's builders (in a town the player holds) are rebuilding it: theirs to finish.
            if (!s.Complete)
            {
                w.Since = double.NaN;
                w.WasDestroyed = false;
                continue;
            }

            bool hurt = s.Destroyed || s.Progress < s.Target;
            if (s.Destroyed && !w.WasDestroyed)
            {
                w.Since = now;
                breached[w.Piece.Table] = breached.GetValueOrDefault(w.Piece.Table) + 1;
            }
            else if (hurt && double.IsNaN(w.Since)) w.Since = now;
            else if (!hurt) w.Since = double.NaN;
            w.WasDestroyed = s.Destroyed;

            if (hurt && RebuildRule.Due(now, w.Since, days) && waits(w.Piece.Table) is null)
            {
                s.Destroyed = false;
                s.Ruined = false;
                s.Progress = s.Target;
                w.Since = double.NaN;
                w.WasDestroyed = false;
                changed = true;
                rebuilt++;
            }
        }

        // A change in what the host's look at the world found (a piece missing or another record there) is shown at once.
        var hidden = LevelView.Mismatched;
        if (!ReferenceEquals(hidden, _hidden))
        {
            _hidden = hidden;
            if (_walls.Any(w => w.Site.Destroyed)) changed = true;
        }

        if (changed) reg.Changed();
        foreach (var (t, n) in breached)
        {
            if (t < near.Length && near[t] && t < Towns.Links.Count)
                world.Post(n == 1 ? $"{Towns.Links[t].Name}'s wall has been breached." : $"{Towns.Links[t].Name}'s wall has been breached in {n} places.");
            if (SelfTest.Current is not null) TownWallsMod.Context?.Log($"selftest tick {world.Tick}: {n} piece(s) of {Towns.Links[t].Name} broke (player near: {near[t]})");
        }

        if (rebuilt > 0 && SelfTest.Current is not null) TownWallsMod.Context?.Log($"selftest tick {world.Tick}: {rebuilt} piece(s) rebuilt");
        Publish(now, days, waits);
    }

    void Publish(double now, double days, Func<int, string?> waits)
    {
        int towns = Towns.Links.Count;
        var broken = new int[towns];
        var damaged = new int[towns];
        var hurt = new List<WallView>();
        foreach (var w in _walls)
        {
            var s = w.Site;
            if (!s.Destroyed && s.Progress >= s.Target) continue;
            int t = w.Piece.Table;
            if (t < towns)
            {
                if (s.Destroyed) broken[t]++;
                else damaged[t]++;
            }

            double left = RebuildRule.HoursLeft(now, w.Since, days);
            hurt.Add(new WallView(s.Id, t, t < towns ? Towns.Links[t].Name : "?", s.Destroyed, s.Progress, s.Target,
                double.IsNaN(w.Since) ? 0 : now - w.Since, left, left <= 0 ? waits(t) : null));
        }

        WallReport.Current = new WallReport(_walls.Count, hurt, broken, damaged);
    }

    /// <summary>A console or test order (see <see cref="WallOrderKind"/>); returns what it did, for the log.</summary>
    internal string Apply(World world, WallOrder order, double days)
    {
        var reg = world.Buildings;
        switch (order.Kind)
        {
            case WallOrderKind.Break:
            {
                Wall? pick = order.Target.Length > 0 ? _byKey.GetValueOrDefault(order.Target) : null;
                if (pick is null && order.Target.Length == 0)
                {
                    float best = 600;
                    var at = new Vector2(order.X, order.Z);
                    foreach (var w in _walls)
                    {
                        float d = Geometry.ToSegment(at, Towns.Flat(w.Site.Position), End(w));
                        if (d < best) (best, pick) = (d, w);
                    }
                }

                if (pick is null) return order.Target.Length > 0 ? $"no breakable piece {order.Target}" : "no breakable piece within 60 m";
                if (pick.Site.Destroyed) return $"{pick.Piece.Key} is broken already";
                pick.Site.Progress = 0;
                pick.Site.Destroyed = true;
                reg.Changed();
                return $"broke {pick.Piece.Key} ({pick.Piece.Name}, {TownName(pick.Piece.Table)})";
            }
            case WallOrderKind.Hurry:
            {
                int n = 0;
                foreach (var w in _walls)
                {
                    if (double.IsNaN(w.Since) || !Matches(order.Target, w.Piece.Table)) continue;
                    w.Since = Math.Min(w.Since, world.GameHours - days * 24);
                    n++;
                }
                return $"{n} broken or damaged pieces due now";
            }
            default:
                return "";
        }
    }

    /// <summary>A piece's far link end (its position is the near one), as the game's WallLine.Ends.</summary>
    static Vector2 End(Wall w) =>
        Towns.Flat(w.Site.Position + Vector3.Transform(new Vector3(0, 0, w.Piece.Link), Quaternion.Normalize(w.Site.Rotation)));

    internal static bool Matches(string town, int table) =>
        town is "*" or "" || table < Towns.Links.Count && Towns.Links[table].Name.Contains(town, StringComparison.OrdinalIgnoreCase);

    static string TownName(int table) => table < Towns.Links.Count ? Towns.Links[table].Name : "?";

    /// <summary>The first registered piece of a town (the self test's target).</summary>
    internal BuildSite? FirstOf(int table) => _walls.FirstOrDefault(w => w.Piece.Table == table)?.Site;

    /// <summary>The first registered whole piece of each town, in table order (the self test looks for a town with an enemy loaded).</summary>
    internal IEnumerable<BuildSite> FirstOfEachTown() =>
        _walls.Where(w => !w.Site.Destroyed).GroupBy(w => w.Piece.Table).Select(g => g.First().Site);

    internal BuildSite? First => _walls.FirstOrDefault()?.Site;

    internal bool Any => _walls.Count > 0 || _pending.Count > 0;

    /// <summary>Adds the pieces' kept times to the state hash (the sites themselves are hashed by the game's registry); nothing while none is hurt.</summary>
    internal void Hash(ref StateHasher hasher)
    {
        int n = _walls.Count(w => !double.IsNaN(w.Since)) + _pending.Count;
        if (n == 0) return;
        hasher.Add(0x54575741);
        hasher.Add(n);
        foreach (var w in _walls)
        {
            if (double.IsNaN(w.Since)) continue;
            hasher.Add(Rng.StableHash(w.Piece.Key));
            hasher.Add((float)w.Since);
        }
        foreach (var (k, v) in _pending)
        {
            hasher.Add(Rng.StableHash(k));
            hasher.Add(v.Progress);
            hasher.Add(v.Destroyed);
        }
    }

    /// <summary>Forgets the saved states not applied yet (an unreadable save).</summary>
    internal void ClearSaved() => _pending.Clear();

    /// <summary>The pieces that are not whole (registered and pending), in key order.</summary>
    internal SortedDictionary<string, Saved> ToSave()
    {
        var all = new SortedDictionary<string, Saved>(_pending, StringComparer.Ordinal);
        foreach (var w in _walls)
        {
            var s = w.Site;
            if (!s.Destroyed && s.Progress >= s.Target && double.IsNaN(w.Since)) continue;
            all[s.Id] = new Saved(s.Progress, s.Destroyed, w.Since);
        }
        return all;
    }

    internal void Write(BinaryWriter w)
    {
        var all = ToSave();
        w.Write(all.Count);
        foreach (var (k, v) in all)
        {
            w.Write(k);
            w.Write(v.Progress);
            w.Write(v.Destroyed);
            w.Write(v.Since);
        }
    }

    /// <summary>Reads the saved pieces (before the first check: they are applied when the pieces register).</summary>
    internal void Read(BinaryReader r)
    {
        _pending.Clear();
        int n = r.ReadInt32();
        if (n < 0 || n > 100_000) throw new InvalidDataException($"bad wall count {n}");
        for (int i = 0; i < n; i++)
        {
            string k = r.ReadString();
            float progress = r.ReadSingle();
            bool destroyed = r.ReadBoolean();
            double since = r.ReadDouble();
            _pending[k] = new Saved(progress, destroyed, since);
        }
    }
}

/// <summary>
/// A postfix on the registry's internal <c>BuildingRegistry.Published(World)</c>, the list of sites the host sees each frame: this mod's pieces are left out
/// while they stand whole, so the host keeps drawing the map's own wall and nothing is rebuilt for them; a broken piece is shown (rubble, a walking-map
/// gap) unless the host's look at the world found another building there (<see cref="LevelView.Mismatched"/>). The filtered list is cached on the
/// registry's own cached list (rebuilt by the registry only when a site changed), so the frames between cost one comparison; a new list is returned,
/// the registry's is never changed.
/// Since Meitou 0.57 the replay recorder and a server's sends read that list by the places in <c>PublishedZonePlaces()</c> and send a zone again only
/// when <c>PublishedZoneRevisions()</c> moved. Both speak of the registry's own list, so they are put in step with the shown one here
/// (<see cref="PlacesPostfix"/>, <see cref="RevisionsPostfix"/>); without that a zone reads the wrong building or runs past the end (a crash).
/// </summary>
internal static class WallFilter
{
    sealed class State
    {
        public volatile HashSet<string> Ours = new(StringComparer.Ordinal);
        public object? In, OursIn, HiddenIn;
        public IReadOnlyList<BuildingSnapshot>? Out;
        /// <summary>The last list handed out was the shown one, not the registry's own.</summary>
        public bool Filtered;
        /// <summary>For each place of the registry's list its place in the shown one, -1 when left out.</summary>
        public int[] PlaceOf = [];
        /// <summary>How often what is left out changed for another reason than a site.</summary>
        public long Epoch;
        public object? PlacesIn, PlacesFor, RevisionsIn;
        public long RevisionsEpoch = -1;
        public Dictionary<int, List<int>>? Places;
        public Dictionary<int, long>? Revisions;
    }

    static readonly ConditionalWeakTable<BuildingRegistry, State> s_states = new();

    internal static void Set(BuildingRegistry registry, IEnumerable<string> keys) =>
        s_states.GetOrCreateValue(registry).Ours = new HashSet<string>(keys, StringComparer.Ordinal);

    internal static MethodBase? Target() => AccessTools.Method(typeof(BuildingRegistry), "Published", [typeof(World)]);

    internal static string? Missing() =>
        Target() is MethodInfo m && m.ReturnType != typeof(IReadOnlyList<BuildingSnapshot>) ? "BuildingRegistry.Published(World) returning IReadOnlyList<BuildingSnapshot>" : null;

    internal static MethodBase? PlacesTarget() => AccessTools.Method(typeof(BuildingRegistry), "PublishedZonePlaces", Type.EmptyTypes);

    internal static string? PlacesMissing() => PlacesTarget() is MethodInfo m && m.ReturnType != typeof(IReadOnlyDictionary<int, List<int>>)
        ? "BuildingRegistry.PublishedZonePlaces() returning IReadOnlyDictionary<int, List<int>>" : null;

    internal static MethodBase? RevisionsTarget() => AccessTools.Method(typeof(BuildingRegistry), "PublishedZoneRevisions", Type.EmptyTypes);

    internal static string? RevisionsMissing() => RevisionsTarget() is MethodInfo m && m.ReturnType != typeof(IReadOnlyDictionary<int, long>)
        ? "BuildingRegistry.PublishedZoneRevisions() returning IReadOnlyDictionary<int, long>" : null;

    /// <summary>The places of the shown list in each zone, in the registry's order. Kept while the registry's places and the shown list are the same.</summary>
    public static void PlacesPostfix(BuildingRegistry __instance, ref IReadOnlyDictionary<int, List<int>> __result)
    {
        if (!s_states.TryGetValue(__instance, out var state) || !state.Filtered) return;
        if (!ReferenceEquals(state.PlacesIn, __result) || !ReferenceEquals(state.PlacesFor, state.Out) || state.Places is null)
        {
            var places = new Dictionary<int, List<int>>(__result.Count);
            foreach (var (zone, all) in __result)
            {
                var kept = new List<int>(all.Count);
                foreach (int i in all)
                    if ((uint)i < (uint)state.PlaceOf.Length && state.PlaceOf[i] >= 0) kept.Add(state.PlaceOf[i]);
                if (kept.Count > 0) places[zone] = kept;
            }

            (state.PlacesIn, state.PlacesFor, state.Places) = (__result, state.Out, places);
        }

        __result = state.Places;
    }

    /// <summary>The zones' revisions, moved also when what is left out changed though no site did, so every zone is then sent again.</summary>
    public static void RevisionsPostfix(BuildingRegistry __instance, ref IReadOnlyDictionary<int, long> __result)
    {
        if (!s_states.TryGetValue(__instance, out var state) || state.Epoch == 0) return;
        if (!ReferenceEquals(state.RevisionsIn, __result) || state.RevisionsEpoch != state.Epoch || state.Revisions is null)
        {
            var revisions = new Dictionary<int, long>(__result.Count);
            foreach (var (zone, revision) in __result) revisions[zone] = revision + (state.Epoch << 40);
            (state.RevisionsIn, state.RevisionsEpoch, state.Revisions) = (__result, state.Epoch, revisions);
        }

        __result = state.Revisions;
    }

    static bool Same(object? before, IReadOnlySet<string> now) => ReferenceEquals(before, now) || before is IReadOnlySet<string> b && b.SetEquals(now);

    public static void Postfix(BuildingRegistry __instance, ref IReadOnlyList<BuildingSnapshot> __result)
    {
        State? state = null;
        try
        {
            if (!s_states.TryGetValue(__instance, out state)) return;
            var ours = state.Ours;
            if (ours.Count == 0)
            {
                if (state.Filtered) state.Epoch++;
                state.Filtered = false;
                return;
            }

            var hidden = LevelView.Mismatched;
            if (ReferenceEquals(state.In, __result) && ReferenceEquals(state.OursIn, ours) && ReferenceEquals(state.HiddenIn, hidden) && state.Out is { } cached)
            {
                __result = cached;
                return;
            }

            var placeOf = new int[__result.Count];
            var shown = Filter(__result, ours, hidden, placeOf);
            if (!state.Filtered || !Same(state.OursIn, ours) || !Same(state.HiddenIn, hidden)) state.Epoch++;
            (state.PlaceOf, state.Filtered) = (placeOf, true);
            (state.In, state.OursIn, state.HiddenIn, state.Out) = (__result, ours, hidden, shown);
            __result = shown;
        }
        catch
        {
            // the list as the game made it
            if (state is { Filtered: true }) (state.Filtered, state.Epoch) = (false, state.Epoch + 1);
        }
    }

    /// <summary>The sites without this mod's whole pieces and its broken ones the host must not draw.</summary>
    internal static IReadOnlyList<BuildingSnapshot> Filter(IReadOnlyList<BuildingSnapshot> all, IReadOnlySet<string> ours, IReadOnlySet<string> hidden, int[] placeOf)
    {
        var list = new List<BuildingSnapshot>(Math.Max(0, all.Count - ours.Count));
        for (int i = 0; i < all.Count; i++)
        {
            var s = all[i];
            bool shown = !ours.Contains(s.Id) || s.Destroyed && !hidden.Contains(s.Id);
            placeOf[i] = shown ? list.Count : -1;
            if (shown) list.Add(s);
        }

        return list;
    }
}

/// <summary>
/// A prefix on the internal <c>CombatSystem.StrikeWall(World, BuildSite, float, int attacker)</c>, which every blow on a wall goes through (a fight's
/// blow whose attack zone reaches it, and a raider's smash): on this mod's pieces only an enemy of the town does damage, a character whose faction is
/// hostile to the town's ruling faction. Any other blow does nothing; it answers "fallen" so a raider that is no enemy of the town gives up and plans
/// again instead of swinging at it forever. Other walls are the game's business.
/// </summary>
internal static class WallStrikes
{
    internal static MethodBase? Target() =>
        AccessTools.Method(typeof(CombatSystem), "StrikeWall", [typeof(World), typeof(BuildSite), typeof(float), typeof(int)]);

    public static bool Prefix(World world, BuildSite wall, int attacker, ref bool __result)
    {
        try
        {
            if (GateKeeper.Of(world) is not { } keeper) return true;
            var line = wall.WallParent is { } parent && world.Buildings.Find(parent) is { } owner ? owner : wall;
            if (!keeper.Walls.IsOurs(line) || keeper.Walls.MayStrike(world, line, attacker)) return true;
            __result = true;
            return false;
        }
        catch
        {
            return true;
        }
    }
}
