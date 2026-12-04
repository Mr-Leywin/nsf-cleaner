using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace NsfCleaner.Core.Config;

/// <param name="Settings">Settings ready to use (defaults when nothing usable was found).</param>
/// <param name="Issues">Entries that were repaired or dropped, for logging and an optional notice.</param>
/// <param name="CorruptFileBackupPath">Where an unreadable settings file was moved, if that happened.</param>
public sealed record SettingsLoadResult(AppSettings Settings, IReadOnlyList<string> Issues, string? CorruptFileBackupPath = null)
{
    public bool WasReset => CorruptFileBackupPath is not null;
}

/// <summary>
/// Reads and writes <see cref="AppSettings"/> as human-editable JSON. Loading never throws:
/// a corrupt file is kept as a timestamped backup and defaults are used. Saving is atomic.
/// </summary>
public sealed class SettingsStore
{
    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private static readonly UTF8Encoding Utf8WithoutBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly AppPaths _paths;
    private readonly ILogger<SettingsStore> _logger;
    private readonly Lock _gate = new();

    public SettingsStore(AppPaths paths, ILogger<SettingsStore> logger)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public SettingsLoadResult Load()
    {
        lock (_gate)
        {
            var file = _paths.SettingsFile;
            if (!File.Exists(file))
            {
                return new SettingsLoadResult(AppSettings.Default, []);
            }

            string json;
            try
            {
                json = File.ReadAllText(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Possibly transient (locked by an editor): use defaults but leave the file alone.
                _logger.LogWarning(ex, "Settings file could not be read; using defaults for this session");
                return new SettingsLoadResult(AppSettings.Default, ["settings file could not be read"]);
            }

            AppSettings? parsed;
            try
            {
                parsed = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            }
            catch (JsonException ex)
            {
                _logger.LogWarning(ex, "Settings file is corrupt");
                parsed = null;
            }

            if (parsed is null)
            {
                var backup = BackUpCorruptFile(file);
                return new SettingsLoadResult(AppSettings.Default, ["settings file was corrupt and has been reset"], backup ?? file);
            }

            var (settings, issues) = SettingsValidator.Normalize(parsed);
            foreach (var issue in issues)
            {
                _logger.LogWarning("Settings: {Issue}", issue);
            }

            return new SettingsLoadResult(settings, issues);
        }
    }

    /// <summary>Whether two settings hold the same values apart from the appearance (compared by content, not by reference).</summary>
    public static bool SameExceptAppearance(AppSettings a, AppSettings b) =>
        JsonSerializer.Serialize(a with { Appearance = new AppearanceSettings() }, JsonOptions) ==
        JsonSerializer.Serialize(b with { Appearance = new AppearanceSettings() }, JsonOptions);

    /// <summary>Whether two settings hold the same appearance.</summary>
    public static bool SameAppearance(AppSettings a, AppSettings b) =>
        JsonSerializer.Serialize(a.Appearance, JsonOptions) == JsonSerializer.Serialize(b.Appearance, JsonOptions);

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        lock (_gate)
        {
            var (normalized, _) = SettingsValidator.Normalize(settings);
            Directory.CreateDirectory(_paths.RootDirectory);

            var file = _paths.SettingsFile;
            var temporary = file + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(normalized, JsonOptions), Utf8WithoutBom);
            File.Move(temporary, file, overwrite: true); // atomic replace on the same volume
        }
    }

    private string? BackUpCorruptFile(string file)
    {
        var backup = Path.Join(
            Path.GetDirectoryName(file),
            $"settings.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        try
        {
            File.Move(file, backup, overwrite: true);
            _logger.LogWarning("Corrupt settings file moved to {Backup}", backup);
            return backup;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Corrupt settings file could not be backed up");
            return null;
        }
    }
}
