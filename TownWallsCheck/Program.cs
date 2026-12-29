using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.World;
using Meitou.Data.Fcs;
using Meitou.Modding;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Locks;
using TownWalls;

// Offline checks of Town Walls against the game it was built for (see TownWallsCheck.csproj). Exit code = the number of failures.
string gameDir = Environment.GetEnvironmentVariable("MEITOU_GAME_DIR") is { Length: > 0 } env ? env
    : typeof(Program).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "GameDir")?.Value ?? "";
Console.WriteLine($"game: {gameDir}");

// The game DLLs this check references are copied beside it; anything they need in turn (Silk.NET, Bepu...) comes from the game folder.
AppDomain.CurrentDomain.AssemblyResolve += (_, e) => FromGame(gameDir, e.Name);

int failures = 0;
string mode = args.FirstOrDefault() ?? "all";

if (mode is "all" or "hooks") CheckHooks();
if (mode is "all" or "compile") CheckCompile();
if (mode is "all" or "members") CheckMembers();
if (mode is "all" or "settings") CheckSettings();
if (mode is "all" or "tint") CheckTint();
if (mode is "all" or "geometry") CheckGeometry();
if (mode is "all" or "gates") CheckGates();
if (mode is "all" or "save") CheckSave();
if (mode is "all" or "walls") CheckWalls();
if (mode is "all" or "catalog") CheckCatalog();
if (mode is "all" or "console") CheckConsole();
if (mode is "all" or "rounds") CheckRounds();
if (mode is "banners") CheckBannerLayout(args[1], args[2]);

Console.WriteLine(failures == 0 ? "ALL PASS" : $"{failures} FAILED");
return failures;

void Check(bool ok, string what)
{
    Console.WriteLine((ok ? "PASS " : "FAIL ") + what);
    if (!ok) failures++;
}

void CheckHooks()
{
    var harmony = new Harmony("townwalls.check");
    foreach (var hook in Hooks.All)
    {
        string? problem = Hooks.Problem(hook);
        Check(problem is null, $"{hook.Name}: {problem ?? Describe(hook.Find()!)}");
        if (problem is not null) continue;

        try
        {
            harmony.Patch(hook.Find()!, hook.Prefix, hook.Postfix);
            Check(true, $"{hook.Name}: patch applied");
        }
        catch (Exception e)
        {
            Check(false, $"{hook.Name}: patch refused: {e.GetBaseException().Message}");
        }
    }

    harmony.UnpatchAll("townwalls.check");
}

void CheckCompile()
{
    // Every method of the mod compiled against this game: a game member the DLL names that this game lacks (or changed) fails here, not in a player's game.
    int ok = 0;
    var bad = new List<string>();
    foreach (var type in typeof(TownWallsMod).Assembly.GetTypes())
    {
        if (type.ContainsGenericParameters) continue;
        foreach (var m in type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                     .Cast<MethodBase>().Concat(type.GetConstructors(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)))
        {
            if (m.IsAbstract || m.ContainsGenericParameters || m.GetMethodBody() is null) continue;
            try
            {
                RuntimeHelpers.PrepareMethod(m.MethodHandle);
                ok++;
            }
            catch (Exception e)
            {
                bad.Add($"{type.Name}.{m.Name}: {e.GetBaseException().GetType().Name}: {e.GetBaseException().Message}");
            }
        }
    }

    Check(bad.Count == 0, $"compile: {ok} methods compiled against this game{(bad.Count > 0 ? "; refused: " + string.Join(" | ", bad.Take(8)) : "")}");
}

void CheckMembers()
{
    foreach (var (what, found) in LevelView.Members()) Check(found, $"members: {what}");
}

