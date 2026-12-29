using System.Numerics;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Population;

namespace TownWalls;

/// <summary>
/// Town Walls, the code half. The walls themselves are map files in the same folder (TownWalls.mod + leveldata), read by the game, not by this code.
/// The code: each big town's walls (old and new) take a shade of their own, or their ruling faction's, and look burnt when the town lies in ruins;
/// the new gates can be kept open, shut at night or shut when an army comes, and show their name and state while Alt is held; the full-length new
/// wall sections can be broken by the town's enemies and are rebuilt in time; a look at the loaded world counts the mod's pieces and finds those
/// standing in other mods' buildings. See README.txt.
/// </summary>
/// <remarks>
/// Meitou calls <see cref="Initialize"/> once per game session, on a background thread, after the game data is loaded and before the first world
/// exists. A missing game member switches its part off with a log line, never throws.
/// </remarks>
public sealed class TownWallsMod : IMod
{
    internal static ModContext? Context;

    /// <summary>The wall table (null when it could not be read).</summary>
    internal static WallTable? Table;

    /// <summary>Both patches breakable walls need are applied (the site filter and the strike rule).</summary>
    internal static bool WallsReady;

    public void Initialize(ModContext c)
    {
        Context = c;
        var on = new List<string>();
        var off = new List<string>();
        var applied = new List<Hook>();

        var settings = new TownWallsSettings();
        var group = c.AddSettings(settings);
        Options.Current = settings.ToOptions();
        Table = WallTable.Load(c.Folder, out string? tableProblem);
        Tint.Table = Table;
        if (Table is not null)
        {
            try
            {
                Towns.Link(Table, c.Population?.Sites ?? []);
            }
            catch (Exception e)
            {
                c.LogError($"towns not linked ({e.GetType().Name}: {e.Message}): shades by faction, burnt walls and gate names are off");
            }

            try
            {
                WallCatalog.Load(Table, c.Folder, c.Data);
            }
            catch (Exception e)
            {
                WallCatalog.Summary = $"pieces not read ({e.GetType().Name}: {e.Message})";
                c.LogError($"breakable walls: {WallCatalog.Summary}: the walls do not break");
            }
        }
        Tint.Apply(Options.Current);
        group.Changed += _ =>
        {
            var before = Options.Current;
            Options.Current = settings.ToOptions();
            if (before.FactionBanners != Options.Current.FactionBanners) WallBanners.QueueAll();
            Tint.Apply(Options.Current);
            c.Log($"settings changed: {Options.Current.Describe()}");
        };

        foreach (var hook in Hooks.All)
        {
            if (Table is null && (hook == Hooks.Shade || hook == Hooks.Rounds || hook == Hooks.Labels))
            {
                off.Add($"{hook.Name} ({tableProblem})");
                continue;
            }

            if ((hook == Hooks.Sites || hook == Hooks.SitePlaces || hook == Hooks.SiteRevisions || hook == Hooks.Strikes) && WallCatalog.Pieces.Count == 0)
            {
                off.Add($"{hook.Name} (no breakable pieces: {WallCatalog.Summary})");
                continue;
            }

            if (hook == Hooks.Sites && !(applied.Contains(Hooks.SitePlaces) && applied.Contains(Hooks.SiteRevisions)))
            {
                off.Add($"{hook.Name} (the replay's places cannot follow it)");
                continue;
            }

            if (Hooks.Problem(hook) is { } problem)
            {
                off.Add($"{hook.Name} ({problem})");
                continue;
            }

            try
            {
                c.Harmony.Patch(hook.Find()!, hook.Prefix, hook.Postfix);
                on.Add(hook.Name);
                applied.Add(hook);
            }
            catch (Exception e)
            {
                off.Add($"{hook.Name} (patch refused: {e.GetBaseException().Message})");
            }
        }

        WallsReady = applied.Contains(Hooks.Sites) && applied.Contains(Hooks.Strikes);
        if ((SelfTest.Current = SelfTest.Read(c.Folder)) is { } test) c.Log($"SELF TEST on: {test}");
        if (Table is not null)
        {
            c.AddSystem("townwalls.gates", b => new GateKeeper(c.Population!, b.Find<PopulationSystem>(), b.Find<LockSystem>()), SystemAnchor.End);
            on.Add("gate keeper and town watch");
        }
        else off.Add($"gate keeper and town watch ({tableProblem})");

        c.AddDebugCommand("Town Walls: wall piece at screen centre", d => Near(d.Target.X, d.Target.Z));
        c.AddDebugCommand("Town Walls: nearest new gate", d => NearestGate(d.Target.X, d.Target.Z));
        c.AddDebugCommand("Town Walls: status", _ => Status());

        string table = Table is { } t ? $"{t.Towns.Count} towns, {t.Placements} wall pieces ({t.Towns.Sum(x => x.New)} new, {t.Towns.Sum(x => x.Gates.Count)} gates)" : "no table";
        string linked = Towns.Unlinked.Length > 0 ? $"; not found among the game's towns: {Towns.Unlinked}" : "";
        string walls = $"breakable walls: {WallCatalog.Summary}{(WallsReady || WallCatalog.Pieces.Count == 0 ? "" : " (their patches are off: the walls do not break)")}";
        c.Log($"ready {c.Manifest.Version}: {Options.Current.Describe()}; {table}{linked}; {walls}; on: {Join(on)}; off: {Join(off)}");
    }

