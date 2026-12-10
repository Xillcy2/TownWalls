using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;
using Meitou.Simulation.Navigation;

namespace TownWalls;

/// <summary>One wall piece of the table as the loaded world has it: its two link ends (start and far end), a gate or not.</summary>
internal sealed record PieceView(string Key, int Town, bool New, bool Gate, Vector2 Start, Vector2 End, string Record);

/// <summary>A new wall piece standing in a building another mod placed: how deep (world units), the building and the file that placed it.</summary>
internal sealed record Conflict(string Piece, string Town, bool Gate, Vector2 At, float Depth, string Building, string Source);

/// <summary>What the level view found (published whole).</summary>
internal sealed record LevelReport(int[] NewFound, int[] NewWanted, int[] OldFound, int[] OldWanted, IReadOnlyDictionary<string, PieceView> Pieces,
    IReadOnlyList<Conflict> Conflicts, long Ms, string? Problem)
{
    internal int NewTotal => NewFound.Sum();
    internal int NewWantedTotal => NewWanted.Sum();
}

/// <summary>
/// The host side's look at the loaded world (once per game start), on a worker. It reads the level data the renderer and the simulation share
/// (GameHost.Scene.Objects.Levels), found through a postfix on the once-a-frame <c>BuildingSync.UpdateBuildings</c> (which holds the host):
/// <list type="bullet">
/// <item>census: how many of the table's pieces, new and old, are in the world (a missing map layer, or another map mod that replaced a zone, shows here);</item>
/// <item>each piece's two link ends, so "near" measures to the whole length of a wall section (0.1.0 measured to its start point only);</item>
/// <item>conflicts: each new piece is tested against the collision footprints (Meitou's own, BuildingFootprints) of every building within 60 m that a
/// file other than the base game and this mod placed; one that sinks more than 0.5 m into such a building is listed with the building's name and the
/// file that placed it. The base game was checked clean when the walls were made, so a conflict is always another mod's building.</item>
/// </list>
/// </summary>
internal static class LevelView
{
    static FieldInfo? s_host;
    static object? s_hostObject;
    static int s_frames;
    static Task? s_job;

    /// <summary>The report (null until the worker is done).</summary>
    internal static volatile LevelReport? Report;

    /// <summary>
    /// Breakable pieces the loaded world does not hold as this mod placed them (missing, or another building in their place: a later map mod, a
    /// faction's building swap): never drawn as broken, so no rubble appears where no wall of this mod stands. Empty until the look is done.
    /// </summary>
    internal static volatile IReadOnlySet<string> Mismatched = new HashSet<string>(StringComparer.Ordinal);