void CheckSettings()
{
    // The game builds the group with an internal constructor (ModSettingsGroup(modId, name, target)); it throws on a setting it refuses.
    try
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var page = new TownWallsSettings();
        object?[] arguments = ["TownWalls", "Town Walls", page];
        var group = (ModSettingsGroup)Activator.CreateInstance(typeof(ModSettingsGroup), flags, null, arguments, null)!;
        var shown = group.Settings.Select(s => $"{s.Label} [{s.Kind}{(s.SubGroup is { Length: > 0 } g ? $" in {g}" : "")}]");
        Check(group.Settings.Count == 35, $"settings: {group.Settings.Count} accepted: {string.Join(" | ", shown.Take(12))} ...");
        // the keys the game keeps the player's values under: the property names, in declaration order, as 0.3.0's (the collision switch gone)
        string[] keys = [nameof(TownWallsSettings.Shades), nameof(TownWallsSettings.Strength), nameof(TownWallsSettings.ShadesFollow),
            nameof(TownWallsSettings.BurntRuins), nameof(TownWallsSettings.FactionBanners), nameof(TownWallsSettings.GatesAtNight), nameof(TownWallsSettings.RaidLockdown),
            nameof(TownWallsSettings.GateLabels), nameof(TownWallsSettings.RepairGates), nameof(TownWallsSettings.RepairGameGates),
            nameof(TownWallsSettings.BreakableWalls), nameof(TownWallsSettings.RebuildDays), .. TownWallsSettings.TownRows];
        Check(group.Settings.Select(s => s.Key).SequenceEqual(keys), "settings: keys and order as 0.3.0's page (less the collision switch)");
        string Section(string key) => group.Settings.First(x => x.Key == key).SubGroup ?? "";
        Check(Section(nameof(TownWallsSettings.Shades)) == "" && Section(nameof(TownWallsSettings.BurntRuins)) == ""
              && Section(nameof(TownWallsSettings.RaidLockdown)) == "Gates" && Section(nameof(TownWallsSettings.RepairGameGates)) == "Gates"
              && Section(nameof(TownWallsSettings.RebuildDays)) == "Walls" && TownWallsSettings.TownRows.All(k => Section(k) == "Shade of each town"),
            "settings: sections Gates, Walls and Shade of each town");
        var o = page.ToOptions();
        Check(o.Shades && !o.FollowFaction && o.BurntRuins && o.Night == TownWallsSettings.NightLikeTown && !o.RaidLockdown && o.GateLabels
                && o.RepairGates && !o.RepairGameGates && o.BreakableWalls && o.RebuildDays == 2,
            $"settings: defaults read as {o.Describe()}");
        var days = group.Settings.FirstOrDefault(x => x.Key == nameof(TownWallsSettings.RebuildDays));
        Check(days is not null && days.Min == 0.5 && days.Max == 10 && $"{days.Kind}" == "Slider", $"settings: rebuild time slider 0.5 to 10 days ({days?.Kind})");
        page.Shades = false;
        page.RepairGates = false;
        bool Visible(string key) => group.Settings.First(x => x.Key == key).Visible;
        Check(!Visible(nameof(TownWallsSettings.Strength)) && !Visible(TownWallsSettings.TownRows[0]) && !Visible(nameof(TownWallsSettings.RepairGameGates))
              && Visible(nameof(TownWallsSettings.RebuildDays)) && Visible(nameof(TownWallsSettings.RepairGates)),
            "settings: the game hides the strength and the town rows with shades off, the game-gate row with repair off; the rebuild time stays while walls break");
    }
    catch (Exception e)
    {
        Check(false, $"settings refused: {e.GetBaseException().Message}");
    }

    var v = new TownWallsSettings { Shades = true, ShadesFollow = TownWallsSettings.FollowFaction };
    Check(v.ShadeRowsShown && !v.TownRowsShown, "settings: town rows hidden while shades follow the ruling faction");
    var r = new TownWallsSettings { RepairGates = false, BreakableWalls = false };
    Check(!r.GameGateRowShown && !r.RebuildRowShown && new TownWallsSettings().RebuildRowShown, "settings: the rebuild time hidden while nothing is rebuilt");
    Check(new TownWallsSettings { RebuildDays = 99 }.ToOptions().RebuildDays == 10 && new TownWallsSettings { RebuildDays = double.NaN }.ToOptions().RebuildDays == 2,
        "settings: a rebuild time out of range is clamped");
    string hint = typeof(TownWallsSettings).GetProperty(nameof(TownWallsSettings.RaidLockdown))!.GetCustomAttribute<SettingAttribute>()!.Hint;
    Check(hint.Contains("counts as walled") && hint.Contains("openings"), "settings: the raid lockdown hint says it acts only in walled towns");
}

