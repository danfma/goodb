using System.Collections.Generic;

namespace Goodb.Migrations.Authoring.Writing;

/// <summary>Something that a migration writes on lines of its own.</summary>
internal interface IWrittenLines
{
    /// <summary>Its lines, without the <paramref name="indent"/> columns that they are written after.</summary>
    IEnumerable<string> Lines(int indent);
}