    internal static MethodBase? Target()
    {
        var sync = AccessTools.TypeByName("Meitou.Game.Host.WorldSync.BuildingSync");
        var host = AccessTools.TypeByName("Meitou.Game.GameHost");
        if (sync is null || host is null) return null;
        s_host = sync.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).FirstOrDefault(f => f.FieldType == host);
        return AccessTools.Method(sync, "UpdateBuildings", Type.EmptyTypes);
    }

    internal static string? Missing() => s_host is null ? "BuildingSync's GameHost field" : null;

    /// <summary>The host's members this reads, by name (the check program lists them).</summary>
    internal static IEnumerable<(string What, bool Found)> Members()
    {
        var host = AccessTools.TypeByName("Meitou.Game.GameHost");
        var scene = host is null ? null : AccessTools.Field(host, "Scene")?.FieldType;
        var objects = scene is null ? null : AccessTools.Field(scene, "Objects")?.FieldType;
        yield return ("GameHost.Scene", scene is not null);
        yield return ("GameHost.Install", host is not null && AccessTools.Field(host, "Install")?.FieldType == typeof(GameInstall));
        yield return ("WorldScene.Objects", objects is not null);
        yield return ("WorldScene.Database", scene is not null && AccessTools.Field(scene, "Database")?.FieldType == typeof(GameDatabase));
        yield return ("WorldObjects.Levels", objects is not null && AccessTools.Property(objects, "Levels")?.PropertyType == typeof(WorldLevelData));
    }

    /// <summary>Once a frame on the host thread: takes the host and starts the worker once.</summary>
    public static void Postfix(object __instance)
    {
        try
        {
            if (s_hostObject is null)
            {
                s_hostObject = s_host?.GetValue(__instance);
                if (s_hostObject is null) return;
            }

            s_frames++;
            if (s_job is null && s_frames > 30 && TownWallsMod.Table is { } table)
            {
                var host = s_hostObject;
                s_job = Task.Run(() =>
                {
                    var report = Look(host, table);
                    Report = report;
                    if (report.Problem is null) Mismatched = MismatchedPieces(report);
                    Log(report);
                });
            }
        }
        catch (Exception e)
        {
            if (s_frames < 2) TownWallsMod.Context?.LogError($"level view: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>The breakable pieces the world does not hold as placed: not there, or there as another record.</summary>
    internal static HashSet<string> MismatchedPieces(LevelReport report)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in WallCatalog.Pieces)
            if (!report.Pieces.TryGetValue(p.Key, out var seen) || !string.Equals(seen.Record, p.Record, StringComparison.Ordinal)) set.Add(p.Key);
        return set;
    }

    /// <summary>The worker: census, piece ends, conflicts.</summary>
    static LevelReport Look(object host, WallTable table)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        int n = table.Towns.Count;
        int[] newFound = new int[n], newWanted = new int[n], oldFound = new int[n], oldWanted = new int[n];
        try
        {
            if (Field(host, "Scene") is not { } scene || Field(scene, "Objects") is not { } objects
                    || Property(objects, "Levels") is not WorldLevelData levels || Field(scene, "Database") is not GameDatabase db
                    || Field(host, "Install") is not GameInstall install)
                return new([], [], [], [], new Dictionary<string, PieceView>(), [], 0, "the game's level data is not reachable");

            // what the table wants
            var wanted = new Dictionary<string, (int Town, bool New, bool Gate)>(StringComparer.Ordinal);
            for (int t = 0; t < n; t++)
            {
                var town = table.Towns[t];
                var gates = town.Gates.ToHashSet(StringComparer.Ordinal);
                for (int i = 0; i < town.Placements.Count; i++)
                {
                    bool isNew = i >= town.Old;
                    if (wanted.TryAdd(town.Placements[i], (t, isNew, gates.Contains(town.Placements[i]))))
                    {
                        if (isNew) newWanted[t]++;
                        else oldWanted[t]++;
                    }
                }
            }

            // every placed building: ours by key, the others in a grid for the conflict test
            var pieces = new Dictionary<string, PieceView>(StringComparer.Ordinal);
            var placementOf = new Dictionary<string, BuildingPlacement>(StringComparer.Ordinal);
            var grid = new Dictionary<(int, int), List<BuildingPlacement>>();
            foreach (var b in levels.Buildings())
            {
                if (wanted.TryGetValue(b.Key, out var w))
                {
                    if (!pieces.ContainsKey(b.Key) && db.Find(b.BuildingId) is { } record)
                    {
                        float link = BuildingBuildData.From(record).LinkLength;
                        var start = new Vector2(b.Position.X, b.Position.Z);
                        var far = Vector3.Transform(new Vector3(0, 0, link), Quaternion.Normalize(b.Rotation));
                        pieces[b.Key] = new PieceView(b.Key, w.Town, w.New, w.Gate, start, start + new Vector2(far.X, far.Z), record.StringId);
                        placementOf[b.Key] = b;
                        if (w.New) newFound[w.Town]++;
                        else oldFound[w.Town]++;
                    }
                    continue;
                }

                if (BaseOrOurs(b.InstanceId)) continue;
                var cell = Cell(b.Position.X, b.Position.Z);
                if (!grid.TryGetValue(cell, out var list)) grid[cell] = list = [];
                list.Add(b);
            }

            var conflicts = grid.Count == 0 ? [] : Conflicts(install, db, levels, table, pieces, placementOf, grid);
            return new LevelReport(newFound, newWanted, oldFound, oldWanted, pieces, conflicts, watch.ElapsedMilliseconds, null);
        }
        catch (Exception e)
        {
            return new LevelReport(newFound, newWanted, oldFound, oldWanted, new Dictionary<string, PieceView>(), [], watch.ElapsedMilliseconds,
                $"{e.GetType().Name}: {e.Message}");
        }
    }

    const float CellSize = 1000, Near = 600, MinDepth = 5;

    static (int, int) Cell(float x, float z) => ((int)MathF.Floor(x / CellSize), (int)MathF.Floor(z / CellSize));

    static List<Conflict> Conflicts(GameInstall install, GameDatabase db, WorldLevelData levels, WallTable table, Dictionary<string, PieceView> pieces,
        Dictionary<string, BuildingPlacement> placementOf, Dictionary<(int, int), List<BuildingPlacement>> grid)
    {
        var footprints = new BuildingFootprints(install, db, levels);
        var result = new List<Conflict>();
        foreach (var piece in pieces.Values.Where(p => p.New).OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var mine = placementOf[piece.Key];
            if (footprints.Wait(mine.BuildingId) is not { } own) continue;
            var ownHull = own.Place(mine.Position, mine.Rotation);
            var middle = (piece.Start + piece.End) / 2;
            var (cx, cz) = Cell(middle.X, middle.Y);
            Conflict? worst = null;
            for (int dx = -1; dx <= 1; dx++)
            for (int dz = -1; dz <= 1; dz++)
            {
                if (!grid.TryGetValue((cx + dx, cz + dz), out var list)) continue;
                foreach (var b in list)
                {
                    if (Vector2.Distance(new(b.Position.X, b.Position.Z), middle) > Near + Vector2.Distance(piece.Start, piece.End)) continue;
                    if (db.Find(b.BuildingId) is not { } record || record.GetBool("is node") || record.GetBool("is foliage")
                            || record.GetBool("is interior furniture")) continue;
                    if (footprints.Wait(b.BuildingId) is not { } fp || fp.Hull.Length < 3) continue;
                    if (mine.WorldY is { } ya && b.WorldY is { } yb && (ya + own.YMax < yb + fp.YMin - MinDepth || yb + fp.YMax < ya + own.YMin - MinDepth))
                        continue;   // one stands well above the other (a bridge, a roof)
                    float depth = Geometry.Overlap(ownHull, fp.Place(b.Position, b.Rotation));
                    if (depth <= MinDepth || worst is { } w && w.Depth >= depth) continue;
                    worst = new Conflict(piece.Key, table.Towns[piece.Town].Name, piece.Gate, middle, depth, record.Name, Source(b.InstanceId));
                }
            }

            if (worst is not null) result.Add(worst);
        }

        return result;
    }

    /// <summary>The file that placed an instance, from its id ("12-rebirth-INGAME" -> rebirth); the id itself when it has no such part.</summary>
    internal static string Source(string instanceId)
    {
        string id = instanceId.EndsWith("-INGAME", StringComparison.OrdinalIgnoreCase) ? instanceId[..^7] : instanceId;
        int dash = id.IndexOf('-');
        return dash >= 0 && dash < id.Length - 1 ? id[(dash + 1)..] : id;
    }

    static readonly HashSet<string> BaseFiles = new(StringComparer.OrdinalIgnoreCase)
        { "gamedata", "gamedata.base", "Newwworld", "Newwworld.mod", "Dialogue", "Dialogue.mod", "rebirth", "rebirth.mod", "TownWalls", "TownWalls.mod" };

    /// <summary>Placed by the base game (checked clean when the walls were made) or by this mod.</summary>
    internal static bool BaseOrOurs(string instanceId) => BaseFiles.Contains(Source(instanceId));

    static void Log(LevelReport r)
    {
        var c = TownWallsMod.Context;
        if (c is null) return;
        if (r.Problem is { } p) { c.LogError($"level view: {p}"); return; }
        c.Log($"level view: {r.NewTotal} of {r.NewWantedTotal} new pieces and {r.OldFound.Sum()} of {r.OldWanted.Sum()} old wall pieces in this world; "
            + $"{r.Conflicts.Count} new pieces stand in buildings of other mods ({r.Ms} ms)"
            + (Mismatched.Count > 0 ? $"; {Mismatched.Count} breakable pieces are not in the world as placed (they never show as broken), e.g. {Mismatched.First()}" : ""));
        foreach (var x in r.Conflicts.Take(10))
            c.Log($"  conflict: {x.Town}: {(x.Gate ? "gate" : "wall")} {x.Piece} stands {x.Depth / 10:0.0} m inside '{x.Building}' (placed by {x.Source}) at {x.At.X:0} {x.At.Y:0}");
    }

    static object? Field(object o, string name) => AccessTools.Field(o.GetType(), name)?.GetValue(o);
    static object? Property(object o, string name) => AccessTools.Property(o.GetType(), name)?.GetValue(o);
}