void CheckTint()
{
    // the palette byte c8 is 1.0; the renderer's packing of 1.0 is 200 per channel
    var one = Tint.Rgb("#c8c8c8");
    Check(Math.Abs(one.X - 1f) < 0.01f && Math.Abs(one.Z - 1f) < 0.01f, $"tint: #c8c8c8 reads as 1.0 ({one})");
    float packed = Tint.Pack(one);
    Check(packed == -(200 + 256 * 200 + 65536 * 200 + 1), $"tint: 1.0 packs as the renderer packs it ({packed})");

    // a shade taken off: 0 back only where the instance still holds what the mod wrote
    Check(Tint.Next(0, -5, null) == -5 && Tint.Next(-5, -7, -5) == -7, "tint: a shade is written and changed");
    Check(Tint.Next(-5, 0, -5) == 0, "tint: a shade switched off is taken off the wall (0.1.0 left it on)");
    Check(Tint.Next(-9, 0, -5) == -9 && Tint.Next(-9, 0, null) == -9, "tint: another mod's tint is never taken off");

    string folder = Path.Combine(AppContext.BaseDirectory, "tabletest");
    Directory.CreateDirectory(folder);
    File.WriteAllText(Path.Combine(folder, "TownWalls.walls.json"),
        "{\"version\":1,\"towns\":[{\"town\":\"Heft\",\"shade\":\"#e5d2b4\",\"shade_name\":\"sand\",\"old\":1,\"new\":1,\"placements\":[\"1.2:a\",\"1.2:b\"],\"gates\":[\"1.2:b\"],\"xz\":[[0,0],[10,10]]}]}");
    var table = WallTable.Load(folder, out var problem);
    Check(table is { Placements: 2 } && table.TownOf["1.2:b"] == 0, $"tint: wall table read ({problem ?? "ok"})");
    Tint.Table = table;
    TownWallsMod.Table = table;
    Tint.Apply(new Options());
    Check(true, "tint: packed tints built from the table");

    var town = table!.Towns[0];
    var states = new TownStates(["Ice"], [true], ["Holy Nation"], ["holy"]);
    Check(!states.SameAs(new TownStates(["Ice"], [true], ["Holy Nation"], ["another-faction"])),
        "town state: an ownership change publishes even when both factions use the same shade and name");
    var byFaction = Tint.ColourOf(new Options { FollowFaction = true }, town, states, 0, 1);
    Check(byFaction is { } bf && Math.Abs(bf.X - Tint.Rgb("#c3dce5").X * Tint.Soot.X) < 0.01f, $"tint: ruling faction's shade, burnt ({byFaction})");
    var burntOnly = Tint.ColourOf(new Options { Shades = false }, town, states, 0, 1);
    Check(burntOnly == Tint.Soot, $"tint: burnt walls with shades off ({burntOnly})");
    Check(Tint.ColourOf(new Options { Shades = false, BurntRuins = false }, town, states, 0, 1) is null, "tint: nothing when both are off");
    Check(Tint.ColourOf(new Options { FollowFaction = true, BurntRuins = false }, town, new TownStates([null], [false], [null], [null]), 0, 1) is null,
        "tint: no shade for a town no faction holds");
    Options.Current = new Options();
    Check(TownWallsMod.Near(5, 5).Contains("Heft"), $"F10 row: {TownWallsMod.Near(5, 5)}");
}

void CheckGeometry()
{
    Vector2[] Square(float x, float z, float s) => [new(x, z), new(x + s, z), new(x + s, z + s), new(x, z + s)];
    Check(Math.Abs(Geometry.Overlap(Square(0, 0, 10), Square(8, 0, 10)) - 2) < 0.01f, "geometry: squares 2 deep overlap by 2");
    Check(Geometry.Overlap(Square(0, 0, 10), Square(10, 0, 10)) == 0, "geometry: touching squares do not overlap");
    Check(Geometry.Overlap(Square(0, 0, 10), Square(30, 30, 5)) == 0, "geometry: separate squares do not overlap");
    Check(Math.Abs(Geometry.ToSegment(new(5, 3), new(0, 0), new(10, 0)) - 3) < 0.01f, "geometry: point beside a segment");
    Check(Math.Abs(Geometry.ToSegment(new(13, 4), new(0, 0), new(10, 0)) - 5) < 0.01f, "geometry: point past a segment's end");
    Check(LevelView.Source("677-TownWalls-INGAME") == "TownWalls" && LevelView.BaseOrOurs("12-rebirth-INGAME") && !LevelView.BaseOrOurs("5-UWE.mod-INGAME"),
        $"geometry: the file that placed a building ({LevelView.Source("5-UWE.mod-INGAME")})");
}

