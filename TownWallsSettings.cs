using Meitou.Modding;

namespace TownWalls;

/// <summary>
/// The settings page, under the mod's row on the Settings screen's Mods page. The game's rules (docs/modding.md "Settings"): public get/set
/// properties marked [Setting], in declaration order (a section's settings together at its first one's place); bool = Off/On switch,
/// int/float/double = slider (Min and Max required), string with Options = a list; SubGroup puts a setting in a section (Gates, Walls, Shade of
/// each town), VisibleWhen names a public bool property that hides it while false. One bad setting refuses the whole mod, so TownWallsCheck builds
/// this page offline. The game keeps the player's values in meitou.user.json under each property's name: keep the names. The per-town rows follow
/// the town list of the wall table (gen/towns.py).
/// </summary>
public sealed class TownWallsSettings
{
    /// <summary>The choices of <see cref="ShadesFollow"/>.</summary>
    public const string FollowTown = "Town", FollowFaction = "Ruling faction";

    /// <summary>The choices of <see cref="GatesAtNight"/>.</summary>
    public const string NightLikeTown = "Like the town's gates", NightOpen = "Always open", NightShut = "Shut at night";

    [Setting("Wall shades", Hint = "Each big town's walls, old and new, take a slight shade of their own. Off: walls keep the game's colours.")]
    public bool Shades { get; set; } = true;

    [Setting("Shade strength", Min = 0, Max = 2, Step = 0.05, Hint = "0 = no shade, 1 = the slight shade of the palette, 2 = twice as strong.", VisibleWhen = nameof(ShadeRowsShown))]
    public double Strength { get; set; } = 1.0;

    [Setting("Shades follow", Options = [FollowTown, FollowFaction], Hint = "Town: each town keeps its own shade (below). Ruling faction: a town's walls take the shade of the faction that holds it now, and change when the town changes hands.", VisibleWhen = nameof(ShadeRowsShown))]
    public string ShadesFollow { get; set; } = FollowTown;

    [Setting("Burnt walls in ruined towns", Hint = "When most of a town's buildings lie in ruins, its walls look scorched and dark. Changes as the town falls or is rebuilt. Works with shades off too.")]
    public bool BurntRuins { get; set; } = true;

    [Setting("Faction banners", Hint = "Supported town owners hang their banners along the town walls. The banners change when the town changes hands.", SubGroup = "Walls")]
    public bool FactionBanners { get; set; } = true;

    [Setting("New gates at night", Options = [NightLikeTown, NightOpen, NightShut], Hint = "The gates this mod adds. Like the town's gates: their guards may lock them at night, as the game's own gates. Always open: never locked (raids aside). Shut at night: closed and locked from sunset to sunrise.", SubGroup = "Gates")]
    public string GatesAtNight { get; set; } = NightLikeTown;

    [Setting("Shut gates when raiders come", Hint = "When a hostile army marches on a town the game counts as walled, the town closes and locks its new gates until the attack is over (raiders then have to break them). Walled means the new gates stand between the town and the outside, as at Bad Teeth; towns whose new ring has openings are left as they are, since an army would walk round the gates. Your own gates are never touched.", SubGroup = "Gates")]
    public bool RaidLockdown { get; set; }

    [Setting("Gate labels", Hint = "While the highlight key (Alt) is held, each new gate near the camera shows its name and whether it is open, shut or locked.", SubGroup = "Gates")]
    public bool GateLabels { get; set; } = true;

    [Setting("Repair broken gates", Hint = "A new gate whose door was bashed in is repaired after the rebuild time when the doorway is clear and no army is attacking the town. Your squad can stay nearby. It then opens, shuts or locks as the gate settings above say. Your own gates are never touched.", SubGroup = "Gates")]
    public bool RepairGates { get; set; } = true;

    [Setting("Also repair the game's own gates", Hint = "The same repair for the gates the game itself placed in the towns this mod changes. Off: those stay broken, as in the game.", SubGroup = "Gates", VisibleWhen = nameof(GameGateRowShown))]
    public bool RepairGameGates { get; set; }

