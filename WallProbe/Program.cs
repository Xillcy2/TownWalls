// WallProbe: the world as MeitouClient's own code sees it, for the Town Walls generator (Kenshi Modding/MeitouClient Notes/town-walls/gen).
// Read-only: loads the install and the given mods, writes one JSON file. Adapted from the World patch's WorldJobs + MoveProbe (0.18.0).
//
//   WallProbe world <game dir> <Kenshi root> <mods.cfg> <out.json> [--towns "A,B"] [--mod <name>=<path of its .mod>]...
//       towns: every placed town (name, type, faction, centre, radius); for the listed towns (all towns of type Town when none listed): housing
//       (ResidentHomes.Assign after ResidentRuins.Apply, as the game boots) and every placed building within radius + 600 m of the centre:
//       record, resolved position and rotation, collision footprint (BuildingFootprints, placed), Y range, town membership (TownBuildingBuilder
//       .MemberOf), wall facts (links together, link length x scale, link type, gate), state facts, and for wall pieces the building ground
//       (TerrainHeightmap.BuildingGroundAt) at both link ends and the middle.
//       walls: every BUILDING record with "links together": link length x scale, link type, gate, footprint in its own space.
//   WallProbe walkin <game dir> <Kenshi root> <mods.cfg> <tests.json> <out.json> [--mod ...]
//       tests.json: {"tests":[{"id","from":[x,z],"to":[x,z],"via":[x,z]}]}: a navmesh path from "from" to "to" (Meitou's own navmesh, built for the
//       zones around both); "via" (a gate's middle) reports how close the path passes.
//   WallProbe breach <game dir> <Kenshi root> <mods.cfg> <pieces.json> <out.json> [--mod ...]
//       pieces.json {"pieces":[{"key":"x.y:id","side":150}]}: for each wall piece, Meitou's own navmesh of the zones round it built twice, as the map
//       has it and with the piece broken (a runtime building of its own placement with DestroyedOverride, what the host adds for a broken town
//       construction site: rubble collision): a path across the piece's middle (side units out on both sides), and the gate codes on both sides.
//   WallProbe ground <game dir> <Kenshi root> <points.json> <out.json>
//       points.json {"points":[[x,z],...]}: TerrainHeightmap.BuildingGroundAt and HeightAt at each point.
using System.Numerics;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Nodes;

string gameDir = args[1];
AssemblyLoadContext.Default.Resolving += (ctx, name) =>
{
    var p = Path.Combine(gameDir, name.Name + ".dll");
    return File.Exists(p) ? ctx.LoadFromAssemblyPath(p) : null;
};
return WallProbe.Probe.Run(args);

namespace WallProbe
{
    using Meitou.Content;
    using Meitou.Data;
    using Meitou.Data.Fcs;
    using Meitou.Data.Gameplay;
    using Meitou.Data.Gameplay.Construction;
    using Meitou.Data.World;
    using Meitou.Simulation.Navigation;

    static class Probe
    {
        const float Around = 6000;   // 600 m round a town's radius

