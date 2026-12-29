using System.Globalization;
using System.Reflection;
using HarmonyLib;
using Meitou.Game.DevTools;

namespace TownWalls;

/// <summary>
/// One Harmony patch and the game members it needs.
/// </summary>
internal sealed record Hook(string Name, string Wanted, Func<MethodBase?> Find, HarmonyMethod? Prefix = null, HarmonyMethod? Postfix = null,
    Func<string?>? Also = null);

/// <summary>
/// Everything the mod patches, found BY NAME (most are the game's internals), in one place. A missing member turns its part off with a log line;
/// TownWallsCheck resolves and applies every hook offline against the game the mod is built for.
/// </summary>
internal static class Hooks
{
    internal static readonly Hook Shade = new("wall shades", "Meitou.Game.Rendering.Objects.WorldObjectRenderer.Emit(ObjectStreamer.Instance inst, ...)",
        Tint.Target, Prefix: new HarmonyMethod(typeof(Tint), nameof(Tint.Prefix)) { priority = Priority.Last }, Also: Tint.Missing);

    internal static readonly Hook Rounds = new("gate lock rounds", GateRounds.Wanted, GateRounds.Target,
        Prefix: new HarmonyMethod(typeof(GateRounds), nameof(GateRounds.Prefix)));

    internal static readonly Hook Labels = new("gate labels", "Meitou.Game.Ui.GroundItemPicks.AddItemLabels(List<UiControl>)",
        GateLabels.Target, Postfix: new HarmonyMethod(typeof(GateLabels), nameof(GateLabels.Postfix)), Also: GateLabels.Missing);

    internal static readonly Hook Level = new("level view", "Meitou.Game.Host.WorldSync.BuildingSync.UpdateBuildings(bool)",
        LevelView.Target, Postfix: new HarmonyMethod(typeof(LevelView), nameof(LevelView.Postfix)), Also: LevelView.Missing);

    internal static readonly Hook Console = new("console command 'townwalls'", "Meitou.Game.DevTools.DevConsoleHost.RegisterConsoleCommands()",
        TownWallsConsole.Target, Postfix: new HarmonyMethod(typeof(TownWallsConsole), nameof(TownWallsConsole.AfterRegister)), Also: TownWallsConsole.Missing);

    internal static readonly Hook Sites = new("wall sites hidden while whole", "Meitou.Simulation.Construction.BuildingRegistry.Published(World)",
        WallFilter.Target, Postfix: new HarmonyMethod(typeof(WallFilter), nameof(WallFilter.Postfix)), Also: WallFilter.Missing);

    // These two go on before Sites: the shown list may never be handed out without them.
    internal static readonly Hook SitePlaces = new("wall sites in the replay's places", "Meitou.Simulation.Construction.BuildingRegistry.PublishedZonePlaces()",
        WallFilter.PlacesTarget, Postfix: new HarmonyMethod(typeof(WallFilter), nameof(WallFilter.PlacesPostfix)), Also: WallFilter.PlacesMissing);
    internal static readonly Hook SiteRevisions = new("wall sites in the replay's revisions",
        "Meitou.Simulation.Construction.BuildingRegistry.PublishedZoneRevisions()", WallFilter.RevisionsTarget,
        Postfix: new HarmonyMethod(typeof(WallFilter), nameof(WallFilter.RevisionsPostfix)), Also: WallFilter.RevisionsMissing);

    internal static readonly Hook Strikes = new("only the town's enemies break its walls",
        "Meitou.Simulation.Combat.CombatSystem.StrikeWall(World, BuildSite, float, int)", WallStrikes.Target,
        Prefix: new HarmonyMethod(typeof(WallStrikes), nameof(WallStrikes.Prefix)));

    internal static readonly Hook BannerLay = new("faction wall banners", "WorldObjects.LayPlacement",
        WallBanners.LayTarget, Postfix: new HarmonyMethod(typeof(WallBanners), nameof(WallBanners.AfterLay)), Also: WallBanners.MissingLay);
    internal static readonly Hook BannerRedraw = new("refresh faction wall banners", "ObjectStreamer.Update",
        WallBanners.UpdateTarget, Postfix: new HarmonyMethod(typeof(WallBanners), nameof(WallBanners.AfterUpdate)), Also: WallBanners.MissingReload);