    [Setting("Breakable walls", Hint = "The full-length sections of the new walls can be broken by the town's enemies: in a fight next to them, or by raiders smashing a way in. A broken section shows the game's rubble and leaves a gap anyone can walk through. Only enemies of the town do damage. Off: the new walls never break, and any broken section is whole again at once.", SubGroup = "Walls")]
    public bool BreakableWalls { get; set; } = true;

    [Setting("Rebuild after (game days)", Min = 0.5, Max = 10, Step = 0.5, Hint = "How long a town waits before rebuilding walls or repairing gates. Both wait for attacks to end. Walls also wait for your squad to leave town and gates wait for the doorway to clear.", SubGroup = "Walls", VisibleWhen = nameof(RebuildRowShown))]
    public double RebuildDays { get; set; } = 2.0;

    [Setting("Shade of Heft", Options = ["Automatic", "None", "Sand", "Slate", "Moss", "Rust", "Ochre", "Lilac", "Teal", "Ash", "Rose", "Olive", "Ice", "Clay"], Hint = "Automatic: the shade the mod picked for Heft. None: no shade.", SubGroup = "Shade of each town", VisibleWhen = nameof(TownRowsShown))]
    public string ShadeHeft { get; set; } = "Automatic";

    [Setting("Shade of Drifter's Last", Options = ["Automatic", "None", "Sand", "Slate", "Moss", "Rust", "Ochre", "Lilac", "Teal", "Ash", "Rose", "Olive", "Ice", "Clay"], Hint = "Automatic: the shade the mod picked for Drifter's Last. None: no shade.", SubGroup = "Shade of each town", VisibleWhen = nameof(TownRowsShown))]
    public string ShadeDriftersLast { get; set; } = "Automatic";

    [Setting("Shade of The Hub", Options = ["Automatic", "None", "Sand", "Slate", "Moss", "Rust", "Ochre", "Lilac", "Teal", "Ash", "Rose", "Olive", "Ice", "Clay"], Hint = "Automatic: the shade the mod picked for The Hub. None: no shade.", SubGroup = "Shade of each town", VisibleWhen = nameof(TownRowsShown))]
    public string ShadeTheHub { get; set; } = "Automatic";

    [Setting("Shade of Bark", Options = ["Automatic", "None", "Sand", "Slate", "Moss", "Rust", "Ochre", "Lilac", "Teal", "Ash", "Rose", "Olive", "Ice", "Clay"], Hint = "Automatic: the shade the mod picked for Bark. None: no shade.", SubGroup = "Shade of each town", VisibleWhen = nameof(TownRowsShown))]
    public string ShadeBark { get; set; } = "Automatic";

    [Setting("Shade of Heng", Options = ["Automatic", "None", "Sand", "Slate", "Moss", "Rust", "Ochre", "Lilac", "Teal", "Ash", "Rose", "Olive", "Ice", "Clay"], Hint = "Automatic: the shade the mod picked for Heng. None: no shade.", SubGroup = "Shade of each town", VisibleWhen = nameof(TownRowsShown))]
    public string ShadeHeng { get; set; } = "Automatic";

    [Setting("Shade of Admag", Options = ["Automatic", "None", "Sand", "Slate", "Moss", "Rust", "Ochre", "Lilac", "Teal", "Ash", "Rose", "Olive", "Ice", "Clay"], Hint = "Automatic: the shade the mod picked for Admag. None: no shade.", SubGroup = "Shade of each town", VisibleWhen = nameof(TownRowsShown))]
    public string ShadeAdmag { get; set; } = "Automatic";

    [Setting("Shade of Sho-Battai", Options = ["Automatic", "None", "Sand", "Slate", "Moss", "Rust", "Ochre", "Lilac", "Teal", "Ash", "Rose", "Olive", "Ice", "Clay"], Hint = "Automatic: the shade the mod picked for Sho-Battai. None: no shade.", SubGroup = "Shade of each town", VisibleWhen = nameof(TownRowsShown))]
    public string ShadeShoBattai { get; set; } = "Automatic";