    internal static string Status()
    {
        string table = Table is { } t ? $"{t.Towns.Count} towns, {t.Placements} wall pieces" : "no wall table";
        var (shaded, cleared) = Tint.Counts;
        string world = LevelView.Report is { } r
            ? r.Problem is { } p ? $"world look failed: {p}"
                : $"{r.NewTotal} of {r.NewWantedTotal} new pieces in this world, {r.Conflicts.Count} in other mods' buildings"
            : "world look not done yet";
        var views = GateKeeper.Views;
        string gates = Table is { } tt ? $"{tt.Towns.Sum(x => x.Gates.Count)} new gates ({views.Count} loaded: "
            + $"{views.Count(v => v.State is "open" or "opening")} open, {views.Count(v => v.State is "shut" or "closing")} shut, {views.Count(v => v.State == "locked")} locked"
            + $"; {GateKeeper.Current?.Held.Count ?? 0} held by the mod)" : "no gates";
        var wr = WallReport.Current;
        string walls = !WallsReady ? $"walls do not break ({WallCatalog.Summary})"
            : !Options.Current.BreakableWalls ? "breakable walls switched off"
            : $"{wr?.Registered ?? 0} breakable wall pieces ({wr?.Broken.Sum() ?? 0} broken, {wr?.Damaged.Sum() ?? 0} damaged)";
        return $"Town Walls: {table}; {world}; {gates}; {walls}; {Options.Current.Describe()}; {shaded:N0} wall parts shaded ({cleared:N0} shades taken off)";
    }

    /// <summary>The wall piece of the table nearest a point (F10 row at the screen centre, console "near"): to its whole length once the world look is done.</summary>
    internal static string Near(float x, float z)
    {
        if (Table is not { } table) return "Town Walls: no wall table";
        var at = new Vector2(x, z);
        var pieces = LevelView.Report?.Pieces;
        (string Town, string Key, bool New, bool Gate, string Shade)? best = null;
        float bestD = float.MaxValue;
        for (int ti = 0; ti < table.Towns.Count; ti++)
        {
            var t = table.Towns[ti];
            for (int i = 0; i < t.Placements.Count && i < t.Xz.Count; i++)
            {
                string key = t.Placements[i];
                float d = pieces is not null && pieces.TryGetValue(key, out var piece)
                    ? Geometry.ToSegment(at, piece.Start, piece.End)
                    : Vector2.Distance(new(t.Xz[i].X, t.Xz[i].Z), at);
                if (d < bestD)
                {
                    bestD = d;
                    best = (t.Name, key, i >= t.Old, t.Gates.Contains(key), ShadeName(ti, t));
                }
            }
        }

        if (best is not { } b || bestD > 400) return "Town Walls: no town wall within 40 m";
        string what = b.Gate ? $"new gate, {GateName(b.Key) ?? "gate"}" : b.New ? "new wall piece" : "old wall piece";
        string missing = pieces is not null && !pieces.ContainsKey(b.Key) ? ", NOT in this world" : "";
        string conflict = LevelView.Report?.Conflicts.FirstOrDefault(c => c.Piece == b.Key) is { } c
            ? $", stands in '{c.Building}' (placed by {c.Source})" : "";
        string state = GateKeeper.Views.FirstOrDefault(v => v.Key == b.Key) is { } v ? $", {v.State}{(v.Why.Length > 0 ? $" ({v.Why})" : "")}"
            : WallReport.Current?.Hurt.FirstOrDefault(h => h.Key == b.Key) is { } h ? $", {Describe(h)}"
            : WallCatalog.ByKey.ContainsKey(b.Key) && WallsReady && Options.Current.BreakableWalls ? ", breakable, whole" : "";
        return $"Town Walls: {b.Town}: shade {b.Shade} ({what} {b.Key}, {bestD / 10:0} m away{state}{missing}{conflict})";
    }

    /// <summary>The nearest loaded new gate (F10 row).</summary>
    internal static string NearestGate(float x, float z)
    {
        var views = GateKeeper.Views;
        if (views.Count == 0) return "Town Walls: no new gate is loaded near you (gates show once their town is loaded)";
        var v = views.MinBy(g => Vector2.Distance(new(g.Position.X, g.Position.Z), new(x, z)))!;
        float d = Vector2.Distance(new(v.Position.X, v.Position.Z), new(x, z));
        return $"Town Walls: {GateLabels.Text(v)}, {d / 10:0} m away ({v.Key})";
    }