void CheckBannerLayout(string kenshi, string package)
{
    var install = GameInstall.Open(kenshi);
    var order = LoadOrder.BaseGame(install);
    order.Entries.Add(new LoadOrderEntry("TownWalls.mod", Path.Combine(package, "TownWalls.mod")));
    var db = GameDatabase.Load(order);
    var levels = WorldLevelData.Load(install, order, includeInteriors: false);
    var table = WallTable.Load(package, out var problem) ?? throw new InvalidDataException(problem);
    TownWallsMod.Table = table;
    Towns.Link(table, []);
    using var map = TerrainHeightmap.Open(install);
    var target = WallBanners.LayTarget() ?? throw new InvalidOperationException("banner layout hook missing");
    Check(WallBanners.MissingLay() is null, "banner layout hook members");
    var objects = Activator.CreateInstance(target.DeclaringType!, nonPublic: true)!;
    foreach (var (member, value) in new (string, object)[] { ("Database", db), ("Install", install), ("Levels", levels) })
        target.DeclaringType!.GetProperty(member)!.SetValue(objects, value);
    var zoneType = target.GetParameters()[0].ParameterType;
    var walls = levels.Buildings().Where(b => table.BannerMounts.ContainsKey(b.Key)).Take(64).ToList();
    Check(walls.Count > 0, "banner candidates resolve to actual wall placements");
    var records = new[] { "1083-gamedata.base", "11624-Dialogue (10).mod", "defaultEmpireFactionSID", "41162-Dialogue.mod", "1088-gamedata.base" };
    foreach (var faction in records)
        Check(WallBanners.RecordFor(faction) is { } id && db.Find(id) is { Type: FcsRecordType.Building }, $"faction banner record exists: {faction}");
    string[] factionIds = [.. Enumerable.Repeat(records[0], table.Towns.Count)];
    TownStates.Current = new TownStates(new string?[table.Towns.Count], new bool[table.Towns.Count], new string?[table.Towns.Count], factionIds);
    List<PlacedMesh> Draw(BuildingPlacement b)
    {
        var zone = Activator.CreateInstance(zoneType, nonPublic: true)!;
        zoneType.GetProperty("Zone")!.SetValue(zone, b.Zone);
        var items = (List<PlacedMesh>)zoneType.GetProperty("Items")!.GetValue(zone)!;
        var at = b.Position with { Y = b.WorldY ?? map.HeightAt(b.Position.X, b.Position.Z) + b.Position.Y };
        items.AddRange(WorldObjectLayout.Building(db, db.Find(b.BuildingId)!, b.InstanceId, at, b.Rotation,
            new BuildingState(b.DestroyedOverride == true, null) { Identity = b.Key }));
        WallBanners.AfterLay(objects, zone, b, map);
        return items.Where(x => x.ParentPlacementId == b.Key && x.PlacementId.Contains("townwalls-banner-", StringComparison.Ordinal)).ToList();
    }
    var wall = walls.FirstOrDefault(b => Draw(b).Count > 0);
    Check(wall is not null, "wall layout appends a real faction banner mesh");
    if (wall is null) return;
    int town = table.TownOf[wall.Key];
    var old = TownStates.Current!;
    var changed = old.FactionId.ToArray();
    changed[town] = records[2];
    var next = old with { FactionId = changed };
    WallBanners.Changed(old, next);
    TownStates.Current = next;
    var replacement = Draw(wall);
    Check(replacement.Count > 0 && replacement.All(part => part.Owner.StringId == WallBanners.RecordFor(records[2])),
        "town takeover redraw uses the new faction's banner model");
    Check(Draw(wall with { DestroyedOverride = true }).Count == 0, "broken wall carries no banner");
    changed = next.FactionId.ToArray();
    changed[town] = "unmapped-faction";
    TownStates.Current = next with { FactionId = changed };
    Check(Draw(wall).Count == 0, "unmapped faction clears the previous banner");
}

void CheckGates()
{
    var doorway = new DoorSpot(Vector3.Zero, Vector3.UnitX, 25, 20);
    Check(GateKeeper.InDoorway(new Vector3(4, 2, 28), doorway)
        && !GateKeeper.InDoorway(new Vector3(13, 2, 28), doorway)
        && !GateKeeper.InDoorway(new Vector3(4, 60, 28), doorway),
        "gate clearance: check the actual leaf, including height");
    // bearings: +X east, +Z south
    Check(Towns.Side(Towns.Compass(Vector2.Zero, new(0, -100))) == "north" && Towns.Side(Towns.Compass(Vector2.Zero, new(100, 0))) == "east"
          && Towns.Side(Towns.Compass(Vector2.Zero, new(0, 100))) == "south" && Towns.Side(Towns.Compass(Vector2.Zero, new(-70, 70))) == "south-west",
        "gates: compass sides (+X east, +Z south)");
    Check(Towns.FactionShade("1-gamedata.base", "Holy Nation") == "Ice" && Towns.FactionShade("2-x", "Shek Kingdom") == "Rust"
          && Towns.FactionShade("9-Mod.mod", "Strange Folk") == Towns.FactionShade("9-Mod.mod", "Strange Folk"),
        $"gates: faction shades (another faction: {Towns.FactionShade("9-Mod.mod", "Strange Folk")})");

    // the real table's gates named from their pieces' middle
    string real = PackageDir();
    if (WallTable.Load(real, out _) is { } table)
    {
        var names = new List<string>();
        foreach (var t in table.Towns.Where(t => t.Gates.Count > 0))
        {
            double x = t.Xz.Average(p => p.X), z = t.Xz.Average(p => p.Z);
            names.AddRange(Towns.NameGates(t, new Vector2((float)x, (float)z)).Select(g => $"{t.Name} {g.Name}"));
        }
        Check(names.Count == table.Towns.Sum(t => t.Gates.Count) && names.Distinct().Count() == names.Count, $"gates: the 18 gates named: {string.Join(", ", names)}");
    }
    else Console.WriteLine($"(skipped: no wall table at {real})");
}