    [Setting("Shade of Mourn", Options = ["Automatic", "None", "Sand", "Slate", "Moss", "Rust", "Ochre", "Lilac", "Teal", "Ash", "Rose", "Olive", "Ice", "Clay"], Hint = "Automatic: the shade the mod picked for Mourn. None: no shade.", SubGroup = "Shade of each town", VisibleWhen = nameof(TownRowsShown))]
    public string ShadeMourn { get; set; } = "Automatic";

    [Setting("Shade of Blister Hill", Options = ["Automatic", "None", "Sand", "Slate", "Moss", "Rust", "Ochre", "Lilac", "Teal", "Ash", "Rose", "Olive", "Ice", "Clay"], Hint = "Automatic: the shade the mod picked for Blister Hill. None: no shade.", SubGroup = "Shade of each town", VisibleWhen = nameof(TownRowsShown))]
    public string ShadeBlisterHill { get; set; } = "Automatic";

    [Setting("Shade of Clownsteady", Options = ["Automatic", "None", "Sand", "Slate", "Moss", "Rust", "Ochre", "Lilac", "Teal", "Ash", "Rose", "Olive", "Ice", "Clay"], Hint = "Automatic: the shade the mod picked for Clownsteady. None: no shade.", SubGroup = "Shade of each town", VisibleWhen = nameof(TownRowsShown))]
    public string ShadeClownsteady { get; set; } = "Automatic";

    [Setting("Shade of Bad Teeth", Options = ["Automatic", "None", "Sand", "Slate", "Moss", "Rust", "Ochre", "Lilac", "Teal", "Ash", "Rose", "Olive", "Ice", "Clay"], Hint = "Automatic: the shade the mod picked for Bad Teeth. None: no shade.", SubGroup = "Shade of each town", VisibleWhen = nameof(TownRowsShown))]
    public string ShadeBadTeeth { get; set; } = "Automatic";

    [Setting("Shade of Stoat", Options = ["Automatic", "None", "Sand", "Slate", "Moss", "Rust", "Ochre", "Lilac", "Teal", "Ash", "Rose", "Olive", "Ice", "Clay"], Hint = "Automatic: the shade the mod picked for Stoat. None: no shade.", SubGroup = "Shade of each town", VisibleWhen = nameof(TownRowsShown))]
    public string ShadeStoat { get; set; } = "Automatic";

    [Setting("Shade of Catun", Options = ["Automatic", "None", "Sand", "Slate", "Moss", "Rust", "Ochre", "Lilac", "Teal", "Ash", "Rose", "Olive", "Ice", "Clay"], Hint = "Automatic: the shade the mod picked for Catun. None: no shade.", SubGroup = "Shade of each town", VisibleWhen = nameof(TownRowsShown))]
    public string ShadeCatun { get; set; } = "Automatic";

    [Setting("Shade of Shark", Options = ["Automatic", "None", "Sand", "Slate", "Moss", "Rust", "Ochre", "Lilac", "Teal", "Ash", "Rose", "Olive", "Ice", "Clay"], Hint = "Automatic: the shade the mod picked for Shark. None: no shade.", SubGroup = "Shade of each town", VisibleWhen = nameof(TownRowsShown))]
    public string ShadeShark { get; set; } = "Automatic";

    [Setting("Shade of Stack", Options = ["Automatic", "None", "Sand", "Slate", "Moss", "Rust", "Ochre", "Lilac", "Teal", "Ash", "Rose", "Olive", "Ice", "Clay"], Hint = "Automatic: the shade the mod picked for Stack. None: no shade.", SubGroup = "Shade of each town", VisibleWhen = nameof(TownRowsShown))]
    public string ShadeStack { get; set; } = "Automatic";

