using Goodb.Abstractions.Mapping;

namespace Goodb.Provider.Sqlite;

/// <summary>Finds the time zone that a statement names (093), by its name of IANA alone.</summary>
internal static class ZoneNames
{
    /// <summary>The time zone, as the machine knows it.</summary>
    /// <exception cref="TimeZoneNotFoundException">It is none, or the machine has no rules of time zones.</exception>
    public static TimeZoneInfo Find(string name)
    {
        // The machine takes any of its files, as 'localtime', and names of Windows.
        TimeZoneName.Require(name);

        if (
            TimeZoneInfo.TryFindSystemTimeZoneById(name, out var zone)
            && zone.HasIanaId
            && zone.Id == name
        )
        {
            return zone;
        }

        throw new TimeZoneNotFoundException(
            $"time zone \"{name}\" not recognized: write a name of IANA, such as America/Sao_Paulo, which the machine has to know"
        );
    }
}