        public static int Run(string[] args)
        {
            string mode = args[0];
            var install = GameInstall.Open(args[2]);
            if (mode == "ground") return Ground(install, args[3], args[4]);
            string cfg = args[3];
            int rest = mode is "walkin" or "gates" or "parts" or "breach" ? 6 : 5;
            string outPath = args[rest - 1];
            var overrides = new Dictionary<string, string>(StringComparer.Ordinal);
            string? townList = null;
            for (int i = rest; i + 1 < args.Length; i += 2)
            {
                if (args[i] == "--towns") { townList = args[i + 1]; continue; }
                if (args[i] != "--mod") throw new ArgumentException($"unknown argument {args[i]}");
                int eq = args[i + 1].IndexOf('=');
                overrides[args[i + 1][..eq]] = args[i + 1][(eq + 1)..];
            }
            var order = LoadOrder.BaseGame(install);
            var available = LoadOrder.FindMods(install);
            var missing = new List<string>();
            var names = File.Exists(cfg) ? LoadOrder.ParseModsCfg(File.ReadAllLines(cfg)).ToList() : [];
            foreach (var n in overrides.Keys) if (!names.Contains(n)) names.Add(n);
            foreach (var name in names)
            {
                if (order.Entries.Any(e => e.Name == name + ".mod")) continue;
                if (overrides.TryGetValue(name, out var op)) order.Entries.Add(new LoadOrderEntry(name + ".mod", op));
                else if (available.TryGetValue(name, out var path)) order.Entries.Add(new LoadOrderEntry(name + ".mod", path));
                else missing.Add(name);
            }
            var t0 = DateTime.UtcNow;
            var g = new Game(install, order);
            Console.WriteLine($"loaded {order.Entries.Count} files ({missing.Count} missing), {g.Db.Records.Count} records, {(DateTime.UtcNow - t0).TotalSeconds:0} s");
            JsonObject result = mode switch
            {
                "world" => World(g, townList),
                "walkin" => Walkin(g, JsonNode.Parse(File.ReadAllText(args[4]))!["tests"]!.AsArray()),
                "parts" => Parts(g, JsonNode.Parse(File.ReadAllText(args[4]))!["ids"]!.AsArray()),
                "gates" => Gates(g, JsonNode.Parse(File.ReadAllText(args[4]))!["towns"]!.AsArray()),
                "breach" => Breach(g, JsonNode.Parse(File.ReadAllText(args[4]))!["pieces"]!.AsArray()),
                _ => throw new ArgumentException($"unknown mode {mode}"),
            };
            result["mode"] = mode;
            result["game"] = Path.GetFileName(args[1].TrimEnd('\\', '/'));
            result["order"] = new JsonArray(order.Entries.Select(e => (JsonNode)e.Name!).ToArray());
            result["missing"] = new JsonArray(missing.Select(x => (JsonNode)x!).ToArray());
            result["seconds"] = Math.Round((DateTime.UtcNow - t0).TotalSeconds);
            File.WriteAllText(outPath, result.ToJsonString());
            Console.WriteLine($"{mode}: {result["seconds"]} s -> {outPath}");
            return 0;
        }

        static JsonArray Arr(params double[] v) => new(v.Select(x => (JsonNode)Math.Round(x, 2)).ToArray());
        static JsonArray Hull(Vector2[] h) => new(h.Select(p => (JsonNode)Arr(p.X, p.Y)).ToArray());

        static int Ground(GameInstall install, string pointsPath, string outPath)
        {
            using var map = TerrainHeightmap.Open(install);
            var pts = JsonNode.Parse(File.ReadAllText(pointsPath))!["points"]!.AsArray();
            var res = new JsonArray();
            foreach (var p in pts)
            {
                double x = p![0]!.GetValue<double>(), z = p[1]!.GetValue<double>();
                res.Add(Arr(map.BuildingGroundAt(x, z), map.HeightAt(x, z)));
            }
            File.WriteAllText(outPath, new JsonObject { ["ground"] = res, ["water"] = WorldWater.Height }.ToJsonString());
            return 0;
        }