    [Setting("Shade of Black Scratch", Options = ["Automatic", "None", "Sand", "Slate", "Moss", "Rust", "Ochre", "Lilac", "Teal", "Ash", "Rose", "Olive", "Ice", "Clay"], Hint = "Automatic: the shade the mod picked for Black Scratch. None: no shade.", SubGroup = "Shade of each town", VisibleWhen = nameof(TownRowsShown))]
    public string ShadeBlackScratch { get; set; } = "Automatic";

    [Setting("Shade of Flats Lagoon", Options = ["Automatic", "None", "Sand", "Slate", "Moss", "Rust", "Ochre", "Lilac", "Teal", "Ash", "Rose", "Olive", "Ice", "Clay"], Hint = "Automatic: the shade the mod picked for Flats Lagoon. None: no shade.", SubGroup = "Shade of each town", VisibleWhen = nameof(TownRowsShown))]
    public string ShadeFlatsLagoon { get; set; } = "Automatic";

    [Setting("Shade of Black Desert City", Options = ["Automatic", "None", "Sand", "Slate", "Moss", "Rust", "Ochre", "Lilac", "Teal", "Ash", "Rose", "Olive", "Ice", "Clay"], Hint = "Automatic: the shade the mod picked for Black Desert City. None: no shade.", SubGroup = "Shade of each town", VisibleWhen = nameof(TownRowsShown))]
    public string ShadeBlackDesertCity { get; set; } = "Automatic";

    [Setting("Shade of Mongrel", Options = ["Automatic", "None", "Sand", "Slate", "Moss", "Rust", "Ochre", "Lilac", "Teal", "Ash", "Rose", "Olive", "Ice", "Clay"], Hint = "Automatic: the shade the mod picked for Mongrel. None: no shade.", SubGroup = "Shade of each town", VisibleWhen = nameof(TownRowsShown))]
    public string ShadeMongrel { get; set; } = "Automatic";

    [Setting("Shade of Brink", Options = ["Automatic", "None", "Sand", "Slate", "Moss", "Rust", "Ochre", "Lilac", "Teal", "Ash", "Rose", "Olive", "Ice", "Clay"], Hint = "Automatic: the shade the mod picked for Brink. None: no shade.", SubGroup = "Shade of each town", VisibleWhen = nameof(TownRowsShown))]
    public string ShadeBrink { get; set; } = "Automatic";

    [Setting("Shade of Squin", Options = ["Automatic", "None", "Sand", "Slate", "Moss", "Rust", "Ochre", "Lilac", "Teal", "Ash", "Rose", "Olive", "Ice", "Clay"], Hint = "Automatic: the shade the mod picked for Squin. None: no shade.", SubGroup = "Shade of each town", VisibleWhen = nameof(TownRowsShown))]
    public string ShadeSquin { get; set; } = "Automatic";

    [Setting("Shade of World's End", Options = ["Automatic", "None", "Sand", "Slate", "Moss", "Rust", "Ochre", "Lilac", "Teal", "Ash", "Rose", "Olive", "Ice", "Clay"], Hint = "Automatic: the shade the mod picked for World's End. None: no shade.", SubGroup = "Shade of each town", VisibleWhen = nameof(TownRowsShown))]
    public string ShadeWorldsEnd { get; set; } = "Automatic";

    [Setting("Shade of Fish Isle", Options = ["Automatic", "None", "Sand", "Slate", "Moss", "Rust", "Ochre", "Lilac", "Teal", "Ash", "Rose", "Olive", "Ice", "Clay"], Hint = "Automatic: the shade the mod picked for Fish Isle. None: no shade.", SubGroup = "Shade of each town", VisibleWhen = nameof(TownRowsShown))]
    public string ShadeFishIsle { get; set; } = "Automatic";

    /// <summary>Shown while the shades are on (the strength and the follow choice hide otherwise).</summary>
    public bool ShadeRowsShown => Shades;

    /// <summary>Shown while each town keeps a shade of its own (shades on, following the town).</summary>
    public bool TownRowsShown => Shades && !string.Equals(ShadesFollow, FollowFaction, StringComparison.OrdinalIgnoreCase);

