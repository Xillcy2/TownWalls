using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Ui;

namespace TownWalls;

/// <summary>
/// Gate labels: while the highlight key (Alt) is held, each loaded new gate within 250 m of the camera's focus gets a label over it, "Heng north gate:
/// open", in the game's own label look (the plate and font of the ground-item labels). A postfix on <c>GroundItemPicks.AddItemLabels</c> (the part of
/// the player interface that draws those labels each frame), so the labels come and go with the game's. Labels keep clear of the game's and of each
/// other; they are not hidden behind buildings, since finding the way in is their point. Read from <see cref="GateKeeper.Views"/> (published by the
/// simulation), so nothing here touches the world.
/// </summary>
internal static class GateLabels
{
    const string PicksType = "Meitou.Game.Ui.GroundItemPicks", InterfaceType = "Meitou.Game.PlayerInterface";
    const string Font = "Kenshi_StandardFont_Medium";
    const float Range = 2500, Above = 75;

    static FieldInfo? s_focus, s_player, s_painter, s_height;
    static PropertyInfo? s_pixels;
    static MethodInfo? s_project;
    static string? s_missing;

    internal static MethodBase? Target()
    {
        var picks = AccessTools.TypeByName(PicksType);
        var ui = AccessTools.TypeByName(InterfaceType);
        if (picks is null || ui is null)
        {
            s_missing = picks is null ? PicksType : InterfaceType;
            return null;
        }

        s_focus = AccessTools.Field(picks, "HighlightFocus");
        s_player = picks.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).FirstOrDefault(f => f.FieldType == ui);
        s_painter = AccessTools.Field(ui, "UiPainter");
        s_height = AccessTools.Field(ui, "Height");
        s_pixels = AccessTools.Property(ui, "StandardPixels");
        s_project = AccessTools.Method(ui, "Project", [typeof(Vector3)]);
        s_missing = s_focus?.FieldType != typeof(Vector3?) ? PicksType + ".HighlightFocus (Vector3?)"
            : s_player is null ? PicksType + " (its PlayerInterface)"
            : s_project?.ReturnType != typeof(Vector2?) ? InterfaceType + ".Project(Vector3) (Vector2?)"
            : s_height?.FieldType != typeof(int) ? InterfaceType + ".Height (int)"
            : s_painter?.FieldType != typeof(UiPainter) ? InterfaceType + ".UiPainter"
            : s_pixels?.PropertyType != typeof(float) ? InterfaceType + ".StandardPixels (float)"
            : null;
        return AccessTools.Method(picks, "AddItemLabels", [typeof(List<UiControl>)]);
    }

    internal static string? Missing() => s_missing;

    /// <summary>The plate and text colour of a gate's state.</summary>
    internal static string Colour(string state) => state switch
    {
        "open" or "opening" => "0.66 0.78 0.5",
        "closing" => "0.86 0.78 0.42",
        "shut" => "0.86 0.78 0.42",
        "locked" => "0.92 0.5 0.36",
        _ => "0.72 0.72 0.72",
    };

    /// <summary>The label's words: "Heng north gate: locked (raid)".</summary>
    internal static string Text(GateView v) => $"{v.Town} {v.Name}: {v.State}{(v.Why.Length > 0 ? $" ({v.Why})" : "")}";

    public static void Postfix(object __instance, List<UiControl> controls)
    {
        try
        {
            if (!Options.Current.GateLabels || s_focus?.GetValue(__instance) is not Vector3 focus) return;
            var views = GateKeeper.Views;
            if (views.Count == 0 || s_player?.GetValue(__instance) is not { } ui) return;
            var painter = s_painter?.GetValue(ui) as UiPainter;
            int height = s_height?.GetValue(ui) is int h ? h : 1080;
            float pixels = s_pixels?.GetValue(ui) is float px ? px : 0;
            float scale = height / 1080f, lineHeight = height * 0.0259259f, em = 20 * 50f / 72f * scale;

            var near = new List<(GateView View, Vector2 At, float Distance)>();
            foreach (var v in views)
            {
                float d = Vector2.Distance(new(v.Position.X, v.Position.Z), new(focus.X, focus.Z));
                if (d > Range) continue;
                if (s_project!.Invoke(ui, [v.Position + new Vector3(0, Above, 0)]) is not Vector2 at) continue;
                near.Add((v, at, d));
            }
            if (near.Count == 0) return;
            near.Sort((a, b) => a.Distance.CompareTo(b.Distance));

            var taken = controls.Where(c => c.Name.StartsWith("itemlabel-", StringComparison.Ordinal) && !c.Name.StartsWith("itemlabel-text-", StringComparison.Ordinal))
                .Select(c => c.Bounds).ToList();
            var ours = new List<(UiRect Rect, string Text, string Colour)>();
            foreach (var (v, at, _) in near)
            {
                string text = Text(v);
                if (Options.Current.RaidLockdown
                    && Towns.GateByKey.TryGetValue(v.Key, out var gate)
                    && GateKeeper.Walled.TryGetValue(gate.Table, out var walled)
                    && walled == false)
                    text += " · perimeter open";
                // measured as the game measures its own item labels (GroundItemPicks.LabelTextWidth): the label's font, the HUD's minimum text size
                float width = (painter?.MeasureText(Font, text, height, 0, pixels, 1f).Width ?? text.Length * em * 0.5f) + em;
                var rect = new UiRect(at.X - width / 2, at.Y - lineHeight, width, lineHeight);
                for (bool moved = true; moved;)
                {
                    moved = false;
                    foreach (var other in taken.Concat(ours.Select(o => o.Rect)))
                    {
                        if (rect.Intersect(other) is { Width: > 0, Height: > 0 })
                        {
                            rect = rect with { Y = other.Y - lineHeight - 1 };
                            moved = true;
                        }
                    }
                }
                ours.Add((rect, text, Colour(v.State)));
            }

            // Far to near, so the nearer labels lie on top.
            for (int i = ours.Count - 1; i >= 0; i--)
            {
                var (rect, text, colour) = ours[i];
                controls.Add(new UiControl($"townwalls-gate-{i}", "Widget", rect, "", "", "Kenshi_GenericTextBoxFlatSmallSkin", true,
                    new Dictionary<string, string> { ["Colour"] = colour }, Vector4.Zero, Pickable: false));
                controls.Add(new UiControl($"townwalls-gate-text-{i}", "TextBox", rect, text, "", "", true,
                    new Dictionary<string, string> { ["FontName"] = Font, ["TextAlign"] = "Center", ["TextColour"] = colour },
                    Vector4.Zero, Pickable: false, TextScale: 1));
            }
        }
        catch
        {
            // never break the frame
        }
    }
}
