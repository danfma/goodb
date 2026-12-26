using System.Reflection;

namespace Goodb.Tool;

/// <summary>Which release of the tool runs, which the history of a database records.</summary>
internal static class ToolRelease
{
    public static string Version { get; } =
        typeof(ToolRelease)
            .Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion.Split('+')[0]
        ?? "unknown";
}
