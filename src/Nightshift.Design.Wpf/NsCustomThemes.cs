using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nightshift.Design.Wpf;

/// <summary>One themable color: its CSS-style name, the XAML key part, a label and a description for editors.</summary>
public sealed record NsTokenInfo(string Name, string Key, string Label, string Description, string? PairWith);

public sealed record NsTokenGroup(string Id, string Title, NsTokenInfo[] Tokens);

public static partial class NsTokenCatalog
{
    public static IEnumerable<NsTokenInfo> All => Groups.SelectMany(g => g.Tokens);

    public static NsTokenInfo? Find(string name) => All.FirstOrDefault(t => t.Name == name);
}

/// <summary>One WCAG AA check (4.5:1) of a text color against the surface it sits on.</summary>
public sealed record NsAuditResult(string Label, string Foreground, string Background, double Ratio, bool Ok);

/// <summary>
/// Custom themes: 36 color tokens (the shadcn variables), turned into a full <see cref="NsTheme"/>.
/// This is the C# counterpart of <c>xamlMaps()</c> in src/desktop.js, kept identical on purpose.
/// </summary>
public static partial class NsThemes
{
    /// <summary>The 36 tokens of a theme as normalized "#rrggbb" / "#rrggbbaa" strings, keyed by name ("--primary").</summary>
    public static Dictionary<string, string> TokensOf(NsTheme theme)
    {
        var colors = new Dictionary<string, string>();
        for (var i = 0; i + 1 < theme.ColorPairs.Length; i += 2) colors[theme.ColorPairs[i]] = theme.ColorPairs[i + 1];
        var result = new Dictionary<string, string>();
        foreach (var t in NsTokenCatalog.All) result[t.Name] = NsColor.FromHex8(colors["Ns.Color." + t.Key]);
        return result;
    }

    /// <summary>Builds a theme from the 36 tokens. Every token must be present and a valid color.</summary>
    public static NsTheme FromTokens(string id, string name, string mode, IReadOnlyDictionary<string, string> tokens)
    {
        var t = new Dictionary<string, string>();
        foreach (var info in NsTokenCatalog.All)
        {
            if (!tokens.TryGetValue(info.Name, out var raw) || NsColor.Normalize(raw) is not { } normalized)
                throw new ArgumentException($"Token {info.Name} is missing or not a color.", nameof(tokens));
            t[info.Name] = normalized;
        }

        var dark = mode == "dark";
        string bg = t["--background"], fg = t["--foreground"];
        var colors = new List<string>();
        var brushes = new List<string>();
        void Both(string k, string hex8) { colors.Add("Color." + k); colors.Add(hex8); brushes.Add("Brush." + k); brushes.Add(hex8); }
        void Brush(string k, string hex8) { brushes.Add(k); brushes.Add(hex8); }
        string H(string c) => NsColor.Hex8(c);
        string A(string c, double a) => NsColor.WithAlpha(c, a);

        foreach (var info in NsTokenCatalog.All)
        {
            colors.Add("Ns.Color." + info.Key); colors.Add(H(t[info.Name]));
            brushes.Add("Ns.Brush." + info.Key); brushes.Add(H(t[info.Name]));
        }

        // NSF Cleaner's existing names.
        var solid = new (string, string)[]
        {
            ("Background", bg), ("Surface", t["--card"]), ("SurfaceRaised", t["--popover"]), ("SurfaceHover", t["--accent"]),
            ("SurfacePressed", NsColor.Mix(t["--accent"], fg, 0.1)), ("Border", NsColor.Flatten(t["--border"], bg)), ("BorderStrong", NsColor.Flatten(t["--input"], bg)),
            ("TextPrimary", fg), ("TextSecondary", t["--muted-foreground"]), ("TextMuted", NsColor.Mix(t["--muted-foreground"], bg, 0.4)),
            ("Accent", t["--primary"]), ("PrimaryHover", NsColor.Mix(t["--primary"], bg, 0.2)), ("PrimaryPressed", NsColor.Mix(t["--primary"], bg, 0.35)),
            ("DangerHover", NsColor.Mix(t["--destructive"], fg, 0.15)),
            ("Risk.Safe", t["--success"]), ("Risk.Regenerable", t["--primary"]), ("Risk.Review", t["--warning"]), ("Risk.Protected", t["--destructive"]),
            ("ScrollThumb", NsColor.Mix(bg, fg, 0.18)), ("ScrollThumbHover", NsColor.Mix(bg, fg, 0.32)), ("Locked", t["--chart-4"]),
        };
        foreach (var (k, v) in solid) Both(k, H(v));
        Brush("Brush.Danger", H(t["--destructive"]));

        // Brushes the shadcn-style control templates need.
        void Ns(string k, string hex8) => Brush("Ns.Brush." + k, hex8);
        Ns("RingSoft", A(t["--ring"], 0.5));
        Ns("PrimaryHover", A(t["--primary"], 0.8));
        Ns("SecondaryHover", A(t["--secondary"], 0.8));
        Ns("DestructiveSoft", A(t["--destructive"], dark ? 0.2 : 0.1));
        Ns("DestructiveSoftHover", A(t["--destructive"], dark ? 0.3 : 0.2));
        Ns("InputFill", dark ? A(t["--input"], 0.3) : "#00000000");
        Ns("MutedHover", A(t["--muted"], 0.6));
        Ns("SelectedFill", dark ? A(t["--input"], 0.35) : H(t["--background"]));
        Ns("Scrim", "#C8000000");
        Ns("Shadow", "#66000000");
        foreach (var (k, v) in new[] { ("Safe", t["--success"]), ("Regenerable", t["--primary"]), ("Review", t["--warning"]), ("Protected", t["--destructive"]) })
            Brush($"Brush.Risk.{k}.Tint", A(v, 0.14));
        Brush("Brush.Locked.Tint", A(t["--chart-4"], 0.14));
        Brush("Brush.Accent.Tint", A(t["--primary"], 0.15));
        Brush("Brush.RowSelected", H(t["--accent"]));
        Brush("Brush.Backdrop", "#C8000000");
        foreach (var (k, v) in new[] { ("Info", t["--primary"]), ("Success", t["--success"]), ("Warning", t["--warning"]), ("Danger", t["--destructive"]) })
        {
            Brush($"Brush.Tone.{k}", H(v));
            Brush($"Brush.Tone.{k}.Tint", A(v, 0.14));
        }

        return new NsTheme(id, name, mode, colors.ToArray(), brushes.ToArray());
    }