void CheckSave()
{
    // A format 1 save contains gate holds but no wall damage or gate repairs.
    var keeper = new GateKeeper(null!, null);
    using var a = new MemoryStream();
    using (var w = new BinaryWriter(a, System.Text.Encoding.UTF8, leaveOpen: true))
    {
        w.Write((byte)1); w.Write(2); w.Write("45.32:677-TownWalls-INGAME"); w.Write(GateKeeper.Raid); w.Write("24.27:251-TownWalls-INGAME"); w.Write((byte)(GateKeeper.ManualOpen));
    }
    a.Position = 0;
    keeper.Read(a);
    Check(keeper.Held.Count == 2 && keeper.Held["24.27:251-TownWalls-INGAME"] == GateKeeper.ManualOpen
            && keeper.WallsToSave.Count == 0 && keeper.BrokenGates.Count == 0,
        "save: format 1 preserves gate holds with no wall damage or repair timers");
    using var upgraded = new MemoryStream();
    keeper.Write(upgraded);
    upgraded.Position = 0;
    var migrated = new GateKeeper(null!, null);
    migrated.Read(upgraded);
    Check(upgraded.ToArray()[0] == GateKeeper.SaveFormat && migrated.Held.SequenceEqual(keeper.Held),
        "save: migrated holds round-trip in the current format");

    // format 2: held gates, the pieces that are not whole, the gates waiting for repair
    using var f2 = new MemoryStream();
    using (var w = new BinaryWriter(f2, System.Text.Encoding.UTF8, leaveOpen: true))
    {
        w.Write((byte)2);
        w.Write(1); w.Write("45.32:677-TownWalls-INGAME"); w.Write(GateKeeper.Raid);
        w.Write(2); w.Write("45.32:700-TownWalls-INGAME"); w.Write(0f); w.Write(true); w.Write(123.5);
        w.Write("45.32:701-TownWalls-INGAME"); w.Write(1.25f); w.Write(false); w.Write(130.0);
        w.Write(1); w.Write("45.32:677-TownWalls-INGAME"); w.Write(140.25);
    }
    f2.Position = 0;
    var two = new GateKeeper(null!, null);
    two.Read(f2);
    var walls = two.WallsToSave;
    Check(two.Held.Count == 1 && walls.Count == 2 && walls["45.32:700-TownWalls-INGAME"] is { Destroyed: true, Since: 123.5 }
            && walls["45.32:701-TownWalls-INGAME"] is { Destroyed: false, Progress: 1.25f } && two.BrokenGates["45.32:677-TownWalls-INGAME"] == 140.25,
        "save: format 2 read: a held gate, a broken and a damaged piece, a gate waiting for repair");
    using var b = new MemoryStream();
    two.Write(b);
    Check(b.ToArray().SequenceEqual(f2.ToArray()), $"save: format 2 written back byte for byte ({b.Length} bytes)");
    b.Position = 0;
    var again = new GateKeeper(null!, null);
    again.Read(b);
    using var c = new MemoryStream();
    again.Write(c);
    Check(b.ToArray().SequenceEqual(c.ToArray()), $"save: written, read and written again gives the same {c.Length} bytes");
    using var one = new MemoryStream();
    new GateKeeper(null!, null).Write(one);
    Check(one.ToArray()[0] == GateKeeper.SaveFormat && one.Length == 13, $"save: a fresh state is written in format 2 ({one.Length} bytes: format, three empty counts)");

    var junk = new GateKeeper(null!, null);
    junk.Read(new MemoryStream([9, 1, 2, 3]));
    Check(junk.Held.Count == 0, "save: an unknown format is refused without a throw");
    junk.Read(new MemoryStream([3, 0, 0, 0, 0]));
    Check(junk.Held.Count == 0, "save: a newer format (3) is refused without a throw");
    junk.Read(new MemoryStream([1, 5, 0, 0, 0, 3]));
    Check(junk.Held.Count == 0, "save: a cut-off file is refused without a throw");
    var cut = f2.ToArray()[..^6];
    junk.Read(new MemoryStream(cut));
    Check(junk.Held.Count == 0 && junk.WallsToSave.Count == 0 && junk.BrokenGates.Count == 0, "save: a cut-off format 2 file is refused whole (nothing half read)");
}