    /// <summary>The shade a town's walls take now, by name ("Slate", "Ice (ruling faction)", "none", ", burnt").</summary>
    static string ShadeName(int index, WallTable.Town t)
    {
        var o = Options.Current;
        var s = TownStates.Current;
        string shade = !o.Shades ? "none"
            : o.FollowFaction ? s is not null && index < s.FactionShade.Length && s.FactionShade[index] is { } f ? $"{f} ({s.FactionName[index]})" : "none (no ruling faction)"
            : o.ShadeOf(t.Name, t.Shade) is { } hex ? TownWallsSettings.Palette.FirstOrDefault(kv => kv.Value == hex).Key ?? hex : "none";
        bool burnt = o.BurntRuins && s is not null && index < s.Ruined.Length && s.Ruined[index];
        return burnt ? $"{shade}, burnt (the town lies in ruins)" : shade;
    }

    static string? GateName(string key) => Towns.GateByKey.TryGetValue(key, out var g) ? $"{g.Town} {g.Name}" : null;

    /// <summary>The console's "towns": per town its pieces, gates, shade and state.</summary>
    internal static IEnumerable<string> TownLines()
    {
        if (Table is not { } table) return ["Town Walls: no wall table"];
        var report = LevelView.Report;
        var lines = new List<string>();
        for (int i = 0; i < table.Towns.Count; i++)
        {
            var t = table.Towns[i];
            string found = report is { Problem: null } r ? $", {r.NewFound[i]}/{r.NewWanted[i]} new and {r.OldFound[i]}/{r.OldWanted[i]} old in this world" : "";
            string conflicts = report?.Conflicts.Count(c => c.Town == t.Name) is > 0 and var n ? $", {n} in other mods' buildings" : "";
            int breakable = WallCatalog.Pieces.Count(p => p.Table == i);
            var wr = WallReport.Current;
            string walls = breakable == 0 ? "" : wr is not null && i < wr.Broken.Length && (wr.Broken[i] > 0 || wr.Damaged[i] > 0)
                ? $", {breakable} breakable ({wr.Broken[i]} broken, {wr.Damaged[i]} damaged)" : $", {breakable} breakable";
            var codes = GateKeeper.Codes;
            int real = t.Gates.Count(g => codes.TryGetValue(g, out var c) && RebuildRule.IsRealGate(c));
            string walled = t.Gates.Count == 0 ? "" : GateKeeper.Walled.TryGetValue(i, out var w)
                ? w switch
                {
                    true => $"; walled: {real} of {t.Gates.Count} new gates stand between walled ground and the outside (raid lockdown can act)",
                    false => "; not walled: no new gate stands between walled ground and the outside (an opening or a breach; raid lockdown leaves it)",
                    _ => "; walled or not: gate codes not known yet",
                }
                : "; walled or not: shown once the town is loaded";
            lines.Add($"{t.Name}: {t.Old} old + {t.New} new pieces, {t.Gates.Count} gates{found}{conflicts}{walls}; shade {ShadeName(i, t)}{walled}");
        }
        return lines;
    }

