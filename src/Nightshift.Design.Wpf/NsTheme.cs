namespace Nightshift.Design.Wpf;

/// <summary>One theme: resource-key/value pairs for colors and brushes (values are #AARRGGBB).</summary>
public sealed record NsTheme(string Id, string Name, string Mode, string[] ColorPairs, string[] BrushPairs)
{
    public bool IsDark => Mode == "dark";

    /// <summary>One of the 36 colors by its token name ("--primary"), for previews.</summary>
    public System.Windows.Media.Color Color(string tokenName)
    {
        var key = "Ns.Color." + (NsTokenCatalog.Find(tokenName)?.Key ?? throw new System.ArgumentException($"Unknown token '{tokenName}'.", nameof(tokenName)));
        for (var i = 0; i + 1 < ColorPairs.Length; i += 2)
            if (ColorPairs[i] == key) return NsColor.ToColor(NsColor.FromHex8(ColorPairs[i + 1]));
        throw new System.InvalidOperationException($"Theme '{Id}' has no {key}.");
    }

    /// <summary>The theme's display name (so it can be shown in a ComboBox as it is).</summary>
    public override string ToString() => Name;
}

/// <summary>A light and a dark theme of the same family, for following the OS setting.</summary>
public sealed record NsThemePair(string Id, string Name, string LightId, string DarkId);
