using System.Text.Json;
using System.Numerics;
using Meitou.Data.World;

namespace TownWalls;

/// <summary>
/// TownWalls.walls.json, written by the generator beside the map files: per town its shade and every wall placement of the town (old pieces and
/// the new ones) by run-time key "x.y:id" (BuildingKey.Of, the renderer's PlacementId).
/// </summary>
internal sealed class WallTable
{
    internal sealed record BannerMount(Vector2 A, Vector2 B, float Fraction);

    internal sealed record Town(string Name, string Shade, string ShadeName, int Old, int New, IReadOnlyList<string> Placements, IReadOnlyList<string> Gates,
        IReadOnlyList<(float X, float Z)> Xz)
    {
        internal IReadOnlyList<ZoneCoordinate> BannerZones { get; init; } = [];
    }

    internal IReadOnlyDictionary<string, List<BannerMount>> BannerMounts { get; private init; } = new Dictionary<string, List<BannerMount>>();

    internal IReadOnlyList<Town> Towns { get; private init; } = [];

    /// <summary>Placement key -> index into <see cref="Towns"/>.</summary>
    internal IReadOnlyDictionary<string, int> TownOf { get; private init; } = new Dictionary<string, int>();

    internal int Placements => TownOf.Count;

    /// <summary>The table in <paramref name="folder"/>, or null with the reason when it is missing or unreadable.</summary>
    internal static WallTable? Load(string folder, out string? problem)
    {
        problem = null;
        string path = Path.Combine(folder, "TownWalls.walls.json");
        if (!File.Exists(path))
        {
            problem = "no TownWalls.walls.json beside the mod";
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var towns = new List<Town>();
            var map = new Dictionary<string, int>(StringComparer.Ordinal);
            var mounts = new Dictionary<string, List<BannerMount>>(StringComparer.Ordinal);
            foreach (var t in doc.RootElement.GetProperty("towns").EnumerateArray())
            {
                var placements = t.GetProperty("placements").EnumerateArray().Select(p => p.GetString()!).ToList();
                var gates = t.TryGetProperty("gates", out var g) ? g.EnumerateArray().Select(p => p.GetString()!).ToList() : [];
                var xz = t.TryGetProperty("xz", out var x)
                    ? x.EnumerateArray().Select(p => (p[0].GetSingle(), p[1].GetSingle())).ToList()
                    : [];
                var town = new Town(t.GetProperty("town").GetString()!, t.GetProperty("shade").GetString()!,
                    t.TryGetProperty("shade_name", out var sn) ? sn.GetString() ?? "" : "", t.GetProperty("old").GetInt32(), t.GetProperty("new").GetInt32(),
                    placements, gates, xz);
                foreach (var p in placements) map.TryAdd(p, towns.Count);
                var bannerZones = new HashSet<ZoneCoordinate>();
                if (t.TryGetProperty("banner_mounts", out var bannerData))
                {
                    foreach (var mount in bannerData.EnumerateArray())
                    {
                        string? key = mount.GetProperty("key").GetString();
                        float fraction = mount.GetProperty("fraction").GetSingle();
                        var a = mount.GetProperty("a");
                        var b = mount.GetProperty("b");
                        var start = new Vector2(a[0].GetSingle(), a[1].GetSingle());
                        var end = new Vector2(b[0].GetSingle(), b[1].GetSingle());
                        if (key is null || !map.TryGetValue(key, out int owner) || owner != towns.Count || gates.Contains(key)
                            || !float.IsFinite(fraction) || fraction is < 0 or > 1 || start == end
                            || !ZoneCoordinate.TryParseFileName($"zone.{key.Split(':', 2)[0]}.zone", out var zone)) continue;
                        if (!mounts.TryGetValue(key, out var list)) mounts[key] = list = [];
                        list.Add(new BannerMount(start, end, fraction));
                        bannerZones.Add(zone);
                    }
                }
                towns.Add(town with { BannerZones = bannerZones.ToArray() });
            }
            return new WallTable { Towns = towns, TownOf = map, BannerMounts = mounts };
        }
        catch (Exception e)
        {
            problem = $"TownWalls.walls.json unreadable: {e.GetBaseException().Message}";
            return null;
        }
    }
}