    /// <summary>The console's "gates [town]": every new gate, loaded or not.</summary>
    internal static IEnumerable<string> GateLines(string town)
    {
        var views = GateKeeper.Views.ToDictionary(v => v.Key, StringComparer.Ordinal);
        var held = GateKeeper.Current?.Held ?? new Dictionary<string, byte>();
        var lines = new List<string>();
        foreach (var link in Towns.Links)
        {
            if (town.Length > 0 && !link.Name.Contains(town, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var g in link.Gates)
            {
                string state = views.TryGetValue(g.Key, out var v) ? $"{v.State}{(v.Why.Length > 0 ? $" ({v.Why})" : "")}" : "not loaded";
                string h = held.TryGetValue(g.Key, out var r) ? $" [held: {Reasons(r)}]" : "";
                string codes = GateKeeper.Codes.TryGetValue(g.Key, out var c)
                    ? $"; gate codes {string.Join("|", c)}{(RebuildRule.IsRealGate(c) ? " (between walled ground and the outside)" : " (one area on both sides)")}" : "";
                lines.Add($"{link.Name} {g.Name}: {state}{h}{codes} ({g.Key})");
            }
        }
        return lines.Count > 0 ? lines : [$"Town Walls: no new gate{(town.Length > 0 ? $" in a town named like '{town}'" : "")}"];
    }

    static string Reasons(byte r) => string.Join(", ", new[] { (GateKeeper.Raid, "raid"), (GateKeeper.Night, "night"), (GateKeeper.ManualShut, "shut by you"),
        (GateKeeper.ManualOpen, "open by you"), (GateKeeper.Release, "to be opened") }.Where(x => (r & x.Item1) != 0).Select(x => x.Item2));

    /// <summary>The console's open/shut/auto: an order for the simulation (next tick).</summary>
    internal static string OrderGates(string town, GateOrderKind kind)
    {
        if (Context is not { } c) return "Town Walls: not started";
        string target = town.Equals("all", StringComparison.OrdinalIgnoreCase) || town == "*" ? "*" : town;
        var link = target == "*" ? null : Towns.Links.FirstOrDefault(l => l.Name.Equals(town, StringComparison.OrdinalIgnoreCase))
            ?? Towns.Links.FirstOrDefault(l => l.Name.Contains(town, StringComparison.OrdinalIgnoreCase));
        if (target != "*" && link is null) return $"Town Walls: no town named like '{town}' (towns: {string.Join(", ", Towns.Links.Where(l => l.Gates.Count > 0).Select(l => l.Name))})";
        if (link is { Gates.Count: 0 }) return $"Town Walls: {link.Name} has no new gates";
        c.Enqueue(new GateOrder(link?.Name ?? "*", kind) { Tick = c.Tick + 1 });
        string what = kind switch { GateOrderKind.Open => "opened and held open", GateOrderKind.Shut => "shut, locked and held shut", _ => "back to the settings" };
        return $"Town Walls: the new gates of {link?.Name ?? "every town"}: {what}";
    }

    /// <summary>A damaged or broken piece in words.</summary>
    internal static string Describe(WallView h) =>
        $"{(h.Broken ? "broken" : $"damaged ({h.Health:0.0} of {h.Target:0.#})")} {RebuildRule.Hours(h.HoursSince)} ago, "
        + (h.HoursLeft > 0 ? $"rebuilt in {RebuildRule.Hours(h.HoursLeft)} if nobody of yours is in the town then" : $"rebuilt when it can: {h.Waits ?? "next check"}");

    /// <summary>The console's "walls [town]": the damaged and broken pieces.</summary>
    internal static IEnumerable<string> WallLines(string town)
    {
        if (!WallsReady) return [$"Town Walls: walls do not break in this game ({WallCatalog.Summary})"];
        if (!Options.Current.BreakableWalls) return ["Town Walls: breakable walls are switched off in the settings"];
        var wr = WallReport.Current;
        if (wr is null) return ["Town Walls: the walls are not registered yet (a game must be running)"];
        var hurt = wr.Hurt.Where(h => town.Length == 0 || h.Town.Contains(town, StringComparison.OrdinalIgnoreCase)).ToList();
        if (hurt.Count == 0) return [$"Town Walls: every breakable piece is whole ({wr.Registered} pieces{(town.Length > 0 ? $"; town filter '{town}'" : "")})"];
        return hurt.Select(h => $"{h.Town}: {h.Key} {Describe(h)}");
    }

    /// <summary>A town argument of the console ("all" or "*" = every town).</summary>
    internal static string TownArg(string town) => town.Equals("all", StringComparison.OrdinalIgnoreCase) ? "*" : town;

    /// <summary>The console's test orders (break, gatebreak, hurry): sent to the simulation (next tick); the result goes to the log.</summary>
    internal static string OrderWalls(WallOrderKind kind, string target, float x, float z, string what)
    {
        if (Context is not { } c) return "Town Walls: not started";
        c.Enqueue(new WallOrder(kind, target, x, z) { Tick = c.Tick + 1 });
        return $"Town Walls: {what} (the result goes to the log)";
    }

    /// <summary>The console's "conflicts".</summary>
    internal static IEnumerable<string> ConflictLines()
    {
        if (LevelView.Report is not { } r) return ["Town Walls: the look at the world is not done yet (it runs once the game shows the world)"];
        if (r.Problem is { } p) return [$"Town Walls: the look at the world failed: {p}"];
        if (r.Conflicts.Count == 0) return [$"Town Walls: no new piece stands in another mod's building ({r.NewTotal} of {r.NewWantedTotal} new pieces in this world)"];
        var lines = new List<string> { $"Town Walls: {r.Conflicts.Count} new pieces stand in other mods' buildings (the load order does not move them; Meitou's level editor can clear a piece by its key):" };
        foreach (var x in r.Conflicts)
            lines.Add($"  {x.Town}: {(x.Gate ? "gate" : "wall")} {x.Piece} stands {x.Depth / 10:0.0} m inside '{x.Building}' (placed by {x.Source}) at {x.At.X:0} {x.At.Y:0}");
        return lines;
    }

    static string Join(List<string> parts) => parts.Count == 0 ? "none" : string.Join(", ", parts);
}