        static JsonObject World(Game g, string? townList)
        {
            var wanted = townList?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
            var layouts = new BuildingLayouts(g.Db, g.World.Interiors);
            int ruined = ResidentRuins.Apply(g.Db, g.World, layouts);
            var byTown = TownBuildings.Build(g.Db, g.World, layouts, (_, _) => 0f, contents: false);
            string? player = g.Db.Find(FactionData.PlayerId) is not null ? FactionData.PlayerId : null;
            var towns = new JsonArray();
            var chosen = new List<(TownPlacement P, TownData T)>();
            foreach (var (p, t) in g.Towns.OrderBy(x => x.Placement.InstanceId, StringComparer.Ordinal))
            {
                var faction = t.Faction is { } fid && g.Db.Find(fid) is { Type: FcsRecordType.Faction } fr ? FactionData.From(fr) : null;
                bool listed = wanted is null ? t.Type == TownType.Town : wanted.Contains(t.Name);
                var o = new JsonObject
                {
                    ["placement"] = p.InstanceId, ["town"] = p.TownId, ["name"] = t.Name, ["type"] = t.Type.ToString(), ["faction"] = t.Faction,
                    ["faction_name"] = faction?.Name, ["x"] = Math.Round(p.Position.X, 1), ["z"] = Math.Round(p.Position.Z, 1), ["radius"] = t.Radius,
                    ["listed"] = listed,
                };
                if (listed)
                {
                    chosen.Add((p, t));
                    var list = byTown.GetValueOrDefault(p.InstanceId) ?? [];
                    var housed = list.Count == 0 ? [] : ResidentHomes.Assign(g.Db, t, faction, list, player);
                    o["buildings"] = list.Count;
                    o["housed_squads"] = housed.Count;
                    o["homes"] = housed.Count(h => true) == 0 ? 0 : housed.Select(h => h.Building.Key).Distinct().Count();
                    var per = new JsonObject();
                    foreach (var grp in housed.GroupBy(h => h.Template.Id).OrderBy(x => x.Key, StringComparer.Ordinal)) per[grp.Key] = grp.Count();
                    o["by_template"] = per;
                    var gatesHoused = new JsonObject();
                    foreach (var (b, tp) in housed.Where(h => h.Building.IsGate)) gatesHoused[b.Key] = tp.Id;
                    o["gates_housed"] = gatesHoused;
                    o["default_resident"] = ResidentHomes.DefaultResident(t, faction)?.Id;
                }
                towns.Add(o);
            }

            var rows = new JsonArray();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var b in g.World.Buildings())
            {
                bool near = chosen.Any(c => Vector2.Distance(new(b.Position.X, b.Position.Z), new(c.P.Position.X, c.P.Position.Z)) <= c.T.Radius + Around);
                if (!near || !seen.Add(b.Key)) continue;
                if (BuildingPlacements.Resolve(b, g.Db, g.World, g.Terrain.BuildingGroundAt) is not { } r) continue;
                var rec = r.Record;
                if (rec.GetBool("is node") || rec.GetBool("is foliage") || rec.GetBool("is interior furniture")) continue;
                var data = BuildingBuildData.From(rec);
                var fp = g.Footprints.Wait(rec.StringId);
                var state = b.StateId is not null && g.World.Zones.TryGetValue(b.Zone, out var zdb) ? zdb.Find(b.StateId) : null;
                var town = g.MemberOf(r.Position, rec);
                var o = new JsonObject
                {
                    ["key"] = b.Key, ["zone"] = Arr(b.Zone.X, b.Zone.Y), ["iid"] = b.InstanceId, ["sid"] = rec.StringId, ["name"] = rec.Name,
                    ["pos"] = Arr(r.Position.X, r.Position.Y, r.Position.Z), ["rot"] = Arr(b.Rotation.W, b.Rotation.X, b.Rotation.Y, b.Rotation.Z),
                    ["inst_y"] = Math.Round(b.Position.Y, 2), ["town"] = town?.InstanceId, ["path_mode"] = rec.GetInt("path mode", 2),
                    ["destroyed"] = r.Destroyed,
                };
                if (fp is not null)
                {
                    o["hull"] = Hull(fp.Place(r.Position, b.Rotation));
                    o["y"] = Arr(fp.YMin, fp.YMax);
                }
                if (data.LinksTogether)
                {
                    o["wall"] = true;
                    o["link"] = Math.Round(data.LinkLength, 3);
                    o["link_type"] = data.LinkType;
                    var q = Quaternion.Normalize(b.Rotation);
                    var end = r.Position + Vector3.Transform(new Vector3(0, 0, data.LinkLength), q);
                    var mid = (r.Position + end) / 2;
                    o["ground"] = Arr(g.Terrain.BuildingGroundAt(r.Position.X, r.Position.Z), g.Terrain.BuildingGroundAt(mid.X, mid.Z), g.Terrain.BuildingGroundAt(end.X, end.Z));
                }
                if (data.IsWallGate) o["gate"] = true;
                if (rec.GetReferences("interior").Count > 0) o["interior"] = true;
                if (state is not null)
                {
                    o["state"] = b.StateId;
                    o["owner"] = state.GetString("owner faction ID");
                    o["residents_template"] = state.GetString("residents template");
                    if (state.Ints.ContainsKey("handleI")) o["handle"] = Arr(state.GetInt("handleC"), state.GetInt("handleI"), state.GetInt("handleS"));
                }
                rows.Add(o);
            }

