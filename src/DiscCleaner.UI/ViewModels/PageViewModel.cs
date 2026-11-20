using CommunityToolkit.Mvvm.ComponentModel;

namespace DiscCleaner.UI.ViewModels;

/// <summary>Base class for every page reachable from the sidebar.</summary>
public abstract class PageViewModel : ObservableObject
{
    /// <summary>Shown in the sidebar and as the page heading.</summary>
    public abstract string Title { get; }

    /// <summary>One-sentence summary under the page heading.</summary>
    public abstract string Description { get; }

    /// <summary>Glyph from Segoe Fluent Icons (Windows 11) / Segoe MDL2 Assets (Windows 10).</summary>
    public abstract string IconGlyph { get; }

    /// <summary>Temporary note while a page is still being built; <c>null</c> once it is complete.</summary>
    public virtual string? UnderConstructionNote => null;
}
