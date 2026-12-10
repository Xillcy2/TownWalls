using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Meitou.Data.World;

namespace TownWalls;

/// <summary>
/// The shade of a town's walls. A prefix on <c>WorldObjectRenderer.Emit</c> (each drawn object, each frame) sets the object's tint when it is an
/// outside part of a wall placement in the wall table. The tint is the renderer's own per-object multiplier (<c>ObjectStreamer.Instance.Tint</c>,
/// the one Town Colours and farm plants use), packed as <c>WorldObjectRenderer.PackTint</c> packs it; the object shader multiplies the albedo by
/// it, so lighting, shadows and detail stay. Placements not in the table are never touched (Town Colours' colours stay where it sets them).
/// </summary>
/// <remarks>
/// The tint is a field of the drawn instance and stays until something writes it again. So the shade this prefix wrote is remembered per instance,
/// and when a town's shade goes (switched off, None, strength 0) the prefix puts 0 back, but only where the instance still holds the value it wrote
/// (0.1.0 left the old shade on every wall already drawn until its zone streamed out). Shadow passes do not read the tint and are skipped.
/// </remarks>
internal static class Tint
{
    static AccessTools.FieldRef<object, PlacedMesh>? s_placed;
    static AccessTools.FieldRef<object, float>? s_tint;
    static AccessTools.FieldRef<object, bool>? s_depthPass;
    static string? s_missing;

    /// <summary>The wall table (null: not loaded).</summary>
    internal static volatile WallTable? Table;

    /// <summary>The packed tint per town (index as in the table; 0 = none); replaced whole when the settings or the towns change.</summary>
    static volatile float[] s_packed = [];

    /// <summary>The tint this prefix last wrote on an instance.</summary>
    static readonly ConditionalWeakTable<object, StrongBox<float>> s_written = new();

    static long s_shaded, s_cleared;

    /// <summary>How many distinct wall pieces have been shaded, and how many had their shade taken off again.</summary>
    internal static (long Shaded, long Cleared) Counts => (Interlocked.Read(ref s_shaded), Interlocked.Read(ref s_cleared));

    /// <summary>The soot a ruined town's walls are darkened by (albedo multiplier).</summary>
    internal static readonly Vector3 Soot = new(0.64f, 0.6f, 0.56f);

    static readonly Lock s_apply = new();

    internal static MethodBase? Target()
    {
        var renderer = typeof(Meitou.Game.Rendering.Objects.WorldObjectRenderer);   // typeof: the check program has MeitouClient loaded only when named
        var instance = renderer.Assembly.GetType("Meitou.Game.Rendering.Objects.ObjectStreamer+Instance");
        if (instance is null)
        {
            s_missing = "Meitou.Game.Rendering.Objects.WorldObjectRenderer / ObjectStreamer.Instance";
            return null;
        }

        var emit = renderer.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic)
            .FirstOrDefault(m => m.Name == "Emit" && m.GetParameters() is { Length: 5 } p && p[0].ParameterType == instance && p[0].Name == "inst");
        var placed = AccessTools.Field(instance, "Placed");
        var tint = AccessTools.Field(instance, "Tint");
        if (placed?.FieldType != typeof(PlacedMesh) || tint?.FieldType != typeof(float))
        {
            s_missing = "ObjectStreamer.Instance.Placed (PlacedMesh) / Tint (float)";
            return null;
        }

        if (AccessTools.Field(renderer, "_depthPass")?.FieldType != typeof(bool))
        {
            s_missing = "WorldObjectRenderer._depthPass (bool)";
            return null;
        }