void CheckWalls()
{
    Check(RebuildRule.Due(100, 52, 2) && !RebuildRule.Due(100, 52.5, 2) && !RebuildRule.Due(100, double.NaN, 2),
        "walls: due 2 game days (48 h) after it broke, not before, never while whole");
    Check(Math.Abs(RebuildRule.HoursLeft(60, 52, 2) - 40) < 1e-9 && RebuildRule.HoursLeft(200, 52, 2) == 0, "walls: hours left");
    Check(RebuildRule.Hours(0.3) == "under an hour" && RebuildRule.Hours(5.4) == "5 h" && RebuildRule.Hours(72) == "3 days",
        $"walls: hours in words ({RebuildRule.Hours(0.3)}, {RebuildRule.Hours(5.4)}, {RebuildRule.Hours(72)})");
    var links = new List<TownLink>
    {
        new(0, "A", 1, new Vector2(0, 0), 2500, []), new(1, "B", 2, new Vector2(100000, 0), 2500, []), new(2, "C", -1, new Vector2(0, 0), 0, []),
    };
    var near = RebuildRule.Near(links, [new Vector2(5400, 0), new Vector2(100000 + 5600, 0)]);
    Check(near[0] && !near[1] && !near[2], "walls: one of yours 540 m from a 250 m town is in it (radius + 300 m), one at 560 m is not; a town with no radius never");
    Check(RebuildRule.Near(links, []).All(x => !x), "walls: nobody of yours: no town waits");
    Check(RebuildRule.IsRealGate([0, 3]) && RebuildRule.IsRealGate([3, 5]) && !RebuildRule.IsRealGate([0, 0]) && !RebuildRule.IsRealGate([3, 3])
          && !RebuildRule.IsRealGate([-1, 3]) && !RebuildRule.IsRealGate([0]) && !RebuildRule.IsRealGate([]),
        "walls: a real gate: two different known codes, one of them walled");
    Check(WallCatalog.ParseKey("45.32:677-TownWalls-INGAME", out var zone, out string iid) && zone.X == 45 && zone.Y == 32 && iid == "677-TownWalls-INGAME"
          && !WallCatalog.ParseKey("nonsense", out _, out _) && !WallCatalog.ParseKey("1.2:", out _, out _), "walls: piece keys read back into zone and instance");
    Check(WallKeeper.Matches("*", 0) && WallKeeper.Matches("", 0), "walls: 'all' matches every town");

    // the site filter on a real registry, the patch applied for real
    var harmony = new Harmony("townwalls.check.walls");
    try
    {
        harmony.Patch(WallFilter.Target()!, postfix: new HarmonyMethod(typeof(WallFilter), nameof(WallFilter.Postfix)));
        harmony.Patch(WallFilter.PlacesTarget()!, postfix: new HarmonyMethod(typeof(WallFilter), nameof(WallFilter.PlacesPostfix)));
        harmony.Patch(WallFilter.RevisionsTarget()!, postfix: new HarmonyMethod(typeof(WallFilter), nameof(WallFilter.RevisionsPostfix)));
        var reg = new BuildingRegistry();
        using var world = new Meitou.Simulation.World(new Meitou.Simulation.WorldSettings { Seed = 1 }, new Meitou.Simulation.OpenGroundWalkability((_, _) => 0));
        BuildSite Site(string id, bool destroyed) => new() { Id = id, Record = "3004-Walls.mod", Materials = [], Target = 2, Progress = destroyed ? 0 : 2,
            Complete = true, Destroyed = destroyed };
        reg.Add(Site("1.1:a", false));
        reg.Add(Site("1.1:b", true));
        reg.Add(Site("9-zone1.1-INGAME", false));
        IReadOnlyList<BuildingSnapshot> Published() => (IReadOnlyList<BuildingSnapshot>)WallFilter.Target()!.Invoke(reg, [world])!;
        // What the replay recorder and a server's sends do (SpatialLists.SplitBuildings): every place must lead to a building of the shown list, once each.
        void Step(string when)
        {
            var list = Published();
            var places = (IReadOnlyDictionary<int, List<int>>)WallFilter.PlacesTarget()!.Invoke(reg, [])!;
            Check(places.Values.SelectMany(x => x).Order().SequenceEqual(Enumerable.Range(0, list.Count)), $"walls: the replay's places fit the shown list {when}");
        }
        long Revisions() => ((IReadOnlyDictionary<int, long>)WallFilter.RevisionsTarget()!.Invoke(reg, [])!).Values.Sum();
        Step("without pieces");
        Check(Published().Count == 3, "walls: a registry this mod has no pieces in is left as it is");
        WallFilter.Set(reg, ["1.1:a", "1.1:b"]);
        var shown = Published();
        Check(shown.Select(x => x.Id).SequenceEqual(["1.1:b", "9-zone1.1-INGAME"]), $"walls: the whole piece is not shown, the broken one and the player's site are ({string.Join(", ", shown.Select(x => x.Id))})");
        Step("with a whole piece left out");
        Check(ReferenceEquals(Published(), shown), "walls: the shown list is kept between frames while nothing changed");
        reg.Find("1.1:a")!.Destroyed = true;
        reg.Changed();
        Check(Published().Any(x => x.Id == "1.1:a"), "walls: a piece that breaks is shown");
        Step("after a piece broke");
        long revisions = Revisions();
        LevelView.Mismatched = new HashSet<string>(["1.1:b"], StringComparer.Ordinal);
        Check(Published().All(x => x.Id != "1.1:b"), "walls: a broken piece the world does not hold as placed is never shown");
        Step("with a mismatched piece");
        Check(Revisions() != revisions, "walls: the zones are sent again when a piece is hidden though no site changed");
        LevelView.Mismatched = new HashSet<string>(StringComparer.Ordinal);
        reg.Find("1.1:a")!.Destroyed = false;
        reg.Changed();
        Check(Published().All(x => x.Id != "1.1:a"), "walls: a rebuilt piece is taken off again (the map's own wall shows)");
        Step("after a rebuild");
        reg.Add(Site("9-zone1.2-INGAME", false));
        Step("after a building was added (a house bought)");
        WallFilter.Set(reg, []);
        Step("with no pieces any more");
    }
    catch (Exception e)
    {
        Check(false, $"walls: filter test failed: {e.GetBaseException().GetType().Name}: {e.GetBaseException().Message}");
    }
    finally
    {
        harmony.UnpatchAll("townwalls.check.walls");
    }
}

