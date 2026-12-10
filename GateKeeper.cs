using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Population;

namespace TownWalls;

/// <summary>A console order for one town's new gates (or every town's: <see cref="Town"/> "*"): open and hold open, shut and hold shut, or back to the settings.</summary>
internal sealed record GateOrder(string Town, GateOrderKind Kind) : SimCommand;

internal enum GateOrderKind : byte { Auto, Open, Shut }

/// <summary>What a new gate looks like now, for the labels, the F10 rows and the console (published whole each check).</summary>
internal sealed record GateView(string Key, string Town, string Name, Vector3 Position, string State, string Why, float OpenAmount);

/// <summary>
/// The simulation side of Town Walls (one per world, serial step at the end of the tick). Every second of game time it:
/// <list type="bullet">
/// <item>reads each walled town's ruling faction and how much of it lies in ruins, and hands any change to the shades (<see cref="TownStates"/>);</item>
/// <item>keeps the breakable walls (<see cref="WallKeeper"/>): registers them, follows their town's ruler, notes a breach, rebuilds them in time;</item>
/// <item>keeps the new gates as the settings and the console say: shut and locked while a hostile army closes in on a town the game counts as walled
/// (raid lockdown), shut from sunset to sunrise ("Shut at night"), open ("Always open", and a console "open"), or left to the town's guards ("Like the
/// town's gates", the default); and repairs a broken one in time;</item>
/// <item>publishes each loaded new gate's door state for the labels and the console.</item>
/// </list>
/// Only gates and walls this mod placed are touched (and, when asked, the game's own gates of these towns), never one the player owns; a gate this mod
/// shut is opened again by it when the reason ends, also after a load (what it holds is saved with the game and is part of the world's state hash).
/// Doors change through the game's own door calls (FixtureRegistry.OpenDoor/CloseDoor/SetLocked/Touch), as the game's door orders do, so the
/// navmesh's door gates follow.
/// </summary>
/// <remarks>
/// Rebuilding and repairing follow one rule: what broke at game hour T is made whole at the first check after T + the rebuild time when none of the
/// player's people are within the town's radius + 300 m, no hostile army is attacking or closing in (the raid test, whatever the lockdown setting
/// says), a faction holds the town and it does not lie in ruins. A town not loaded has no door fixtures: a broken gate there is repaired the next time
/// the town is loaded while it is due and nobody of the player's is in it.
/// </remarks>
internal sealed class GateKeeper(PopulationData data, PopulationSystem? population, LockSystem? locks = null) : ITickSystem, IStateHashed, IModSaveData
{
    /// <summary>The keeper of the world most recently ticked (console reads; never the world itself).</summary>
    internal static volatile GateKeeper? Current;

    /// <summary>Each world's keeper (the patches ask for the world they run in).</summary>
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<World, GateKeeper> s_byWorld = new();

    /// <summary>The published gate views (loaded gates only).</summary>
    internal static volatile IReadOnlyList<GateView> Views = [];

    /// <summary>Whether each loaded town with new gates counts as walled now, by table index (null: the gate codes are not known yet).</summary>
    internal static volatile IReadOnlyDictionary<int, bool?> Walled = new Dictionary<int, bool?>();

    /// <summary>The codes the last gate-code pass gave each new gate (the two sides; for the console).</summary>
    internal static volatile IReadOnlyDictionary<string, int[]> Codes = new Dictionary<string, int[]>();

    /// <summary>
    /// Why a gate is held: raid lockdown, the night, a console shut, a console open; Release = this mod shut it and must open it once more (a console
    /// shut taken back while the town was not loaded).
    /// </summary>
    internal const byte Raid = 1, Night = 2, ManualShut = 4, ManualOpen = 8, Release = 16, ShutReasons = Raid | Night | ManualShut;

    /// <summary>Ticks between checks (the world runs about 30 a second at speed 1).</summary>
    internal const int CheckTicks = 30;

    /// <summary>How far outside a town's radius an army's leader counts as closing in (200 m).</summary>
    internal const float ThreatReach = 2000;

    /// <summary>How much of a town must lie in ruins for its walls to look burnt.</summary>
    internal const double RuinShare = 0.5;

    /// <summary>The save format this version writes (and the only one it reads).</summary>
    internal const byte SaveFormat = 2;

    /// <summary>The gates held by this mod, by key: why (the bits above). Saved; hashed.</summary>
    readonly SortedDictionary<string, byte> _held = new(StringComparer.Ordinal);

    /// <summary>The broken gates waiting for their repair, by building key: the game hour each was first seen broken. Saved; hashed.</summary>
    readonly SortedDictionary<string, double> _gateBroken = new(StringComparer.Ordinal);

    /// <summary>Towns under raid lockdown now (messages once per raid; a town stays in it until the raid ends, even if a breach opens it).</summary>
    readonly HashSet<int> _raided = [];

    /// <summary>The breakable walls of this world.</summary>
    internal readonly WallKeeper Walls = new(data);

    Options _options = new();
    long _ruins = long.MinValue;
    bool _first = true, _townsChanged = true, _selfBroken;
    int[] _lastFactions = [];
    object? _regions;
    HashSet<string>? _realGates;
    readonly Dictionary<int, bool> _threat = [];
    long _threatTick = -1;

    /// <summary>The held reasons now (a copy, for the console).</summary>
    internal IReadOnlyDictionary<string, byte> Held => new Dictionary<string, byte>(_held, StringComparer.Ordinal);

