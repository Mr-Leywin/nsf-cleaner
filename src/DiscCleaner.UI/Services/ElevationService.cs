using System.Security.Principal;

namespace DiscCleaner.UI.Services;

/// <summary>Reports whether the app runs with administrator rights.</summary>
public interface IElevationService
{
    bool IsElevated { get; }
}

/// <inheritdoc cref="IElevationService" />
public sealed class ElevationService : IElevationService
{
    public bool IsElevated { get; } = DetectElevation();

    private static bool DetectElevation()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