    /// <summary>WCAG AA (4.5:1) checks for every text color against the surface it sits on. Same pairs as the web editor.</summary>
    public static IReadOnlyList<NsAuditResult> Audit(IReadOnlyDictionary<string, string> tokens)
    {
        var results = new List<NsAuditResult>();
        var bgOf = tokens["--background"];
        foreach (var t in NsTokenCatalog.All)
        {
            if (t.PairWith is null || !tokens.TryGetValue(t.Name, out var fgToken) || !tokens.TryGetValue(t.PairWith, out var bgToken)) continue;
            var bg = NsColor.Flatten(bgToken, bgOf);
            var fg = NsColor.Flatten(fgToken, bg);
            var ratio = NsColor.Contrast(fg, bg);
            results.Add(new NsAuditResult($"{t.Label} / {NsTokenCatalog.Find(t.PairWith)?.Label ?? t.PairWith}", t.Name, t.PairWith, ratio, ratio >= 4.5));
        }

        foreach (var (fgName, bgName, label) in new[] { ("--muted-foreground", "--card", "İkincil metin / Kart"), ("--muted-foreground", "--muted", "İkincil metin / Soluk yüzey") })
        {
            if (!tokens.TryGetValue(fgName, out var fgToken) || !tokens.TryGetValue(bgName, out var bgToken)) continue;
            var surface = NsColor.Flatten(bgToken, bgOf);
            var ratio = NsColor.Contrast(NsColor.Flatten(fgToken, surface), surface);
            results.Add(new NsAuditResult(label, fgName, bgName, ratio, ratio >= 4.5));
        }

        return results;
    }

    /// <summary>The web editor's JSON: <c>{ "mode": "dark", "tokens": { "--primary": "#8b93fb", … } }</c>.</summary>
    public static string ToJson(string mode, IReadOnlyDictionary<string, string> tokens)
    {
        var obj = new JsonObject();
        foreach (var t in NsTokenCatalog.All) if (tokens.TryGetValue(t.Name, out var v)) obj[t.Name] = v;
        return new JsonObject { ["mode"] = mode, ["tokens"] = obj }.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    /// <summary>
    /// Reads that JSON. Colors may be in any notation the editor accepts; tokens that are missing or invalid are taken from
    /// <paramref name="fallback"/>. Returns false when the text is not a theme at all.
    /// </summary>
    public static bool TryParseJson(string json, IReadOnlyDictionary<string, string> fallback, out string mode, out Dictionary<string, string> tokens)
    {
        mode = "dark"; tokens = new Dictionary<string, string>(fallback);
        try
        {
            if (JsonNode.Parse(json) is not JsonObject root || root["tokens"] is not JsonObject given) return false;
            var any = false;
            foreach (var t in NsTokenCatalog.All)
            {
                if (given[t.Name] is JsonValue v && v.TryGetValue<string>(out var text) && NsColor.Normalize(text) is { } c) { tokens[t.Name] = c; any = true; }
            }

            if (!any) return false;
            if (root["mode"] is JsonValue m && m.TryGetValue<string>(out var ms) && ms is "light" or "dark") mode = ms;
            return true;
        }
        catch (JsonException) { return false; }
    }
}