            var walls = new JsonArray();
            foreach (var rec in g.Db.OfType(FcsRecordType.Building).Where(r => r.GetBool("links together")).OrderBy(r => r.StringId, StringComparer.Ordinal))
            {
                var data = BuildingBuildData.From(rec);
                var fp = g.Footprints.Wait(rec.StringId);
                var o = new JsonObject
                {
                    ["sid"] = rec.StringId, ["name"] = rec.Name, ["link"] = Math.Round(data.LinkLength, 3), ["link_type"] = data.LinkType,
                    ["gate"] = data.IsWallGate, ["scale"] = rec.GetFloat("scale", 1), ["subsections"] = new JsonArray(rec.GetReferences("wall subsections").Select(x => (JsonNode)x.TargetStringId!).ToArray()),
                };
                if (fp is not null) { o["hull_local"] = Hull(fp.Hull); o["y"] = Arr(fp.YMin, fp.YMax); }
                walls.Add(o);
            }
            return new JsonObject
            {
                ["records"] = g.Db.Records.Count, ["placed_buildings"] = g.World.Buildings().Count(), ["ruined"] = ruined,
                ["level_problems"] = new JsonArray(g.World.Problems().Select(i => (JsonNode)$"{i.Kind} {i.File} {i.StringId} {i.Message}"!).ToArray()),
                ["towns"] = towns, ["buildings"] = rows, ["walls"] = walls, ["water"] = WorldWater.Height,
            };
        }

        /// <summary>
        /// For each town: Meitou's navmesh of the zones round it, the gate-code pass over it (NavGateRegions.Label, as the host runs it), every gate
        /// within the town's reach with its two codes, and the code at points inside and outside. A town counts as walled for the game's raid rules
        /// (gate bashing, wall smashing, DESTINATION_NOT_BLOCKED_BY_FORTIFICATIONS) only when its inside code is above 0 and differs from outside.
        /// </summary>
        static JsonObject Gates(Game g, JsonArray towns)
        {
            var walker = new Walker(g);
            float footprint = g.Db.Find(Meitou.Data.Characters.CharacterGenerator.DefaultRaceId)?.GetFloat("pathfind footprint radius",
                GateCodeFlood.DefaultFootprint) ?? GateCodeFlood.DefaultFootprint;
            var byKey = g.World.Buildings().GroupBy(b => b.Key).ToDictionary(x => x.Key, x => x.First(), StringComparer.Ordinal);
            var res = new JsonArray();
            foreach (var t in towns)
            {
                string name = t!["name"]!.GetValue<string>();
                var centre = new Vector2(t["centre"]![0]!.GetValue<float>(), t["centre"]![1]!.GetValue<float>());
                float reach = t["reach"]!.GetValue<float>();
                var world = walker.WorldAround(centre, reach);
                var regions = NavGateRegions.Label(world, footprint);
                var gates = new JsonArray();
                foreach (var gl in regions.Gates)
                {
                    if (!byKey.TryGetValue(gl.Building, out var b) || Vector2.Distance(new(b.Position.X, b.Position.Z), centre) > reach) continue;
                    gates.Add(new JsonObject { ["key"] = gl.Building, ["codes"] = new JsonArray(gl.Codes.Select(c => (JsonNode)c).ToArray()),
                        ["ours"] = gl.Building.Contains("-TownWalls-") });
                }
                JsonArray Codes(string field)
                {
                    var a = new JsonArray();
                    foreach (var pt in t[field]!.AsArray())
                    {
                        var p = new Vector2(pt![0]!.GetValue<float>(), pt[1]!.GetValue<float>());
                        a.Add(walker.Snap(world, p) is { } s ? regions.CodeAt(s) : -9);
                    }
                    return a;
                }
                var o = new JsonObject
                {
                    ["town"] = name, ["zones"] = world.ZoneCount, ["gates"] = gates, ["inside"] = Codes("inside"), ["outside"] = Codes("outside"),
                    ["log"] = new JsonArray(regions.Log.Take(12).Select(l => (JsonNode)l!).ToArray()),
                };
                res.Add(o);
                Console.WriteLine($"{name}: {gates.Count} gates {string.Join(" ", gates.Select(x => x!["codes"]!.ToJsonString()))}; inside {o["inside"]!.ToJsonString()} outside {o["outside"]!.ToJsonString()}");
            }
            return new JsonObject { ["towns"] = res, ["zone_builds"] = walker.Builds, ["footprint"] = footprint };
        }

