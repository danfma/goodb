namespace Goodb.Provider.Sqlite;

/// <summary>Finds the time zone that a statement names (093), by its name of IANA alone.</summary>
internal static class ZoneNames
{
    /// <summary>The time zone, as the machine knows it.</summary>
    /// <exception cref="TimeZoneNotFoundException">It is none, or the machine has no rules of time zones.</exception>
    public static TimeZoneInfo Find(string name)
    {
        // PostgreSQL reads these as abbreviations, of one offset for the whole year, and the machine as zones that may
        // have daylight saving time. The names of Windows are none of PostgreSQL.
        if (
            !IsAbbreviation(name)
            && TimeZoneInfo.TryFindSystemTimeZoneById(name, out var zone)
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

    private static bool IsAbbreviation(string name) =>
        name
            is "EST"
                or "MST"
                or "HST"
                or "EST5EDT"
                or "CST6CDT"
                or "MST7MDT"
                or "PST8PDT"
                or "WET"
                or "CET"
                or "MET"
                or "EET";
}
