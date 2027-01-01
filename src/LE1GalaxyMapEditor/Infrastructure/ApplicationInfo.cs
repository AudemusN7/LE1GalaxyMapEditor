using System.Reflection;

namespace LE1GalaxyMapEditor.Infrastructure;

internal static class ApplicationInfo
{
    // Keep prerelease labels, dropping the SDK's optional +commit suffix.
    public static string Version { get; } = typeof(ApplicationInfo).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+', 2)[0]
        ?? typeof(ApplicationInfo).Assembly.GetName().Version!.ToString(4);
}