        /// <summary>For each BUILDING id: its destroyed flags and each part's normal and destroyed mesh and collision, and whether the files resolve.</summary>
        static JsonObject Parts(Game g, JsonArray ids)
        {
            var res = new JsonArray();
            foreach (var idNode in ids)
            {
                string id = idNode!.GetValue<string>();
                if (g.Db.Find(id) is not { } rec) { res.Add(new JsonObject { ["id"] = id, ["missing"] = true }); continue; }
                var parts = new JsonArray();
                foreach (var r in rec.GetReferences("parts"))
                {
                    if (g.Db.Find(r.TargetStringId) is not { } part) continue;
                    string F(string k) => part.Filenames.GetValueOrDefault(k, "");
                    string? Col(string path) => path.Length == 0 ? null : Meitou.Data.Physics.CollisionPaths.Resolve(g.Install, path);
                    string? Mesh(string path) => path.Length == 0 ? null
                        : GameFiles.Resolve(Path.Combine(g.Install.Root, path.TrimStart('.', '\\', '/').Replace('\\', '/'))) is { } f && File.Exists(f) ? f : null;
                    parts.Add(new JsonObject
                    {
                        ["part"] = part.Name, ["mesh"] = F("phs or mesh"), ["mesh_found"] = Mesh(F("phs or mesh")) is not null,
                        ["destroyed_mesh"] = F("destroyed mesh"), ["destroyed_mesh_found"] = Mesh(F("destroyed mesh")) is not null,
                        ["destroyed_collision"] = F("destroyed collision"), ["destroyed_collision_found"] = Col(F("destroyed collision")) is not null,
                    });
                }
                res.Add(new JsonObject
                {
                    ["id"] = id, ["name"] = rec.Name, ["destroyed_navmesh"] = rec.GetBool("destroyed navmesh"), ["wall_gate"] = rec.GetBool("is wall gate"),
                    ["materials"] = BuildingBuildData.From(rec).Target, ["hardness"] = rec.GetFloat("hardness"), ["parts"] = parts,
                    ["subsections"] = new JsonArray(rec.GetReferences("wall subsections").Select(x => (JsonNode)x.TargetStringId!).ToArray()),
                });
            }
            return new JsonObject { ["records"] = res };
        }

