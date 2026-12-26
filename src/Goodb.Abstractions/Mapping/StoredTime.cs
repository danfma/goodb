using System;
using System.Collections.Generic;
using System.Linq;

namespace Goodb.Abstractions.Mapping;

/// <summary>A time of day as a column keeps it: to the microsecond.</summary>
public static class StoredTime
{
    /// <summary>The times of a set as they are stored, each of them once.</summary>
    /// <param name="values">The times.</param>
    public static TimeOnly[] Distinct(IReadOnlyCollection<TimeOnly> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        return
        [
            .. values
                .Select(x => new TimeOnly(x.Ticks - (x.Ticks % TimeSpan.TicksPerMicrosecond)))
                .Distinct(),
        ];
    }
}
