using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Parsing.Functions;

/// <summary>What a <c>function</c> declares: one that the database has (042), or one that is written here (103).</summary>
internal sealed record FunctionDeclaration
{
    private FunctionDeclaration(string name, LocationInfo location)
    {
        Name = name;
        Location = location;
    }

    public string Name { get; }

    public LocationInfo Location { get; }

    /// <summary>The function of the database, or null where it is written here.</summary>
    public DatabaseFunction? OfTheDatabase { get; private init; }

    /// <summary>The function that is written here, or null where it is of the database.</summary>
    public WrittenFunction? Written { get; private init; }

    public static FunctionDeclaration For(DatabaseFunction function) =>
        new(function.Name, function.Location) { OfTheDatabase = function };

    public static FunctionDeclaration For(WrittenFunction function) =>
        new(function.Name, function.Location) { Written = function };

    /// <summary>Those of a file, in the order in which they are written.</summary>
    public static IEnumerable<FunctionDeclaration> In(SchemaModel file) =>
        file
            .Functions.Select(For)
            .Concat(file.WrittenFunctions.Select(For))
            .OrderBy(x => x.Location.TextSpan.Start);
}