        /// <summary>A wall piece whole and broken: a path across its middle and the gate codes either side (see the header).</summary>
        static JsonObject Breach(Game g, JsonArray pieces)
        {
            float footprint = g.Db.Find(Meitou.Data.Characters.CharacterGenerator.DefaultRaceId)?.GetFloat("pathfind footprint radius",
                GateCodeFlood.DefaultFootprint) ?? GateCodeFlood.DefaultFootprint;
            var byKey = g.World.Buildings().GroupBy(b => b.Key).ToDictionary(x => x.Key, x => x.First(), StringComparer.Ordinal);
            var res = new JsonArray();
            foreach (var p in pieces)
            {
                string key = p!["key"]!.GetValue<string>();
                float side = p["side"]?.GetValue<float>() ?? 150;
                if (!byKey.TryGetValue(key, out var b) || BuildingPlacements.Resolve(b, g.Db, g.World, g.Terrain.BuildingGroundAt) is not { } r)
                {
                    res.Add(new JsonObject { ["key"] = key, ["missing"] = true });
                    continue;
                }

                var data = BuildingBuildData.From(r.Record);
                var q = Quaternion.Normalize(b.Rotation);
                var end = r.Position + Vector3.Transform(new Vector3(0, 0, data.LinkLength), q);
                var mid = new Vector2((r.Position.X + end.X) / 2, (r.Position.Z + end.Z) / 2);
                var along = Vector2.Normalize(new Vector2(end.X - r.Position.X, end.Z - r.Position.Z));
                var normal = new Vector2(-along.Y, along.X);
                var a = mid + normal * side;
                var c = mid - normal * side;
                var broken = b with { Key = key, WorldY = r.Position.Y, DestroyedOverride = true };
                var o = new JsonObject { ["key"] = key, ["record"] = r.Record.StringId, ["name"] = r.Record.Name, ["mid"] = Arr(mid.X, mid.Y),
                    ["link"] = Math.Round(data.LinkLength, 1), ["from"] = Arr(a.X, a.Y), ["to"] = Arr(c.X, c.Y) };
                foreach (var (label, walker) in new[] { ("whole", new Walker(g)), ("broken", new Walker(g, [broken])) })
                {
                    var path = walker.Path(a, c, mid);
                    var world = walker.WorldAround(mid, 3000);
                    var regions = NavGateRegions.Label(world, footprint);
                    int Code(Vector2 at) => walker.Snap(world, at) is { } s ? regions.CodeAt(s) : -9;
                    o[label] = new JsonObject
                    {
                        ["ok"] = path.Ok, ["why"] = path.Why, ["length"] = Math.Round(path.Length, 1),
                        ["via_distance"] = path.ViaDistance is { } vd ? Math.Round(vd, 1) : null,
                        ["codes"] = new JsonArray(Code(a), Code(c)), ["zone_builds"] = walker.Builds,
                    };
                    Console.WriteLine($"{key} {label}: {path.Ok} {path.Why} length {path.Length:0} via {path.ViaDistance:0}; codes {Code(a)} {Code(c)}");
                }

                res.Add(o);
            }

            return new JsonObject { ["pieces"] = res, ["footprint"] = footprint };
        }

