// SPDX-License-Identifier: GPL-2.0-only
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NekoDrop;

/// <summary>One button in a plugin's main-panel interactive bar (call set_bar).</summary>
public sealed record ModuleBarAction(string Id, string Label, bool Primary, bool Enabled);

/// <summary>
/// A compact interactive bar a third-party module shows in nekodrop's main panel
/// (permission "ui-bar", call set_bar). Drawn by nekodrop in the user's theme.
/// </summary>
public sealed record ModuleBar(bool Visible, string Text, string Tone, IReadOnlyList<ModuleBarAction> Actions)
{
    public const int MaxText = 80, MaxActions = 3, MaxLabel = 24;
    static readonly HashSet<string> Tones = ["neutral", "ok", "warn", "error"];
    static readonly Regex IdPattern = new(@"^[A-Za-z0-9_.-]{1,32}$", RegexOptions.CultureInvariant);

    public static ModuleBar Hidden { get; } = new(false, "", "neutral", []);

    public static ModuleBar Parse(JsonObject args)
    {
        bool visible = true;
        if (args["visible"] is { } visNode)
        {
            if (visNode is not JsonValue vv || !vv.TryGetValue(out visible))
                throw new FormatException("visible must be a boolean");
        }
        if (!visible) return Hidden;

        var text = ModuleUiText.Line(args["text"], "text", MaxText);
        var tone = ModuleUiText.Line(args["tone"], "tone", 16).ToLowerInvariant();
        if (tone.Length == 0) tone = "neutral";
        if (!Tones.Contains(tone))
            throw new FormatException("tone must be neutral, ok, warn or error");

        var actions = new List<ModuleBarAction>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (args["actions"] is { } given)
        {
            if (given is not JsonArray list || list.Count > MaxActions)
                throw new FormatException($"actions: at most {MaxActions} items");
            foreach (var item in list)
            {
                if (item is not JsonObject o) throw new FormatException("actions: each item must be an object");
                var id = ModuleUiText.Line(o["id"], "actions.id", 32);
                if (!IdPattern.IsMatch(id)) throw new FormatException($"actions.id \"{id}\" must be 1-32 of A-Za-z0-9_.-");
                if (!ids.Add(id)) throw new FormatException($"actions.id \"{id}\" twice");
                var label = ModuleUiText.Line(o["label"], "actions.label", MaxLabel);
                if (label.Length == 0) throw new FormatException($"actions[{id}]: label is missing");
                bool primary = ModuleUiText.Bool(o["primary"], "actions.primary", false);
                bool enabled = ModuleUiText.Bool(o["enabled"], "actions.enabled", true);
                actions.Add(new ModuleBarAction(id, label, primary, enabled));
            }
        }
        if (text.Length == 0 && actions.Count == 0) return Hidden;
        return new ModuleBar(true, text, tone, actions);
    }
}

/// <summary>One menu entry a module adds to nekodrop's tray menu or its own device menu (call set_menu).</summary>
public sealed record ModuleMenuItem(string Id, string Label, bool Checked, bool Enabled);

/// <summary>
/// Menu entries a third-party module registers with nekodrop (permission "ui-menu", call set_menu):
/// up to 3 items in the tray menu and up to 4 items in the right-click menu of its own devices.
/// </summary>
public sealed record ModuleMenu(IReadOnlyList<ModuleMenuItem> Tray, IReadOnlyList<ModuleMenuItem> Peer)
{
    public const int MaxTray = 3, MaxPeer = 4, MaxLabel = 32;
    static readonly Regex IdPattern = new(@"^[A-Za-z0-9_.-]{1,32}$", RegexOptions.CultureInvariant);

    public static ModuleMenu Empty { get; } = new([], []);

    public static ModuleMenu Parse(JsonObject args) =>
        new(ParseList(args["tray"], "tray", MaxTray), ParseList(args["peer"], "peer", MaxPeer));

    static List<ModuleMenuItem> ParseList(JsonNode? node, string name, int limit)
    {
        var list = new List<ModuleMenuItem>();
        if (node is null) return list;
        if (node is not JsonArray arr || arr.Count > limit)
            throw new FormatException($"{name}: at most {limit} items");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in arr)
        {
            if (item is not JsonObject o) throw new FormatException($"{name}: each item must be an object");
            var id = ModuleUiText.Line(o["id"], $"{name}.id", 32);
            if (!IdPattern.IsMatch(id)) throw new FormatException($"{name}.id \"{id}\" must be 1-32 of A-Za-z0-9_.-");
            if (!ids.Add(id)) throw new FormatException($"{name}.id \"{id}\" twice");
            var label = ModuleUiText.Line(o["label"], $"{name}.label", MaxLabel);
            if (label.Length == 0) throw new FormatException($"{name}[{id}]: label is missing");
            bool isChecked = ModuleUiText.Bool(o["checked"], $"{name}.checked", false);
            bool enabled = ModuleUiText.Bool(o["enabled"], $"{name}.enabled", true);
            list.Add(new ModuleMenuItem(id, label, isChecked, enabled));
        }
        return list;
    }
}

internal static class ModuleUiText
{
    public static string Line(JsonNode? node, string key, int max)
    {
        var raw = node switch
        {
            null => "",
            JsonValue v when v.TryGetValue<string>(out var s) => s,
            _ => throw new FormatException($"{key} must be text"),
        };
        raw = raw.Replace("\r\n", "\n").Replace('\n', ' ');
        var clean = string.Concat(raw.Where(c => !char.IsControl(c) &&
            c is not ((>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069')))).Trim();
        if (clean.Length <= max) return clean;
        return clean[..(char.IsHighSurrogate(clean[max - 1]) ? max - 1 : max)];
    }

    public static bool Bool(JsonNode? node, string key, bool fallback) => node switch
    {
        null => fallback,
        JsonValue v when v.TryGetValue<bool>(out var b) => b,
        _ => throw new FormatException($"{key} must be a boolean"),
    };
}
