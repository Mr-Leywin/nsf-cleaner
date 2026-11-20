using DiscCleaner.Core.Paths;

namespace DiscCleaner.Core.Exclusions;

/// <summary>Validation and normalization of exclusion values (shared by settings loading and the UI).</summary>
public static class ExclusionRuleValidator
{
    private static readonly char[] InvalidExtensionCharacters =
        [.. Path.GetInvalidFileNameChars(), '*', '?', ' ', '\\', '/'];

    /// <summary>Accepts <c>psd</c>, <c>.psd</c>, <c>*.psd</c> or <c>.tar.gz</c>; returns e.g. <c>.psd</c> in lower case.</summary>
    public static bool TryNormalizeExtension(string? value, out string extension)
    {
        extension = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var candidate = value.Trim();
        if (candidate.StartsWith("*.", StringComparison.Ordinal))
        {
            candidate = candidate[1..];
        }

        if (!candidate.StartsWith('.'))
        {
            candidate = "." + candidate;
        }

        if (candidate.Length is < 2 or > 32
            || candidate.EndsWith('.')
            || candidate.Contains("..", StringComparison.Ordinal)
            || candidate.AsSpan(1).IndexOfAny(InvalidExtensionCharacters) >= 0)
        {
            return false;
        }

        extension = candidate.ToLowerInvariant();
        return true;
    }

    /// <summary>Expands environment variables, canonicalizes and expands 8.3 names.</summary>
    public static bool TryResolvePath(string? value, out string resolvedPath)
    {
        resolvedPath = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var expanded = Environment.ExpandEnvironmentVariables(value.Trim());
        if (!PathNormalizer.TryNormalize(expanded, out var normalized, out _))
        {
            return false;
        }

        try
        {
            resolvedPath = PathResolver.ExpandShortNames(normalized);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            resolvedPath = normalized;
        }

        return true;
    }

    /// <summary>
    /// Validates a user-defined rule. Built-in-only kinds and ids are refused or replaced,
    /// paths are canonicalized (values with environment variables are kept as typed) and
    /// extensions are normalized.
    /// </summary>
    public static bool TryNormalizeUserRule(ExclusionRule rule, out ExclusionRule normalized, out string? error)
    {
        ArgumentNullException.ThrowIfNull(rule);
        normalized = rule;
        error = null;

        if (!Enum.IsDefined(rule.Kind) || !Enum.IsDefined(rule.Mode))
        {
            error = "unknown kind or mode";
            return false;
        }

        // A user rule can never impersonate a built-in one.
        var id = string.IsNullOrWhiteSpace(rule.Id) || rule.Id.StartsWith(BuiltInExclusions.IdPrefix, StringComparison.OrdinalIgnoreCase)
            ? Guid.NewGuid().ToString("N")
            : rule.Id.Trim();

        switch (rule.Kind)
        {
            case ExclusionKind.Folder:
            case ExclusionKind.File:
                if (!TryResolvePath(rule.Value, out var path))
                {
                    error = $"invalid path '{rule.Value}'";
                    return false;
                }

                var value = rule.Value.Contains('%') ? rule.Value.Trim() : path;
                normalized = rule with { Id = id, Value = value, IsBuiltIn = false, AllowedSubpaths = [] };
                return true;

            case ExclusionKind.Extension:
                if (!TryNormalizeExtension(rule.Value, out var extension))
                {
                    error = $"invalid extension '{rule.Value}'";
                    return false;
                }

                normalized = rule with { Id = id, Value = extension, IsBuiltIn = false, AllowedSubpaths = [] };
                return true;

            default:
                error = $"'{rule.Kind}' rules are built-in only";
                return false;
        }
    }
}
