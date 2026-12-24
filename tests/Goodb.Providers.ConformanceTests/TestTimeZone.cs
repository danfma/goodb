using System.Runtime.CompilerServices;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Runs the tests three hours behind UTC, whatever the machine: in UTC, a local time and the instant it stands
/// for are written the same way, and a test of their conversion proves nothing.
/// </summary>
internal static class TestTimeZone
{
    [ModuleInitializer]
    public static void Set()
    {
        Environment.SetEnvironmentVariable("TZ", "America/Sao_Paulo");
        TimeZoneInfo.ClearCachedData();
    }
}
