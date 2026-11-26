using NsfCleaner.Core.Config;

namespace NsfCleaner.UI.Services;

/// <summary>
/// The settings in effect for this session. Loaded once; every change is saved at once
/// (atomically, by <see cref="SettingsStore"/>) and announced through <see cref="Changed"/>.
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

    public event EventHandler? Changed;

    /// <summary>Applies a change, saves it and returns the settings now in effect.</summary>
    public AppSettings Update(Func<AppSettings, AppSettings> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        lock (_gate)
        {
            var (normalized, _) = SettingsValidator.Normalize(change(Current));
            _store.Save(normalized);
            Current = normalized;
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return Current;
    }
}