void CheckCatalog()
{
    // the real package's pieces against the base game's records: which pieces break, and where each stands (dumped for the generator's check)
    string real = PackageDir();
    if (WallTable.Load(real, out _) is not { } table)
    {
        Console.WriteLine($"(skipped: no wall table at {real})");
        return;
    }

    var install = GameInstall.Locate() ?? GameInstall.Open(@"E:\SteamLibrary\steamapps\common\Kenshi");
    var watch = System.Diagnostics.Stopwatch.StartNew();
    var db = GameDatabase.Load(LoadOrder.BaseGame(install));
    var (pieces, summary) = WallCatalog.Read(table, real, db, WallCatalog.MeshCheck(real, install.Root));
    Console.WriteLine($"catalog: base game read in {watch.Elapsed.TotalSeconds:0} s; {summary}");
    var records = pieces.GroupBy(p => p.Record).ToDictionary(g => g.Key, g => g.Count());
    Check(pieces.Count == 260, $"catalog: {pieces.Count} breakable pieces (260 measured with the WallProbe): {string.Join(", ", records.Select(kv => $"{kv.Key} {kv.Value}"))}");
    Check(records.Keys.ToHashSet().SetEquals(["3004-Walls.mod", "2916-Walls2.mod", "2939-Walls2.mod", "3005-Walls.mod", "51838-Newwworld.mod", "51841-Newwworld.mod"]),
        "catalog: exactly the six records with rubble art");
    Check(pieces.All(p => p.Target > 0 && p.Materials.Count > 0 && p.Placement.WorldY == p.Position.Y && p.Position.Y >= 100 && p.Link > 0
                          && p.Placement.Key == p.Key && p.Placement.BuildingId == p.Record),
        "catalog: every piece has health, materials, a link length and its map placement (key, record, ground height)");
    Check(WallCatalog.WhyNot(db, "3087-walls.mod", null) == "a part without rubble art" && WallCatalog.WhyNot(db, "2932-Walls2.mod", null) == "a gate"
          && WallCatalog.WhyNot(db, "nothing", null) == "no such record",
        $"catalog: a short piece, a gate and an unknown record do not break ({WallCatalog.WhyNot(db, "3087-walls.mod", null)}, {WallCatalog.WhyNot(db, "2932-Walls2.mod", null)})");
    var dump = pieces.Select(p => new Dictionary<string, object>
    {
        ["key"] = p.Key, ["record"] = p.Record, ["table"] = p.Table, ["target"] = p.Target, ["link"] = p.Link,
        ["pos"] = new[] { p.Position.X, p.Position.Y, p.Position.Z }, ["inst_y"] = p.Placement.Position.Y,
        ["rot"] = new[] { p.Placement.Rotation.W, p.Placement.Rotation.X, p.Placement.Rotation.Y, p.Placement.Rotation.Z },
    });
    string outPath = Path.Combine(AppContext.BaseDirectory, "catalog-dump.json");
    File.WriteAllText(outPath, System.Text.Json.JsonSerializer.Serialize(dump));
    Console.WriteLine($"catalog: dumped to {outPath}");
}

void CheckConsole()
{
    Check(TownWallsConsole.Answer(["help"]).Single() == TownWallsConsole.Usage, "console: usage");
    Check(TownWallsConsole.Answer(["towns"]).First().StartsWith("Heft:"), $"console: towns: {TownWallsConsole.Answer(["towns"]).First()}");
    Check(TownWallsConsole.Answer(["status"]).Single().StartsWith("Town Walls:"), $"console: status: {TownWallsConsole.Answer(["status"]).Single()}");
    Check(TownWallsConsole.Answer(["conflicts"]).Single().Contains("not done yet"), "console: conflicts before the world look");
    Check(TownWallsConsole.Answer(["walls"]).Single().StartsWith("Town Walls:"), $"console: walls: {TownWallsConsole.Answer(["walls"]).Single()}");
    Check(TownWallsConsole.Answer(["break", "45.32:700-TownWalls-INGAME"]).Single().Contains("not started")
          && TownWallsConsole.Answer(["break", "1", "2"]).Single().Contains("not started") && TownWallsConsole.Answer(["hurry", "all"]).Single().Contains("not started")
          && TownWallsConsole.Answer(["gatebreak", "Bad Teeth"]).Single().Contains("not started"), "console: test orders (break, hurry, gatebreak) parse");
    Check(TownWallsConsole.Answer(["towns"]).Any(l => l.Contains("walled or not")), "console: towns says whether a town with new gates counts as walled");
}

