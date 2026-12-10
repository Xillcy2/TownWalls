using System.Collections.Concurrent;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Ogre;
using Meitou.Data.Physics;
using Meitou.Data.World;

namespace TownWalls;

internal static class WallBanners
{
    const string Objects = "Meitou.Game.Rendering.Objects.WorldObjects";
    const string Zone = "Meitou.Game.Rendering.Objects.ZoneObjects";
    const string Streamer = "Meitou.Game.Rendering.Objects.ObjectStreamer";
    static PropertyInfo? s_database, s_install, s_items, s_levels;
    static MethodInfo? s_reload;
    static readonly ConcurrentQueue<ZoneCoordinate> Pending = new();
    static readonly ConditionalWeakTable<GameInstall, ConcurrentDictionary<string, (Vector3 Min, Vector3 Max)?>> Bounds = new();
    static int s_warned;

    internal static string? RecordFor(string? faction) => faction?.ToLowerInvariant() switch
    {
        "1083-gamedata.base" => "43322-changes_otto.mod",
        "11624-dialogue (10).mod" => "43323-changes_otto.mod",
        "defaultempirefactionsid" => "43324-changes_otto.mod",
        "41162-dialogue.mod" => "43325-changes_otto.mod",
        "1088-gamedata.base" => "54552-Newwworld.mod",
        _ => null,
    };

    internal static MethodBase? LayTarget() =>
        AccessTools.TypeByName(Objects) is { } objects && AccessTools.TypeByName(Zone) is { } zone
            ? AccessTools.Method(objects, "LayPlacement", [zone, typeof(BuildingPlacement), typeof(TerrainHeightmap)]) : null;

    internal static string? MissingLay()
    {
        var objects = AccessTools.TypeByName(Objects);
        var zone = AccessTools.TypeByName(Zone);
        s_database = AccessTools.Property(objects, "Database");
        s_install = AccessTools.Property(objects, "Install");
        s_levels = AccessTools.Property(objects, "Levels");
        s_items = AccessTools.Property(zone, "Items");
        return s_database?.PropertyType == typeof(GameDatabase) && s_install?.PropertyType == typeof(GameInstall)
            && s_levels?.PropertyType == typeof(WorldLevelData) && s_items?.PropertyType == typeof(List<PlacedMesh>) ? null
            : "WorldObjects layout members";
    }

    internal static MethodBase? UpdateTarget() => AccessTools.TypeByName(Streamer) is { } streamer
        ? AccessTools.Method(streamer, "Update", [typeof(Vector3), typeof(float), typeof(int), typeof(bool)]) : null;

    internal static string? MissingReload()
    {
        s_reload = AccessTools.Method(AccessTools.TypeByName(Streamer), "Reload", [typeof(IEnumerable<ZoneCoordinate>)]);
        return s_reload is null ? "ObjectStreamer.Reload(IEnumerable<ZoneCoordinate>)" : null;
    }

    internal static void Changed(TownStates? before, TownStates after)
    {
        if (!Options.Current.FactionBanners || TownWallsMod.Table is not { } table) return;
        for (int i = 0; i < after.FactionId.Length; i++)
            if (before is null || i >= before.FactionId.Length
                || RecordFor(before.FactionId[i]) != RecordFor(after.FactionId[i]) || before.Ruined[i] != after.Ruined[i])
                Queue(table.Towns[i].BannerZones);
    }

    internal static void QueueAll()
    {
        if (TownWallsMod.Table is { } table)
            Queue(table.Towns.SelectMany(t => t.BannerZones).Distinct());
    }

    static void Queue(IEnumerable<ZoneCoordinate> zones)
    {
        foreach (var zone in zones) Pending.Enqueue(zone);
    }

    public static void AfterUpdate(object __instance)
    {
        if (Pending.IsEmpty || s_reload is null) return;
        var zones = new HashSet<ZoneCoordinate>();
        while (Pending.TryDequeue(out var zone)) zones.Add(zone);
        try { s_reload.Invoke(__instance, [zones]); }
        catch (Exception e) { Warn(e); }
    }

    public static void AfterLay(object __instance, object result, BuildingPlacement b, TerrainHeightmap map)
    {
        if (!Options.Current.FactionBanners || TownStates.Current is not { } states
            || TownWallsMod.Table is not { } table || !table.BannerMounts.TryGetValue(b.Key, out var mounts)
            || !table.TownOf.TryGetValue(b.Key, out int town) || town >= states.FactionId.Length || states.Ruined[town]
            || RecordFor(states.FactionId[town]) is not { } recordId || b.DestroyedOverride == true) return;

        try
        {
            var levels = (WorldLevelData)s_levels!.GetValue(__instance)!;
            if (b.DestroyedOverride is null && b.StateId is { } stateId
                && levels.Zones.TryGetValue(b.StateZone ?? b.Zone, out var zoneData)
                && zoneData.Find(stateId)?.GetBool("destroyed") == true) return;

            var db = (GameDatabase)s_database!.GetValue(__instance)!;
            if (db.Find(recordId) is not { Type: FcsRecordType.Building } flag) return;
            var items = (List<PlacedMesh>)s_items!.GetValue(result)!;
            var install = (GameInstall)s_install!.GetValue(__instance)!;
            var cache = Bounds.GetValue(install, _ => new(StringComparer.OrdinalIgnoreCase));
            var corners = new List<Vector3>();
            for (int i = items.Count - 1; i >= 0; i--)
            {
                var part = items[i];
                if (part.PlacementId != b.Key || part.Interior || part.ParentPlacementId is not null) continue;
                var bounds = cache.GetOrAdd(part.MeshPath, path =>
                    CollisionPaths.Resolve(install, path) is { } file && OgreMeshReader.TryReadBounds(file, out var mesh)
                        ? (mesh.Min, mesh.Max) : null);
                if (bounds is not { } box) continue;
                foreach (float x in new[] { box.Min.X, box.Max.X })
                    foreach (float y in new[] { box.Min.Y, box.Max.Y })
                        foreach (float z in new[] { box.Min.Z, box.Max.Z })
                            corners.Add(Vector3.Transform(new Vector3(x, y, z), part.Transform));
            }
            if (corners.Count == 0) return;
            float yMin = corners.Min(p => p.Y), yMax = corners.Max(p => p.Y);
            for (int i = 0; i < mounts.Count; i++)
            {
                var mount = mounts[i];
                Vector2 position = Vector2.Lerp(mount.A, mount.B, mount.Fraction);
                Vector2 span = mount.B - mount.A;
                Vector2 outward = Vector2.Normalize(new Vector2(-span.Y, span.X));
                if (Vector2.Dot(outward, position - Towns.Links[town].Centre) < 0) outward = -outward;
                float face = corners.Max(p => Vector2.Dot(new Vector2(p.X, p.Z) - position, outward));
                var front = position + outward * (face + 0.5f);
                var at = new Vector3(front.X, yMin + (yMax - yMin) * 0.55f, front.Y);
                var yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(-outward.Y, outward.X));
                string identity = $"{b.Key}/townwalls-banner-{i}";
                foreach (var part in WorldObjectLayout.Building(db, flag, identity, at, yaw, new BuildingState(false, null) { Identity = identity }))
                    items.Add(part with { ParentPlacementId = b.Key });
            }
        }
        catch (Exception e) { Warn(e); }
    }

    static void Warn(Exception e)
    {
        if (Interlocked.Exchange(ref s_warned, 1) == 0)
            TownWallsMod.Context?.LogError($"wall banners: {e.GetBaseException().Message}");
    }
}