    internal static readonly Hook[] All = [Shade, Rounds, Labels, Level, Console, SitePlaces, SiteRevisions, Sites, Strikes, BannerLay, BannerRedraw];

    internal static string? Problem(Hook hook)
    {
        if (hook.Find() is null) return $"not in this game: {hook.Wanted}";

        return hook.Also?.Invoke() is { } missing ? $"not in this game: {missing}" : null;
    }
}

/// <summary>
/// The console command <c>townwalls</c>: the mod's state for a player or a script (the agent channel runs each line through the dev console), and the
/// gate orders. Runs on the window thread: reads only what the mod publishes, and sends orders to the simulation as commands.
/// </summary>
internal static class TownWallsConsole
{
    static Type? Host => AccessTools.TypeByName("Meitou.Game.DevTools.DevConsoleHost");

    internal static MethodBase? Target() => Host is { } host ? AccessTools.Method(host, "RegisterConsoleCommands", Type.EmptyTypes) : null;

    internal static string? Missing() =>
        Host is { } host && AccessTools.Field(host, "DevConsole") is null ? "Meitou.Game.DevTools.DevConsoleHost.DevConsole (field)" : null;

    internal const string Usage = "townwalls status | near <x> <z> | towns | gates [town] | walls [town] | open|shut|auto <town|all> | conflicts"
        + " | test orders: break <piece key | x z> | gatebreak <town|all> | hurry <town|all>";

    public static void AfterRegister(object __instance)
    {
        try
        {
            if (AccessTools.Field(__instance.GetType(), "DevConsole")?.GetValue(__instance) is not DevConsole console)
            {
                TownWallsMod.Context?.LogError("console command: no console");
                return;
            }

            console.Register(new ConsoleCommand("townwalls", Usage, "Town Walls: status, towns, gates (and orders for them), broken walls, conflicts with other mods", Run));
        }
        catch (Exception e)
        {
            TownWallsMod.Context?.LogError($"console command: {e.GetType().Name}: {e.Message}");
        }
    }

    static void Run(IReadOnlyList<string> args, DevConsole console)
    {
        foreach (var line in Answer(args)) console.Print(line);
    }

    /// <summary>The command's lines (also what the check program runs).</summary>
    internal static IEnumerable<string> Answer(IReadOnlyList<string> args)
    {
        string verb = args.Count > 0 ? args[0].ToLowerInvariant() : "status";
        string rest = string.Join(' ', args.Skip(1));
        switch (verb)
        {
            case "status":
                return [TownWallsMod.Status()];
            case "near" when args.Count >= 3 && float.TryParse(args[1], CultureInfo.InvariantCulture, out float x)
                    && float.TryParse(args[2], CultureInfo.InvariantCulture, out float z):
                return [TownWallsMod.Near(x, z)];
            case "towns":
                return TownWallsMod.TownLines();
            case "gates":
                return TownWallsMod.GateLines(rest);
            case "open" or "shut" or "auto" when rest.Length > 0:
                return [TownWallsMod.OrderGates(rest, verb switch { "open" => GateOrderKind.Open, "shut" => GateOrderKind.Shut, _ => GateOrderKind.Auto })];
            case "walls":
                return TownWallsMod.WallLines(rest);
            case "break" when args.Count >= 3 && float.TryParse(args[1], CultureInfo.InvariantCulture, out float bx)
                    && float.TryParse(args[2], CultureInfo.InvariantCulture, out float bz):
                return [TownWallsMod.OrderWalls(WallOrderKind.Break, "", bx, bz, $"break the breakable piece nearest {bx:0} {bz:0}")];
            case "break" when args.Count == 2:
                return [TownWallsMod.OrderWalls(WallOrderKind.Break, args[1], 0, 0, $"break {args[1]}")];
            case "gatebreak" when rest.Length > 0:
                return [TownWallsMod.OrderWalls(WallOrderKind.GateBreak, TownWallsMod.TownArg(rest), 0, 0, $"break the loaded new gates of {rest}")];
            case "hurry" when rest.Length > 0:
                return [TownWallsMod.OrderWalls(WallOrderKind.Hurry, TownWallsMod.TownArg(rest), 0, 0, $"make the broken walls and gates of {rest} due now")];
            case "conflicts":
                return TownWallsMod.ConflictLines();
            default:
                return [Usage];
        }
    }
}