void CheckRounds()
{
    // The door rounds' start, LockSystem.Start(World, int, Round, Fixture, TaskSource), patched for real and called on a gate the keeper holds shut:
    // the prefix must say no before the game's code runs (the world here is an empty shell).
    var target = GateRounds.Target();
    Check(target is not null, $"rounds: round start found: {(target is null ? "none" : Describe(target))}");
    if (target is null) return;

    string folder = Path.Combine(AppContext.BaseDirectory, "roundstest");
    Directory.CreateDirectory(folder);
    File.WriteAllText(Path.Combine(folder, "TownWalls.walls.json"),
        "{\"version\":1,\"towns\":[{\"town\":\"Heft\",\"shade\":\"#e5d2b4\",\"shade_name\":\"sand\",\"old\":1,\"new\":1,\"placements\":[\"1.2:a\",\"1.2:b\"],\"gates\":[\"1.2:b\"],\"xz\":[[0,0],[10,10]]}]}");
    var table = WallTable.Load(folder, out _)!;
    Towns.Link(table, []);
    string gate = Towns.GateByKey.Keys.Single();
    var world = (Meitou.Simulation.World)RuntimeHelpers.GetUninitializedObject(typeof(Meitou.Simulation.World));
    var keeper = new GateKeeper(null!, null);
    keeper.Inputs(world, [new GateOrder("*", GateOrderKind.Shut) { Tick = 0 }]);   // registers the keeper for this world and holds the gate shut
    Check(keeper.BlocksRound(gate, locking: false) && !keeper.BlocksRound(gate, locking: true) && !keeper.BlocksRound("1.2:a", false),
        $"rounds: a gate held shut refuses an unlock round, not a lock-up; a wall piece is never refused ({gate})");

    static Round Make(RoundKind kind, string building) => new() { Kind = kind, Worker = default, Building = building, Targets = ["d1"], Reach = 30f, Faction = 1 };

    var harmony = new Harmony("townwalls.check.rounds");
    try
    {
        harmony.Patch(target, new HarmonyMethod(typeof(GateRounds), nameof(GateRounds.Prefix)));
        int before = GateRounds.Refused;
        var first = (Fixture)RuntimeHelpers.GetUninitializedObject(typeof(Fixture));
        object? result = target.Invoke(null, [world, 0, Make(RoundKind.UnlockDoors, gate), first, default(Meitou.Simulation.Ai.TaskSource)]);
        Check(result is false && GateRounds.Refused > before,
            $"rounds: the patched round start says no on the held gate before the game's code runs ({result}, {GateRounds.Refused - before} refused)");

        // the rule itself on the round's fields (no call into the game: a round it lets through would start a real task)
        bool r1 = true, r2 = true, r3 = true, stop = true;
        bool pass1 = GateRounds.Prefix(world, Make(RoundKind.LockDoors, gate), ref r1);
        bool pass2 = GateRounds.Prefix(world, Make(RoundKind.UnlockDoors, "1.2:a"), ref r2);
        bool pass3 = GateRounds.Prefix(world, Make(RoundKind.LockCages, gate), ref r3);
        bool pass4 = GateRounds.Prefix(world, Make(RoundKind.UnlockDoors, gate), ref stop);
        Check(pass1 && pass2 && pass3 && !pass4 && !stop, "rounds: a lock-up, another building and a cage round pass; an unlock round on the held gate stops");
    }
    catch (Exception e)
    {
        Check(false, $"rounds: {e.GetBaseException().GetType().Name}: {e.GetBaseException().Message}");
    }
    finally
    {
        harmony.UnpatchAll("townwalls.check.rounds");
        GateKeeper.Current = null;
    }
}

// The real package (package/TownWalls beside the mod's source): searched upward from this program's folder, which sits deeper in a swapcheck copy.
static string PackageDir()
{
    for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
    {
        string candidate = Path.Combine(d.FullName, "package", "TownWalls");
        if (File.Exists(Path.Combine(candidate, "TownWalls.walls.json"))) return candidate;
    }
    return Path.Combine(AppContext.BaseDirectory, "package", "TownWalls");
}

static string Describe(MethodBase method)
{
    var parameters = method.GetParameters().Select(p => $"{p.ParameterType.Name} {p.Name}");
    return $"found {method.DeclaringType?.FullName}.{method.Name}({string.Join(", ", parameters)})";
}

static Assembly? FromGame(string gameDir, string name)
{
    string file = Path.Combine(gameDir, new AssemblyName(name).Name + ".dll");
    return File.Exists(file) ? Assembly.LoadFrom(file) : null;
}