        s_placed = AccessTools.FieldRefAccess<PlacedMesh>(instance, "Placed");
        s_tint = AccessTools.FieldRefAccess<float>(instance, "Tint");
        s_depthPass = AccessTools.FieldRefAccess<bool>(renderer, "_depthPass");
        s_missing = emit is null ? "WorldObjectRenderer.Emit(Instance inst, GpuObjectMesh, float, float, float)" : null;
        return emit;
    }

    internal static string? Missing() => s_missing;

    /// <summary>
    /// The packed tints from the settings and the towns' state: each town's shade (its own, or its ruling faction's) mixed with white by the strength
    /// (beyond 1 the shade grows), darkened by soot when the town lies in ruins.
    /// </summary>
    internal static void Apply(Options o)
    {
        lock (s_apply)
        {
            if (Table is not { } table)
            {
                s_packed = [];
                return;
            }

            var states = TownStates.Current;
            var next = new float[table.Towns.Count];
            float k = (float)o.Strength;
            for (int i = 0; i < next.Length; i++)
            {
                var colour = ColourOf(o, table.Towns[i], states, i, k);
                next[i] = colour is { } c ? Pack(c) : 0;
            }
            s_packed = next;
        }
    }

    /// <summary>One town's albedo multiplier, or null for none.</summary>
    internal static Vector3? ColourOf(Options o, WallTable.Town town, TownStates? states, int index, float k)
    {
        string? hex = null;
        if (o.Shades && k > 0)
        {
            hex = o.FollowFaction && states is not null && index < states.FactionShade.Length && states.FactionShade[index] is { } faction
                    && TownWallsSettings.Palette.TryGetValue(faction, out var fh)
                ? fh
                : o.FollowFaction ? null : o.ShadeOf(town.Name, town.Shade);
        }

        bool ruined = o.BurntRuins && states is not null && index < states.Ruined.Length && states.Ruined[index];
        if (hex is null && !ruined) return null;
        var c = hex is null ? Vector3.One : Vector3.One + (Rgb(hex) - Vector3.One) * k;
        if (ruined) c *= Soot;
        return c;
    }

    /// <summary>"#rrggbb" to multipliers: byte / 255 x 1.275 (the renderer's tint range; the palette writes 1.0 as c8).</summary>
    internal static Vector3 Rgb(string hex)
    {
        string h = hex.TrimStart('#');
        float C(int at) => Convert.ToInt32(h.Substring(at, 2), 16) / 255f * 1.275f;
        return new Vector3(C(0), C(2), C(4));
    }

    /// <summary>The renderer's tint packing: each channel in [0, 1.275] to 8 bits, r + 256 g + 65536 b, stored as -(packed + 1).</summary>
    internal static float Pack(Vector3 c)
    {
        static int Q(float v) => (int)MathF.Round(Math.Clamp(v / 1.275f, 0, 1) * 255);
        return -(Q(c.X) + 256 * Q(c.Y) + 65536 * Q(c.Z) + 1);
    }

    /// <summary>
    /// What an instance's tint becomes: <paramref name="want"/> when the town has a shade; else 0 when the instance still holds what this mod wrote
    /// (<paramref name="written"/>), else unchanged. Pure, so the check program tests it.
    /// </summary>
    internal static float Next(float current, float want, float? written) =>
        want != 0 ? want : written is { } w && current == w ? 0 : current;

    /// <summary>Before an object is drawn: the shade of its town on the outside parts of a wall placement in the table.</summary>
    public static void Prefix(object __instance, object inst)
    {
        try
        {
            if (Table is not { } table || s_placed is null || s_depthPass is null) return;
            if (s_depthPass(__instance)) return;
            var p = s_placed(inst);
            if (p.Kind != PlacedKind.BuildingPart || p.Interior || p.ParentPlacementId is not null) return;
            if (!table.TownOf.TryGetValue(p.PlacementId, out int town)) return;
            var packed = s_packed;
            float want = town < packed.Length ? packed[town] : 0;
            ref float tint = ref s_tint!(inst);
            bool had = s_written.TryGetValue(inst, out var box);
            float next = Next(tint, want, had ? box!.Value : null);
            if (next != tint) tint = next;
            if (want != 0)
            {
                if (!had)
                {
                    s_written.AddOrUpdate(inst, new StrongBox<float>(want));
                    Interlocked.Increment(ref s_shaded);
                }
                else box!.Value = want;
            }
            else if (had)
            {
                s_written.Remove(inst);
                Interlocked.Increment(ref s_cleared);
            }
        }
        catch
        {
            // never break the frame
        }
    }
}