/// <summary>Plane geometry for the conflict test and "near".</summary>
internal static class Geometry
{
    /// <summary>
    /// How far two convex polygons overlap: the smallest overlap of their shadows on every edge normal of both (separating axis test); 0 when a gap
    /// separates them.
    /// </summary>
    internal static float Overlap(Vector2[] a, Vector2[] b)
    {
        if (a.Length < 3 || b.Length < 3) return 0;
        float least = float.MaxValue;
        foreach (var poly in new[] { a, b })
        {
            for (int i = 0; i < poly.Length; i++)
            {
                var edge = poly[(i + 1) % poly.Length] - poly[i];
                if (edge.LengthSquared() < 1e-6f) continue;
                var axis = Vector2.Normalize(new Vector2(-edge.Y, edge.X));
                var (a0, a1) = Shadow(a, axis);
                var (b0, b1) = Shadow(b, axis);
                float o = MathF.Min(a1, b1) - MathF.Max(a0, b0);
                if (o <= 0) return 0;
                least = MathF.Min(least, o);
            }
        }

        return least == float.MaxValue ? 0 : least;
    }

    static (float, float) Shadow(Vector2[] poly, Vector2 axis)
    {
        float lo = float.MaxValue, hi = float.MinValue;
        foreach (var p in poly)
        {
            float d = Vector2.Dot(p, axis);
            lo = MathF.Min(lo, d);
            hi = MathF.Max(hi, d);
        }
        return (lo, hi);
    }

    /// <summary>The distance from a point to the segment a-b.</summary>
    internal static float ToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        float len = ab.LengthSquared();
        float t = len < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(p - a, ab) / len, 0, 1);
        return Vector2.Distance(p, a + ab * t);
    }
}