        static JsonObject Walkin(Game g, JsonArray tests)
        {
            var walker = new Walker(g);
            var res = new JsonArray();
            foreach (var t in tests)
            {
                var from = new Vector2(t!["from"]![0]!.GetValue<float>(), t["from"]![1]!.GetValue<float>());
                var to = new Vector2(t["to"]![0]!.GetValue<float>(), t["to"]![1]!.GetValue<float>());
                Vector2? via = t["via"] is JsonArray v ? new Vector2(v[0]!.GetValue<float>(), v[1]!.GetValue<float>()) : null;
                var r = walker.Path(from, to, via);
                var o = new JsonObject { ["id"] = t["id"]!.GetValue<string>(), ["ok"] = r.Ok, ["why"] = r.Why, ["length"] = Math.Round(r.Length, 1) };
                if (r.ViaDistance is { } vd) o["via_distance"] = Math.Round(vd, 1);
                if (r.End is { } e) o["end"] = Arr(e.X, e.Y);
                res.Add(o);
                Console.WriteLine($"{t["id"]}: {r.Ok} {r.Why}");
            }
            return new JsonObject { ["results"] = res, ["zone_builds"] = walker.Builds };
        }
    }

    sealed class Game
    {
        public readonly GameInstall Install;
        public readonly GameDatabase Db;
        public readonly WorldLevelData World;
        public readonly TerrainHeightmap Terrain;
        public readonly BuildingFootprints Footprints;
        public readonly List<(TownPlacement Placement, TownData Town)> Towns;
        static readonly MethodInfo MemberOfMethod = typeof(TownBuildings).Assembly.GetType("Meitou.Data.World.TownBuildingBuilder")!
            .GetMethod("MemberOf", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)
            ?? throw new MissingMethodException("TownBuildingBuilder.MemberOf not found: not the game version this tool was written for");

        public Game(GameInstall install, LoadOrder order)
        {
            Install = install;
            Db = GameDatabase.Load(order);
            World = WorldLevelData.Load(install, order, includeInteriors: true);
            Terrain = TerrainHeightmap.Open(install);
            Footprints = new BuildingFootprints(install, Db, World);
            Towns = [.. World.Towns().Select(t => (t, rec: Db.Find(t.TownId))).Where(x => x.rec is { Type: FcsRecordType.Town }).Select(x => (x.t, TownData.From(x.rec!)))];
        }

        public TownPlacement? MemberOf(Vector3 at, GameRecord rec) => (TownPlacement?)MemberOfMethod.Invoke(null, [Towns, at, rec]);
    }

    /// <summary>A path on Meitou's own navmesh between two points, built for the zones round both (the World patch's walk-in test without an overlay).</summary>
    sealed class Walker
    {
        readonly Game g;
        readonly ZoneGeometryGatherer gatherer;
        readonly NavBuildSettings settings = new();
        readonly Dictionary<ZoneCoordinate, ZoneNavMesh> kept = [];
        public long Builds;

        public Walker(Game g, IEnumerable<BuildingPlacement>? runtime = null)
        {
            this.g = g;
            var buildings = new NavRuntimeBuildings();
            foreach (var p in runtime ?? []) buildings.Add(p);
            gatherer = new ZoneGeometryGatherer(g.Install, g.Db, g.World, new CollisionCache(g.Install), buildings);
        }

        public sealed record Result(bool Ok, string Why, float Length = 0, float? ViaDistance = null, Vector2? End = null);

        ZoneNavMesh Build(ZoneCoordinate z)
        {
            if (kept.TryGetValue(z, out var m)) return m;
            m = NavMeshPipeline.BuildZone(gatherer, gatherer.Gather(z), settings, out _, out _);
            Builds++;
            return kept[z] = m;
        }

        Vector3 Ground(Vector2 p) => new(p.X, Math.Max(g.Terrain.HeightAt(p.X, p.Y), WorldWater.Height), p.Y);

        /// <summary>The navmesh of every zone within <paramref name="reach"/> of a point, one zone more round it (kept closure as the game).</summary>
        public NavWorld WorldAround(Vector2 c, float reach)
        {
            var a = WorldLayout.ZoneOf(c.X - reach, c.Y - reach);
            var b = WorldLayout.ZoneOf(c.X + reach, c.Y + reach);
            var want = new HashSet<ZoneCoordinate>();
            for (int x = Math.Min(a.X, b.X) - 1; x <= Math.Max(a.X, b.X) + 1; x++)
                for (int y = Math.Min(a.Y, b.Y) - 1; y <= Math.Max(a.Y, b.Y) + 1; y++)
                    if (new ZoneCoordinate(x, y) is { IsInsideGrid: true } n) want.Add(n);
            var full = want.ToDictionary(z => z, Build);
            var resolved = ZoneKeptClosure.Resolve(full, settings);
            var world = NavWorld.Empty;
            foreach (var (z, keep) in resolved) world = world.With(full[z].WithKept(keep).WithoutPruned());
            return world;
        }

        /// <summary>A point on the navmesh at or near <paramref name="p"/> (up to 30 m round it).</summary>
        public Vector3? Snap(NavWorld world, Vector2 p)
        {
            var s = Ground(p);
            if (world.TryFindPolygon(s, NavQuery.StartSnap, out _, out var sn)) return sn;
            for (float r = 30; r <= 300; r += 30)
                for (int k = 0; k < 16; k++)
                {
                    var q = Ground(new Vector2(p.X + r * MathF.Cos(k * MathF.PI / 8), p.Y + r * MathF.Sin(k * MathF.PI / 8)));
                    if (world.TryFindPolygon(q, NavQuery.StartSnap, out _, out var qs)) return qs;
                }
            return null;
        }

        public Result Path(Vector2 from2, Vector2 to2, Vector2? via)
        {
            var want = new HashSet<ZoneCoordinate>();
            var a = WorldLayout.ZoneOf(from2.X, from2.Y);
            var b = WorldLayout.ZoneOf(to2.X, to2.Y);
            int x0 = Math.Min(a.X, b.X) - 1, x1 = Math.Max(a.X, b.X) + 1, y0 = Math.Min(a.Y, b.Y) - 1, y1 = Math.Max(a.Y, b.Y) + 1;
            for (int x = x0; x <= x1; x++)
                for (int y = y0; y <= y1; y++)
                    if (new ZoneCoordinate(x, y) is { IsInsideGrid: true } n) want.Add(n);
            var full = want.ToDictionary(z => z, Build);
            var resolved = ZoneKeptClosure.Resolve(full, settings);
            var world = NavWorld.Empty;
            foreach (var (c, keep) in resolved) world = world.With(full[c].WithKept(keep).WithoutPruned());
            Vector3? Snap(Vector2 p)
            {
                var s = Ground(p);
                if (world.TryFindPolygon(s, NavQuery.StartSnap, out _, out var sn)) return sn;
                for (float r = 30; r <= 300; r += 30)
                    for (int k = 0; k < 16; k++)
                    {
                        var q = Ground(new Vector2(p.X + r * MathF.Cos(k * MathF.PI / 8), p.Y + r * MathF.Sin(k * MathF.PI / 8)));
                        if (world.TryFindPolygon(q, NavQuery.StartSnap, out _, out var qs)) return qs;
                    }
                return null;
            }
            if (Snap(from2) is not { } start) return new Result(false, "the start is off the navmesh");
            if (Snap(to2) is not { } goal) return new Result(false, "the goal is off the navmesh");
            var path = new NavQuery(world).FindPath(start, goal);
            if (!path.Found) return new Result(false, "no path");
            float length = 0;
            for (int i = 1; i < path.Points.Count; i++) length += Vector3.Distance(path.Points[i - 1], path.Points[i]);
            var end = path.Points[^1];
            float? vd = null;
            if (via is { } v)
            {
                float best = float.MaxValue;
                for (int i = 1; i < path.Points.Count; i++)
                {
                    var p = new Vector2(path.Points[i - 1].X, path.Points[i - 1].Z);
                    var q = new Vector2(path.Points[i].X, path.Points[i].Z);
                    var ab = q - p;
                    float t = ab.LengthSquared() < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(v - p, ab) / ab.LengthSquared(), 0, 1);
                    best = Math.Min(best, Vector2.Distance(p + ab * t, v));
                }
                vd = best;
            }
            bool reached = Vector2.Distance(new(end.X, end.Z), new(goal.X, goal.Z)) <= 30;
            return new Result(reached, reached ? "path found" : "the path stops short", length, vd, new Vector2(end.X, end.Z));
        }
    }
}