    /// <summary>Shown while new gates are repaired (the game's own gates can then be added).</summary>
    public bool GameGateRowShown => RepairGates;

    /// <summary>Shown while anything is rebuilt (walls or gates).</summary>
    public bool RebuildRowShown => BreakableWalls || RepairGates;

    /// <summary>The palette's shades by option name (the same values as gen/palette.py).</summary>
    internal static readonly Dictionary<string, string> Palette = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Sand"] = "#e5d2b4",
        ["Slate"] = "#b4c3e1",
        ["Moss"] = "#bed7ab",
        ["Rust"] = "#e1b9ab",
        ["Ochre"] = "#e1d7ab",
        ["Lilac"] = "#d2b9dc",
        ["Teal"] = "#afd7d7",
        ["Ash"] = "#c3c3c8",
        ["Rose"] = "#e1beca",
        ["Olive"] = "#cdd2ab",
        ["Ice"] = "#c3dce5",
        ["Clay"] = "#dcc3ab"
    };

    /// <summary>The palette's names in its order (faction shades pick from it).</summary>
    internal static readonly string[] PaletteOrder = ["Sand", "Slate", "Moss", "Rust", "Ochre", "Lilac", "Teal", "Ash", "Rose", "Olive", "Ice", "Clay"];

    /// <summary>The per-town rows by town name.</summary>
    internal static readonly Dictionary<string, Func<TownWallsSettings, string>> TownShade = new(StringComparer.Ordinal)
    {
        ["Heft"] = s => s.ShadeHeft,
        ["Drifter's Last"] = s => s.ShadeDriftersLast,
        ["The Hub"] = s => s.ShadeTheHub,
        ["Bark"] = s => s.ShadeBark,
        ["Heng"] = s => s.ShadeHeng,
        ["Admag"] = s => s.ShadeAdmag,
        ["Sho-Battai"] = s => s.ShadeShoBattai,
        ["Mourn"] = s => s.ShadeMourn,
        ["Blister Hill"] = s => s.ShadeBlisterHill,
        ["Clownsteady"] = s => s.ShadeClownsteady,
        ["Bad Teeth"] = s => s.ShadeBadTeeth,
        ["Stoat"] = s => s.ShadeStoat,
        ["Catun"] = s => s.ShadeCatun,
        ["Shark"] = s => s.ShadeShark,
        ["Stack"] = s => s.ShadeStack,
        ["Black Scratch"] = s => s.ShadeBlackScratch,
        ["Flats Lagoon"] = s => s.ShadeFlatsLagoon,
        ["Black Desert City"] = s => s.ShadeBlackDesertCity,
        ["Mongrel"] = s => s.ShadeMongrel,
        ["Brink"] = s => s.ShadeBrink,
        ["Squin"] = s => s.ShadeSquin,
        ["World's End"] = s => s.ShadeWorldsEnd,
        ["Fish Isle"] = s => s.ShadeFishIsle
    };

    /// <summary>The per-town properties in page order.</summary>
    internal static readonly string[] TownRows = [nameof(TownWallsSettings.ShadeHeft), nameof(TownWallsSettings.ShadeDriftersLast), nameof(TownWallsSettings.ShadeTheHub), nameof(TownWallsSettings.ShadeBark), nameof(TownWallsSettings.ShadeHeng), nameof(TownWallsSettings.ShadeAdmag), nameof(TownWallsSettings.ShadeShoBattai), nameof(TownWallsSettings.ShadeMourn), nameof(TownWallsSettings.ShadeBlisterHill), nameof(TownWallsSettings.ShadeClownsteady), nameof(TownWallsSettings.ShadeBadTeeth), nameof(TownWallsSettings.ShadeStoat), nameof(TownWallsSettings.ShadeCatun), nameof(TownWallsSettings.ShadeShark), nameof(TownWallsSettings.ShadeStack), nameof(TownWallsSettings.ShadeBlackScratch), nameof(TownWallsSettings.ShadeFlatsLagoon), nameof(TownWallsSettings.ShadeBlackDesertCity), nameof(TownWallsSettings.ShadeMongrel), nameof(TownWallsSettings.ShadeBrink), nameof(TownWallsSettings.ShadeSquin), nameof(TownWallsSettings.ShadeWorldsEnd), nameof(TownWallsSettings.ShadeFishIsle)];

    internal Options ToOptions()
    {
        var picked = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (town, get) in TownShade) picked[town] = get(this);
        string night = GatesAtNight.Equals(NightOpen, StringComparison.OrdinalIgnoreCase) ? NightOpen
            : GatesAtNight.Equals(NightShut, StringComparison.OrdinalIgnoreCase) ? NightShut : NightLikeTown;
        return new Options
        {
            Shades = Shades,
            Strength = double.IsFinite(Strength) ? Math.Clamp(Strength, 0, 2) : 1,
            FollowFaction = string.Equals(ShadesFollow, FollowFaction, StringComparison.OrdinalIgnoreCase),
            BurntRuins = BurntRuins,
            FactionBanners = FactionBanners,
            Night = night,
            RaidLockdown = RaidLockdown,
            GateLabels = GateLabels,
            RepairGates = RepairGates,
            RepairGameGates = RepairGameGates,
            BreakableWalls = BreakableWalls,
            RebuildDays = double.IsFinite(RebuildDays) ? Math.Clamp(RebuildDays, 0.5, 10) : 2,
            TownChoice = picked,
        };
    }
}

