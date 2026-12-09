using System.Reflection;

namespace GuardianEye.Core;

/// <summary>Which build an assembly came from: the git version stamped at build time (see Directory.Build.targets).</summary>
public static class BuildInfo
{
    /// <summary>The assembly's informational version (for example "v2026.12.08" or "v2026.12.08-3-g1a2b3c4"), or its plain version if none was stamped.</summary>
    public static string VersionOf(Assembly assembly)
    {
        var informational = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            // A "+" suffix is build metadata the SDK adds (a source-control hash); the git describe string already carries it.
            var plus = informational.IndexOf('+');
            return plus > 0 ? informational[..plus] : informational;
        }
        return assembly.GetName().Version?.ToString(3) ?? "unknown";
    }

    public static string VersionOf<T>() => VersionOf(typeof(T).Assembly);
}