    /// <summary>The broken gates waiting for repair now (a copy, for the console and the check program).</summary>
    internal IReadOnlyDictionary<string, double> BrokenGates => new Dictionary<string, double>(_gateBroken, StringComparer.Ordinal);

    internal static GateKeeper? Of(World world) => s_byWorld.TryGetValue(world, out var k) ? k : null;

    /// <summary>The rebuild time in game days (the setting, or the self test's).</summary>
    double RebuildDays => SelfTest.Current?.RebuildDays ?? _options.RebuildDays;

    /// <summary>Breakable walls are on: the setting, pieces found and both of their patches applied (and the self test has not switched them off).</summary>
    bool WallsOn => _options.BreakableWalls && TownWallsMod.WallsReady && WallCatalog.Pieces.Count > 0 && !_testWallsOff;

    bool _testWallsOff;

    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        if (_first)
        {
            s_byWorld.AddOrUpdate(world, this);
            Current = this;
        }

        _options = Options.Current;   // the settings as this tick sees them (the page changes them on another thread)
        var test = SelfTest.Current;
        var wallOrders = new List<WallOrder>();
        bool ordered = false;
        if (test is not null)
        {
            if (test.OrderAt(world.Tick) is { } kind)
            {
                Order(new GateOrder("*", kind) { Tick = world.Tick });
                ordered = true;
            }
            if (world.Tick == test.GateBreakAt)
            {
                wallOrders.Add(new WallOrder(WallOrderKind.GateBreak, "*") { Tick = world.Tick });
                ordered = true;
            }
            ordered |= world.Tick == test.BreakAt;
            if (world.Tick == test.WallsOffAt)
            {
                _testWallsOff = true;   // this world only (the setting itself is shared by every world of a mod-check run)
                ordered = true;
            }
        }

        foreach (var c in commands)
        {
            if (c is GateOrder order)
            {
                Order(order);
                ordered = true;
            }
            else if (c is WallOrder wall)
            {
                wallOrders.Add(wall);
                ordered = true;
            }
        }