/// <summary>The settings as the mod reads them: one immutable object, replaced whole when a setting changes.</summary>
internal sealed record Options
{
    internal static volatile Options Current = new();

    public bool Shades { get; init; } = true;
    public double Strength { get; init; } = 1.0;
    public bool FollowFaction { get; init; }
    public bool BurntRuins { get; init; } = true;
    public bool FactionBanners { get; init; } = true;
    public string Night { get; init; } = TownWallsSettings.NightLikeTown;
    public bool RaidLockdown { get; init; }
    public bool GateLabels { get; init; } = true;
    public bool RepairGates { get; init; } = true;
    public bool RepairGameGates { get; init; }
    public bool BreakableWalls { get; init; } = true;
    public double RebuildDays { get; init; } = 2.0;
    /// <summary>Town -> "Automatic", "None" or a palette name.</summary>
    public IReadOnlyDictionary<string, string> TownChoice { get; init; } = new Dictionary<string, string>();

    /// <summary>The shade a town's walls take by the per-town rows ("#rrggbb"), or null for none.</summary>
    internal string? ShadeOf(string town, string automatic)
    {
        if (!Shades) return null;
        string choice = TownChoice.TryGetValue(town, out var c) ? c : "Automatic";
        if (choice.Equals("None", StringComparison.OrdinalIgnoreCase)) return null;
        if (choice.Equals("Automatic", StringComparison.OrdinalIgnoreCase)) return automatic;
        return TownWallsSettings.Palette.TryGetValue(choice, out var hex) ? hex : automatic;
    }

    internal string Describe() =>
        $"shades {(Shades ? $"on, strength {Strength:0.##}, by {(FollowFaction ? "ruling faction" : "town")}" : "off")}, burnt ruins {(BurntRuins ? "on" : "off")}, "
        + $"new gates at night: {Night.ToLowerInvariant()}, raid lockdown {(RaidLockdown ? "on" : "off")}, gate labels {(GateLabels ? "on" : "off")}, "
        + $"gate repair {(RepairGates ? RepairGameGates ? "on (the game's gates too)" : "on" : "off")}, breakable walls {(BreakableWalls ? "on" : "off")}, "
        + $"rebuild after {RebuildDays:0.#} days"
        + (TownChoice.Count(kv => kv.Value != "Automatic") is var n and > 0 ? $", {n} towns set by hand" : "");
}
