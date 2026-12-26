using System.Reflection;

namespace Goodb.LanguageServer.Sessions;

/// <summary>The version of the packages, which the server is one of.</summary>
internal static class ServerVersion
{
    /// <summary>Without the commit that a build writes after it.</summary>
    public static string Text { get; } =
        typeof(ServerVersion)
            .Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
            .InformationalVersion.Split('+')[0];
}