        if (!_first && !ordered && world.Tick % CheckTicks != 0) return;
        _first = false;
        Current = this;
        if (data is null || Towns.Links.Count == 0) return;   // no population (a sandbox) or no towns linked
        try
        {
            if (WatchTowns(world)) _townsChanged = true;
            var near = PlayersNear(world);
            double days = RebuildDays;
            bool on = WallsOn;
            if (_townsChanged || on != (Walls.Count > 0))
            {
                Walls.Sync(world, on, OwnerOf);
                _townsChanged = false;
            }

            foreach (var o in wallOrders)
            {
                string done = o.Kind == WallOrderKind.GateBreak ? BreakGates(world, o.Target) : Walls.Apply(world, o, days);
                if (o.Kind == WallOrderKind.Hurry) done += "; " + HurryGates(world, o.Target, days);
                TownWallsMod.Context?.Log($"order {o.Kind.ToString().ToLowerInvariant()} {o.Target}: {done}");
            }

            if (test is not null && world.Tick == test.BreakAt && !_selfBroken)
            {
                _selfBroken = true;
                SelfBreak(world, near);
            }

            Walls.Check(world, days, near, OwnerOf, t => Waits(world, t, near));
            KeepGates(world, near, days);
        }
        catch (Exception e)
        {
            if (!_failed) TownWallsMod.Context?.LogError($"gates and walls: {e.GetType().Name}: {e.Message} (said once)");
            _failed = true;
        }
    }

    bool _failed;

    /// <summary>A console order: the town's gates held open, held shut, or back to the settings.</summary>
    void Order(GateOrder order)
    {
        foreach (var link in Towns.Links)
        {
            if (order.Town != "*" && !string.Equals(link.Name, order.Town, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var g in link.Gates)
            {
                byte r = _held.GetValueOrDefault(g.Key);
                if ((r & ManualShut) != 0) r |= Release;   // the shut is taken back (or replaced): open it once, even if the town is not loaded now
                r = (byte)(r & ~(ManualOpen | ManualShut));
                if (order.Kind == GateOrderKind.Open) r |= ManualOpen;
                if (order.Kind == GateOrderKind.Shut) r |= ManualShut;
                Set(g.Key, r);
            }
        }
    }

    void Set(string key, byte reasons)
    {
        if (reasons == 0) _held.Remove(key);
        else _held[key] = reasons;
    }

    /// <summary>The ruling faction (a position in the data's factions) of a table town now; -1 when no faction holds it.</summary>
    internal int OwnerOf(int table)
    {
        if (data is null || table < 0 || table >= Towns.Links.Count) return -1;
        int site = Towns.Links[table].Site;
        int f = site >= 0 && site < data.SiteFactions.Count ? data.SiteFactions[site] : -1;
        return f >= 0 && f < data.Factions.Count ? f : -1;
    }

    /// <summary>What keeps a town from rebuilding its walls and gates now (null: nothing).</summary>
    internal string? Waits(World world, int table, bool[] near, bool checkPlayer = true)
    {
        if (table < 0 || table >= Towns.Links.Count) return "no such town";
        if (checkPlayer && table < near.Length && near[table]) return "your people are in the town";
        if (OwnerOf(table) < 0) return "no faction holds the town";
        if (TownStates.Current is { } s && table < s.Ruined.Length && s.Ruined[table]) return "the town lies in ruins";
        if (ThreatenedNow(world, Towns.Links[table])) return "an army is attacking it";
        return null;
    }

    /// <summary>The player's living characters by town: within each town's radius + 300 m (the self test can say "nobody").</summary>
    bool[] PlayersNear(World world)
    {
        var links = Towns.Links;
        int player = world.Player.Faction;
        if (player < 0 || SelfTest.Current is { IgnorePlayer: true }) return new bool[links.Count];
        var table = world.Characters;
        var next = table.Next;
        var people = new List<Vector2>();
        for (int i = 0; i < next.Length; i++)
        {
            if (!next[i].Alive || table.Cold(i) is not { } cold || cold.Faction != player) continue;
            people.Add(new Vector2(next[i].Position.X, next[i].Position.Z));
        }

        return RebuildRule.Near(links, people);
    }

    /// <summary>The ruling faction and the ruins of each linked town; a change goes to the shades. True when a town's ruler changed (or on the first look).</summary>
    bool WatchTowns(World world)
    {
        var links = Towns.Links;
        bool rulers = _lastFactions.Length != links.Count || TownStates.Current is null;
        if (_lastFactions.Length != links.Count) _lastFactions = new int[links.Count];
        foreach (var l in links)
        {
            int faction = l.Site >= 0 && l.Site < data.SiteFactions.Count ? data.SiteFactions[l.Site] : -1;
            rulers |= faction != _lastFactions[l.Table];
            _lastFactions[l.Table] = faction;
        }

        long ruins = world.Fixtures.RuinsRevision;
        if (ruins == _ruins && !rulers) return false;
        _ruins = ruins;

        var shade = new string?[links.Count];
        var name = new string?[links.Count];
        var factionIds = new string?[links.Count];
        var ruined = new bool[links.Count];
        foreach (var l in links)
        {
            if (SiteOf(l.Site) is not { } site) continue;
            int f = _lastFactions[l.Table];
            if (f >= 0 && f < data.Factions.Count)
            {
                shade[l.Table] = Towns.FactionShade(data.Factions[f].Id, data.Factions[f].Name);
                name[l.Table] = data.Factions[f].Name;
                factionIds[l.Table] = data.Factions[f].Id;
            }

            int all = 0, down = 0;
            foreach (var b in site.Buildings)
            {
                all++;
                if (world.Fixtures.IsDestroyed(b)) down++;
            }
            ruined[l.Table] = all >= 4 && down >= all * RuinShare;
        }

        var next = new TownStates(shade, ruined, name, factionIds);
        if (!next.SameAs(TownStates.Current))
        {
            var previous = TownStates.Current;
            TownStates.Current = next;
            WallBanners.Changed(previous, next);
            Tint.Apply(Options.Current);
        }

        return rulers;
    }

    /// <summary>The placed town of a site index (the list is in index order; searched when it is not).</summary>
    TownSite? SiteOf(int index)
    {
        if (index < 0) return null;
        if (index < data.Sites.Count && data.Sites[index].Index == index) return data.Sites[index];
        foreach (var s in data.Sites)
            if (s.Index == index) return s;
        return null;
    }

    /// <summary>
    /// The gate buildings the last gate-code pass counted (<see cref="RebuildRule.IsRealGate"/>), from the lock system's regions; null before the first
    /// pass (headless, or the first moments of a game).
    /// </summary>
    HashSet<string>? RealGates()
    {
        if (locks?.Regions is not { } regions) return null;
        if (ReferenceEquals(regions, _regions) && _realGates is not null) return _realGates;
        var set = new HashSet<string>(StringComparer.Ordinal);
        var codes = new Dictionary<string, int[]>(StringComparer.Ordinal);
        foreach (var g in regions.Gates)
        {
            if (RebuildRule.IsRealGate(g.Codes)) set.Add(g.Building);
            if (Towns.GateByKey.ContainsKey(g.Building)) codes[g.Building] = [.. g.Codes];
        }
        _regions = regions;
        Codes = codes;
        return _realGates = set;
    }

    /// <summary>The gates as the settings and the orders want them; broken ones repaired in time.</summary>
    void KeepGates(World world, bool[] near, double days)
    {
        var o = _options;
        bool night = IsNight(world);
        double now = world.GameHours;
        var views = new List<GateView>();
        var walledNow = new Dictionary<int, bool?>();
        var real = RealGates();
        foreach (var link in Towns.Links)
        {
            if (link.Gates.Count == 0) continue;
            var doorsOf = new Dictionary<string, List<Fixture>>(StringComparer.Ordinal);
            foreach (var g in link.Gates)
            {
                // A town not loaded has no door fixtures: nothing to do, and what this mod holds stays as it was, so a gate it shut is opened again
                // when the town loads (the door keeps its state while the town is away).
                var doors = Doors(world, g.Key);
                if (doors.Count > 0) doorsOf[g.Key] = doors;
            }

            bool loaded = doorsOf.Count > 0;
            bool? walled = !loaded ? null : real is null ? null : link.Gates.Any(g => real.Contains(g.Key));
            if (loaded) walledNow[link.Table] = walled;

            // The raid lockdown acts only where the game counts the town as walled (a new gate between inside and outside): elsewhere an army walks
            // round the gates. A town in lockdown stays in it until the raid ends, even when a breach opens it; while the gate codes are not known yet,
            // a gate keeps the lockdown it had.
            bool threatened = o.RaidLockdown && Threatened(world, link);
            bool raid = threatened && (walled == true || _raided.Contains(link.Table));
            bool keepRaid = threatened && walled is null;
            string? waits = null;
            bool asked = false;
            foreach (var g in link.Gates)
            {
                byte before = _held.GetValueOrDefault(g.Key);
                byte want = (byte)(before & (ManualOpen | ManualShut));
                if ((want & ManualOpen) == 0)
                {
                    if (raid || keepRaid && (before & Raid) != 0) want |= Raid;
                    if (night && o.Night == TownWallsSettings.NightShut) want |= Night;
                }

                if (!doorsOf.TryGetValue(g.Key, out var doors)) continue;
                bool player = world.Fixtures.OwnsBuilding(g.Key, world.Player.Faction);
                string repair = "";
                if (!player)
                {
                    if (o.RepairGates && Broken(doors))
                    {
                        if (!_gateBroken.TryGetValue(g.Key, out double since)) _gateBroken[g.Key] = since = now;
                        if (!RebuildRule.Due(now, since, days)) repair = $"repair in {RebuildRule.Hours(RebuildRule.HoursLeft(now, since, days))}";
                        else
                        {
                            if (!asked) (waits, asked) = (Waits(world, link.Table, near, checkPlayer: false), true);
                            string? gateWait = waits ?? (DoorwayOccupied(world, doors) ? "the doorway is occupied" : null);
                            if (gateWait is null)
                            {
                                Repair(world, doors);
                                _gateBroken.Remove(g.Key);
                                if (SelfTest.Current is not null) TownWallsMod.Context?.Log($"selftest tick {world.Tick}: {link.Name} {g.Name} repaired");
                            }
                            else repair = $"repair waits: {gateWait}";
                        }
                    }
                    else if (!Broken(doors) || !o.RepairGates) _gateBroken.Remove(g.Key);

                    if ((want & ShutReasons) != 0) Shut(world, doors);
                    else if ((before & (ShutReasons | Release)) != 0 || (want & ManualOpen) != 0 || o.Night == TownWallsSettings.NightOpen) Open(world, doors);
                }
                else _gateBroken.Remove(g.Key);   // yours now: yours to repair

                Set(g.Key, want);   // Release is dropped once applied
                views.Add(View(g, doors, want, player, repair));
            }

            if (raid && loaded && _raided.Add(link.Table)) world.Post($"{link.Name} shuts its gates: an army is closing in.");
            else if (!raid && !keepRaid && _raided.Remove(link.Table) && loaded) world.Post($"{link.Name} opens its gates again.");
        }

        if (o.RepairGates && o.RepairGameGates) RepairGameGates(world, near, days);
        Views = views;
        Walled = walledNow;
        if (SelfTest.Current is { } t && t.Reports(world.Tick))
        {
            var walls = WallReport.Current;
            TownWallsMod.Context?.Log($"selftest tick {world.Tick} (game hour {now:0.000}): {views.Count} new gates loaded; held {_held.Count}; "
                + $"walls {walls?.Registered ?? 0} registered, {walls?.Broken.Sum() ?? 0} broken, {walls?.Damaged.Sum() ?? 0} damaged; {_gateBroken.Count} gates to repair; "
                + $"gate codes {(real is null ? "not known (no labelling here): raid lockdown keeps what it had" : $"{real.Count} real gates")}; rounds refused {GateRounds.Refused}"
                + (walls?.Hurt.Take(2).Select(v => $"; {v.Key} {(v.Broken ? "broken" : "damaged")} {v.Health:0.00}/{v.Target:0.##}, {v.HoursSince:0.000} h, due in {v.HoursLeft:0.000} h{(v.Waits is { } w ? $", waits: {w}" : "")}") is { } hurt ? string.Concat(hurt) : "")
                + (views.Count > 0 ? ": " + string.Join("; ", views.Take(4).Select(v => $"{v.Town} {v.Name} {v.State}{(v.Why.Length > 0 ? $" ({v.Why})" : "")} open {v.OpenAmount:0.00}")) : ""));
        }
    }

    /// <summary>The game's own gates of the table's towns (doors the game registered with that town, not the player's): the repair only.</summary>
    void RepairGameGates(World world, bool[] near, double days)
    {
        var bySite = new Dictionary<int, TownLink>();
        foreach (var l in Towns.Links)
            if (l.Site >= 0) bySite.TryAdd(l.Site, l);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        double now = world.GameHours;
        foreach (var pick in world.Fixtures.DoorPicks)
        {
            if (!seen.Add(pick.Building) || Towns.GateByKey.ContainsKey(pick.Building)) continue;
            if (world.Fixtures.Find(pick.Id) is not { IsGate: true } door || !bySite.TryGetValue(door.Site, out var link)) continue;
            if (world.Fixtures.OwnsBuilding(pick.Building, world.Player.Faction)) continue;
            var doors = Doors(world, pick.Building);
            if (!Broken(doors))
            {
                _gateBroken.Remove(pick.Building);
                continue;
            }

            if (!_gateBroken.TryGetValue(pick.Building, out double since)) _gateBroken[pick.Building] = since = now;
            if (RebuildRule.Due(now, since, days) && Waits(world, link.Table, near, checkPlayer: false) is null
                && !DoorwayOccupied(world, doors))
            {
                Repair(world, doors);
                _gateBroken.Remove(pick.Building);
            }
        }
    }

    /// <summary>A console or test order: break the doors of a town's loaded new gates, as a bashing does (unlocked, open, broken).</summary>
    string BreakGates(World world, string town)
    {
        int n = 0;
        foreach (var link in Towns.Links)
        {
            if (!WallKeeper.Matches(town, link.Table)) continue;
            foreach (var g in link.Gates)
            {
                foreach (var d in Doors(world, g.Key))
                {
                    if (d.DoorBroken) continue;
                    if (d.Lock is { Locked: true }) world.Fixtures.SetLocked(d, false);
                    d.DoorProgress = 0;
                    d.DoorBroken = true;
                    FixtureRegistry.OpenDoor(d);
                    world.Fixtures.Touch(d);
                    n++;
                }
            }
        }

        return $"{n} doors of loaded new gates broken";
    }

    /// <summary>A console order: the town's broken gates due now (the rule still decides).</summary>
    string HurryGates(World world, string town, double days)
    {
        int n = 0;
        foreach (var key in _gateBroken.Keys.ToList())
        {
            bool match = town is "*" or "" || Towns.GateByKey.TryGetValue(key, out var g) && WallKeeper.Matches(town, g.Table);   // the game's own gates: "all" only
            if (!match) continue;
            _gateBroken[key] = Math.Min(_gateBroken[key], world.GameHours - days * 24);
            n++;
        }
        return $"{n} broken gates due now";
    }

    /// <summary>
    /// The self test's break: a blow on the first breakable piece of the town by the test file's name (else the first town with your people in it, else
    /// the first piece) by a character that is not the town's enemy (it must do nothing), then by an enemy of the town until it falls; with no enemy
    /// loaded, broken by order. Through the real CombatSystem.StrikeWall, so the strike rule is what is tested.
    /// </summary>
    void SelfBreak(World world, bool[] near)
    {
        var c = TownWallsMod.Context;
        var test = SelfTest.Current!;
        int table = test.BreakTown.Length > 0 ? Towns.Links.FirstOrDefault(l => l.Name.Contains(test.BreakTown, StringComparison.OrdinalIgnoreCase))?.Table ?? -1
            : Array.IndexOf(near, true);
        var site = (table >= 0 ? Walls.FirstOf(table) : null) ?? Walls.First;
        if (site is null)
        {
            c?.Log($"selftest tick {world.Tick}: break: no breakable piece is registered");
            return;
        }

        var strike = WallStrikes.Target();
        var characters = world.Characters;
        var relations = data.Relations;
        int friend = -1, other = -1, enemy = -1;
        void Find(BuildSite target)
        {
            friend = other = enemy = -1;
            var next = characters.Next;
            for (int i = 0; i < next.Length; i++)
            {
                if (!next[i].Alive || characters.Cold(i) is not { } cold) continue;
                bool hostile = relations.Contains(cold.Faction) && relations.Contains(target.Owner) && relations.IsHostile(cold.Faction, target.Owner);
                if (hostile) { if (enemy < 0) enemy = i; }
                else if (cold.Faction == target.Owner) { if (friend < 0) friend = i; }
                else if (other < 0) other = i;
            }

            if (friend < 0) friend = other;
        }

        string Faction(int slot) => characters.Cold(slot) is { } cc && cc.Faction >= 0 && cc.Faction < data.Factions.Count ? data.Factions[cc.Faction].Name : "?";
        string Owner(BuildSite x) => x.Owner >= 0 && x.Owner < data.Factions.Count ? data.Factions[x.Owner].Name : "?";
        Find(site);
        c?.Log($"selftest tick {world.Tick}: break {site.Id} ({site.Name}, {site.LevelTown?.Name}, owner {Owner(site)}, health {site.Progress:0.00}/{site.Target:0.##})");
        if (strike is null)
        {
            c?.Log("selftest: CombatSystem.StrikeWall not found");
            return;
        }

        // a blow by someone who is not an enemy of the town's ruler: nothing happens
        if (friend >= 0)
        {
            float before = site.Progress;
            strike.Invoke(null, [world, site, 100f, friend]);
            c?.Log($"selftest: a blow by {Faction(friend)} (not an enemy of {Owner(site)}): health {before:0.00} -> {site.Progress:0.00}, destroyed {site.Destroyed}");
        }
        else c?.Log("selftest: no character that is not the town's enemy is loaded");

        if (enemy < 0)
        {
            // Nobody hostile to this town's ruler is loaded: take the first town whose ruler a loaded character is hostile to, so that an enemy's
            // blows still go through the real engine (the site need not be near: every piece is registered).
            foreach (var candidate in Walls.FirstOfEachTown())
            {
                Find(candidate);
                if (enemy < 0) continue;
                c?.Log($"selftest: nobody hostile to {site.LevelTown?.Name}'s ruler is loaded; the enemy's blows go to {candidate.LevelTown?.Name}'s piece {candidate.Id}");
                site = candidate;
                break;
            }
        }

        int borrowed = -1, owned = site.Owner;
        if (enemy < 0)
        {
            // No town's ruler has an enemy loaded (a quiet save): for the test only, the piece takes a faction the data says is hostile to some loaded
            // character, so the enemy's blows still go through the real engine; its town's ruler is given back right after.
            var next = characters.Next;
            for (int i = 0; i < next.Length && borrowed < 0; i++)
            {
                if (!next[i].Alive || characters.Cold(i) is not { } cold || !relations.Contains(cold.Faction)) continue;
                for (int f = 0; f < data.Factions.Count; f++)
                {
                    if (!relations.Contains(f) || !relations.IsHostile(cold.Faction, f)) continue;
                    (borrowed, enemy) = (f, i);
                    break;
                }
            }

            if (borrowed >= 0)
            {
                site.Owner = borrowed;
                c?.Log($"selftest: nobody hostile to a town's ruler is loaded; for the enemy's blows the piece belongs to {Owner(site)}, hostile to a loaded {Faction(enemy)}");
            }
        }

        if (enemy >= 0)
        {
            int blows = 0;
            while (!site.Destroyed && blows < 2000)
            {
                strike.Invoke(null, [world, site, 100f, enemy]);
                blows++;
            }
            c?.Log($"selftest: {blows} blows by {Faction(enemy)} (an enemy of {Owner(site)}): health {site.Progress:0.00}, destroyed {site.Destroyed}");
        }
        else c?.Log($"selftest: no enemy of the town is loaded: {Walls.Apply(world, new WallOrder(WallOrderKind.Break, site.Id) { Tick = world.Tick }, RebuildDays)}");
        if (borrowed >= 0) site.Owner = owned;
    }

    /// <summary>A hostile campaign against the town has arrived, or its leader is within the town's radius + 200 m (asked once per check per town).</summary>
    bool ThreatenedNow(World world, TownLink link)
    {
        if (_threatTick != world.Tick)
        {
            _threat.Clear();
            _threatTick = world.Tick;
        }

        if (!_threat.TryGetValue(link.Table, out bool t)) _threat[link.Table] = t = Threatened(world, link);
        return t;
    }

    /// <summary>A hostile campaign against the town has arrived, or its leader is within the town's radius + 200 m.</summary>
    bool Threatened(World world, TownLink link)
    {
        if (population is null || link.Site < 0 || link.Site >= data.SiteFactions.Count) return false;
        int owner = data.SiteFactions[link.Site];
        if (owner < 0 || !data.Relations.Contains(owner)) return false;
        foreach (var war in population.Wars)
        {
            foreach (var c in war.Actives)
            {
                if (c.Target.Site != link.Site || c.Phase == 2 || !data.Relations.Contains(c.Faction) || !data.Relations.IsHostile(c.Faction, owner))
                    continue;
                if (c.Phase == 1) return true;
                if (world.Platoons.Find(c.Leader) is { Dead: false } leader
                        && Vector2.Distance(leader.Position, link.Centre) <= link.Radius + ThreatReach)
                    return true;
            }
        }

        return false;
    }

    internal static bool IsNight(World world)
    {
        double h = (world.GameHours % 24 + 24) % 24;
        return h < world.Settings.Sunrise || h >= world.Settings.Sunset;
    }

    static List<Fixture> Doors(World world, string key)
    {
        var list = new List<Fixture>();
        foreach (var f in world.Fixtures.OfBuilding(key))
            if (f.Kind == FixtureKind.Door) list.Add(f);
        return list;
    }

    /// <summary>A door of the gate is broken, or bashed below full health.</summary>
    static bool Broken(List<Fixture> doors)
    {
        foreach (var d in doors)
            if (d.DoorBroken || d.DoorProgress < 1) return true;
        return false;
    }

    /// <summary>Makes the doors whole again, as the game's door repair does when it is done (no longer broken, full health, navigation told).</summary>
    static void Repair(World world, List<Fixture> doors)
    {
        foreach (var d in doors)
        {
            if (!d.DoorBroken && d.DoorProgress >= 1) continue;
            d.DoorProgress = 1;
            if (!d.DoorBroken) continue;
            d.DoorBroken = false;
            world.Fixtures.Touch(d);
        }
    }

    static bool DoorwayOccupied(World world, List<Fixture> doors)
    {
        foreach (var door in doors)
        {
            if (world.Fixtures.DoorSpotOf(door) is not { } spot) return true;
            foreach (ref readonly var character in world.Characters.Next)
                if (character.Alive && InDoorway(character.Position, spot)) return true;
        }
        return false;
    }

    internal static bool InDoorway(Vector3 position, DoorSpot spot)
    {
        var offset = position - spot.Centre;
        if (MathF.Abs(offset.Y) > MathF.Max(spot.HalfHeight, 40)) return false;
        var flat = new Vector2(offset.X, offset.Z);
        var normal = new Vector2(spot.Normal.X, spot.Normal.Z);
        float depth = Vector2.Dot(flat, normal);
        return MathF.Abs(depth) <= 12 && (flat - normal * depth).LengthSquared() <= MathF.Pow(spot.HalfWidth + 6, 2);
    }

    /// <summary>Closes the doors and locks them once closed (a smashed door stays as it is).</summary>
    static void Shut(World world, List<Fixture> doors)
    {
        if (doors.Any(d => !d.DoorBroken && d.Motion != DoorMotion.Closed) && DoorwayOccupied(world, doors))
        {
            foreach (var door in doors)
            {
                if (door.DoorBroken || door.Motion == DoorMotion.Closed) continue;
                door.WantsLock = false;
                if (door.Motion == DoorMotion.Closing) door.Motion = DoorMotion.Opening;
            }
            return;
        }
        foreach (var d in doors)
        {
            if (d.DoorBroken) continue;
            d.WantsLock = true;
            if (d.Motion == DoorMotion.Opening) d.Motion = DoorMotion.Closing;
            else if (d.Motion == DoorMotion.Open) FixtureRegistry.CloseDoor(d);
            else if (d.Motion == DoorMotion.Closed && d.Lock is { Locked: false }) world.Fixtures.SetLocked(d, true);
        }
    }

    /// <summary>Unlocks the doors and opens them.</summary>
    static void Open(World world, List<Fixture> doors)
    {
        foreach (var d in doors)
        {
            if (d.DoorBroken) continue;
            d.WantsLock = false;
            if (d.Lock is { Locked: true }) world.Fixtures.SetLocked(d, false);
            if (d.Motion == DoorMotion.Closing) d.Motion = DoorMotion.Opening;
            else if (d.Motion == DoorMotion.Closed) FixtureRegistry.OpenDoor(d);
        }
    }

    static GateView View(GateLink g, List<Fixture> doors, byte held, bool player, string repair)
    {
        var at = Vector3.Zero;
        float open = 0;
        bool broken = false, locked = true, closed = true, opening = false, closing = false;
        foreach (var d in doors)
        {
            at += d.Position;
            open = Math.Max(open, d.OpenAmount);
            broken |= d.DoorBroken;
            if (d.Lock is not { Locked: true }) locked = false;
            if (d.Motion != DoorMotion.Closed) closed = false;
            opening |= d.Motion == DoorMotion.Opening;
            closing |= d.Motion == DoorMotion.Closing;
        }
        at /= doors.Count;

        string state = broken ? "broken" : opening ? "opening" : closing ? "closing" : !closed ? "open" : locked ? "locked" : "shut";
        string why = player ? "yours"
            : (held & ManualShut) != 0 ? "held shut"
            : (held & ManualOpen) != 0 ? "held open"
            : (held & Raid) != 0 ? "raid"
            : (held & Night) != 0 ? "night" : "";
        if (broken && repair.Length > 0) why = why.Length > 0 ? $"{why}; {repair}" : repair;
        return new GateView(g.Key, g.Town, g.Name, at, state, why, open);
    }

    /// <summary>The lock rounds of a town's residents: a new gate is not locked up while this mod holds it open, or the settings keep new gates open.</summary>
    internal bool BlocksRound(string building, bool locking)
    {
        if (!Towns.GateByKey.ContainsKey(building)) return false;
        byte held = _held.GetValueOrDefault(building);
        if (locking) return (held & ManualOpen) != 0 || (_options.Night == TownWallsSettings.NightOpen && (held & ShutReasons) == 0);
        return (held & ShutReasons) != 0;   // no one unlocks a gate this mod holds shut
    }

    public void Hash(ref StateHasher hasher)
    {
        // each part only while it holds something: worlds where the mod holds nothing hash as without it (the wall sites are hashed by the game)
        if (_held.Count > 0)
        {
            hasher.Add(0x54574754);
            hasher.Add(_held.Count);
            foreach (var (k, v) in _held)
            {
                hasher.Add(Rng.StableHash(k));
                hasher.Add((int)v);
            }
        }

        Walls.Hash(ref hasher);
        if (_gateBroken.Count > 0)
        {
            hasher.Add(0x54574752);
            hasher.Add(_gateBroken.Count);
            foreach (var (k, v) in _gateBroken)
            {
                hasher.Add(Rng.StableHash(k));
                hasher.Add((float)v);
            }
        }
    }

    /// <summary>
    /// Save format 2: version byte; the held gates (count, then key and reasons); the pieces that are not whole (count, then key, health, destroyed,
    /// the game hour it broke); the broken gates waiting for repair (count, then key and game hour). Saved data in another format (0.2.0's format 1,
    /// or one this version does not know) is not read: the mod's state starts fresh (gates back to the settings, every new wall whole), said once.
    /// </summary>
    public void Write(Stream stream)
    {
        using var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        w.Write(SaveFormat);
        w.Write(_held.Count);
        foreach (var (k, v) in _held)
        {
            w.Write(k);
            w.Write(v);
        }

        Walls.Write(w);
        w.Write(_gateBroken.Count);
        foreach (var (k, v) in _gateBroken)
        {
            w.Write(k);
            w.Write(v);
        }
    }

    public void Read(Stream stream)
    {
        _held.Clear();
        _gateBroken.Clear();
        Walls.ClearSaved();
        try
        {
            using var r = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
            byte format = r.ReadByte();
            if (format != 1 && format != SaveFormat)
            {
                TownWallsMod.Context?.Log($"gates and walls: saved data in format {format} (an older or unknown Town Walls) not read; gates back to the settings, every new wall whole");
                return;
            }

            int n = r.ReadInt32();
            if (n < 0 || n > 100_000) throw new InvalidDataException($"bad count {n}");
            for (int i = 0; i < n; i++)
            {
                string k = r.ReadString();
                byte v = r.ReadByte();
                if (v != 0) _held[k] = v;
            }

            // Format 1 ends after the gate holds. It predates wall damage and gate repair timers.
            if (format == 1) return;

            Walls.Read(r);
            int g = r.ReadInt32();
            if (g < 0 || g > 100_000) throw new InvalidDataException($"bad gate count {g}");
            for (int i = 0; i < g; i++)
            {
                string k = r.ReadString();
                double since = r.ReadDouble();
                if (double.IsFinite(since)) _gateBroken[k] = since;
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or EndOfStreamException)
        {
            _held.Clear();
            _gateBroken.Clear();
            Walls.ClearSaved();
            TownWallsMod.Context?.LogError($"gates and walls: saved data unreadable ({e.Message}); gates back to the settings, every new wall whole");
        }
    }

    /// <summary>The walls' saved state (the check program).</summary>
    internal IReadOnlyDictionary<string, WallKeeper.Saved> WallsToSave => Walls.ToSave();
}

/// <summary>
/// A prefix on the internal static <c>LockSystem.Start(World, int worker, Round round, Fixture first, TaskSource source)</c>, where every door round
/// starts: the wardens' lock-ups (at night) and opening up (in the morning), and a gate guard opening its shut gate (AI goals: WardenGoals,
/// GateGoals). It says "no" (false: refused) for a round on a new gate the keeper holds (see <see cref="GateKeeper.BlocksRound"/>), as the game
/// says for a home whose doors are all locked already: a warden's goal backs off and the character chooses again, a gate guard stands at its post
/// without opening the gate. Cage and release rounds, and rounds on any other building, pass.
/// </summary>
internal static class GateRounds
{
    /// <summary>What the hook needs, for the "not in this game" line.</summary>
    internal const string Wanted = "Meitou.Simulation.Locks.LockSystem.Start(World, int, Round, Fixture, TaskSource)";

    /// <summary>Rounds refused on a new gate since the mod started (the self test reports it).</summary>
    internal static int Refused;

    internal static MethodBase? Target() =>
        AccessTools.Method(typeof(LockSystem), "Start", [typeof(World), typeof(int), typeof(Round), typeof(Fixture), typeof(Meitou.Simulation.Ai.TaskSource)]);

    public static bool Prefix(World world, Round round, ref bool __result)
    {
        try
        {
            if (round is null || round.Kind is not (RoundKind.LockDoors or RoundKind.UnlockDoors) || round.Building is not { } building) return true;
            if (GateKeeper.Of(world) is not { } keeper || !keeper.BlocksRound(building, round.Kind == RoundKind.LockDoors)) return true;
            __result = false;
            Refused++;
            return false;
        }
        catch
        {
            return true;
        }
    }
}

/// <summary>
/// A test switch for the headless engine check (meitou-tools mod-check), inert unless TownWalls.selftest.txt lies in the mod folder. Lines:
/// <c>shut N</c> holds every new gate shut from tick N; <c>auto N</c> gives them back to the settings at tick N; <c>report N</c> logs the state every N
/// ticks; <c>break N</c> strikes a breakable piece at tick N (a friend's blow, then an enemy's until it falls; see GateKeeper.SelfBreak);
/// <c>breaktown NAME</c> which town's piece; <c>gatebreak N</c> breaks the loaded new gates' doors at tick N; <c>wallsoff N</c> switches breakable walls
/// off at tick N (that world only: every piece taken away); <c>rebuild D</c> the rebuild time in game
/// days instead of the setting's; <c>ignoreplayer</c> counts nobody of the player's as in a town. Never shipped (the Workshop item lists its files).
/// </summary>
internal sealed record SelfTest(long ShutAt, long AutoAt, long Every)
{
    internal static SelfTest? Current;

    public long BreakAt { get; init; } = -1;
    public long GateBreakAt { get; init; } = -1;
    public long WallsOffAt { get; init; } = -1;
    public double? RebuildDays { get; init; }
    public bool IgnorePlayer { get; init; }
    public string BreakTown { get; init; } = "";

    internal static SelfTest? Read(string folder)
    {
        string path = Path.Combine(folder, "TownWalls.selftest.txt");
        if (!File.Exists(path)) return null;
        long shut = -1, auto = -1, every = 30, brk = -1, gatebreak = -1, wallsoff = -1;
        double? rebuild = null;
        bool ignore = false;
        string town = "";
        foreach (var raw in File.ReadAllLines(path))
        {
            string line = raw.Trim();
            if (line == "ignoreplayer") ignore = true;
            if (line.StartsWith("breaktown ", StringComparison.Ordinal)) town = line[10..].Trim();
            var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (p.Length != 2) continue;
            if (p[0] == "rebuild" && double.TryParse(p[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d)
                    && d >= 0)
                rebuild = d;
            if (!long.TryParse(p[1], out long n)) continue;
            if (p[0] == "shut") shut = n;
            if (p[0] == "auto") auto = n;
            if (p[0] == "report") every = Math.Max(1, n);
            if (p[0] == "break") brk = n;
            if (p[0] == "gatebreak") gatebreak = n;
            if (p[0] == "wallsoff") wallsoff = n;
        }
        return new SelfTest(shut, auto, every)
            { BreakAt = brk, GateBreakAt = gatebreak, WallsOffAt = wallsoff, RebuildDays = rebuild, IgnorePlayer = ignore, BreakTown = town };
    }

    internal GateOrderKind? OrderAt(long tick) => tick == ShutAt ? GateOrderKind.Shut : tick == AutoAt ? GateOrderKind.Auto : null;

    internal bool Reports(long tick) => tick % Every == 0;
}
