using System.ComponentModel;
using System.Text.RegularExpressions;

namespace Goodb.Abstractions.Mapping;

/// <summary>
/// The name of the time zone that <c>in zone</c> takes of a parameter or of a value of the session. PostgreSQL reads
/// <c>-03:00</c> with the sign the other way round and says nothing, so that generated code refuses, before anything is
/// sent, a text that is no name of IANA by its shape. Generated code calls this.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static partial class TimeZoneName
{
    /// <summary>Refuses a text that is no name of IANA. A missing one gives a missing time, and is taken.</summary>
    /// <param name="name">The name of the zone.</param>
    /// <exception cref="TimeZoneNotFoundException">It is an offset, a POSIX text, an abbreviation, or the like.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void Require(string? name)
    {
        // The length too, since '$' of .NET is also before a line end that ends the text.
        if (
            name is null
            || Shape().Match(name) is { Success: true } found && found.Length == name.Length
        )
        {
            return;
        }

        throw new TimeZoneNotFoundException(
            $"time zone \"{name}\" not recognized: write a name of IANA, such as America/Sao_Paulo"
        );
    }

    [GeneratedRegex(TimeZoneShape.Pattern, RegexOptions.CultureInvariant)]
    private static partial Regex Shape();
}
