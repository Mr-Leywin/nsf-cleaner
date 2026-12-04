using NsfCleaner.Core.Config;

namespace NsfCleaner.UI.Services;

/// <summary>
/// The settings in effect for this session. Loaded once; every change is saved at once
/// (atomically, by <see cref="SettingsStore"/>) and announced through <see cref="Changed"/>, or through
/// <see cref="AppearanceChanged"/> alone when only the look of the app changed.
/// </summary>
public sealed class SettingsService
{
    private readonly SettingsStore _store;
    private readonly Lock _gate = new();

    public SettingsService(SettingsStore store)
    {
        _store = store;
        LoadResult = store.Load();
        Current = LoadResult.Settings;
    }

    /// <summary>What loading found (issues, a reset corrupt file).</summary>
    public SettingsLoadResult LoadResult { get; }

    public AppSettings Current { get; private set; }

    /// <summary>Raised after every change except one that touched nothing but the appearance (theme changes must not make the
    /// results list re-check every item against the exclusions).</summary>
    public event EventHandler? Changed;

    /// <summary>Raised when the theme or the custom colors changed.</summary>
    public event EventHandler? AppearanceChanged;

    /// <summary>Applies a change, saves it and returns the settings now in effect.</summary>
    public AppSettings Update(Func<AppSettings, AppSettings> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        AppSettings previous, now;
        lock (_gate)
        {
            previous = Current;
            var (normalized, _) = SettingsValidator.Normalize(change(Current));
            _store.Save(normalized);
            Current = now = normalized;
        }

        var appearance = !SettingsStore.SameAppearance(previous, now);
        var other = !SettingsStore.SameExceptAppearance(previous, now);
        if (appearance)
        {
            AppearanceChanged?.Invoke(this, EventArgs.Empty);
        }

        if (other || !appearance)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return now;
    }
}
