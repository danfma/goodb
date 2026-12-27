using System.Collections.Generic;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;

namespace Goodb.SourceGeneration.Schema;

/// <summary>The functions of the database that a module declares, which its column defaults call (066).</summary>
/// <param name="Module">The name of the module.</param>
/// <param name="All">The functions.</param>
internal readonly record struct DeclaredFunctions(
    string Module,
    IReadOnlyList<DatabaseFunction> All
)
{
    /// <summary>The call that the <c>@default</c> of <paramref name="member"/> writes, or null.</summary>
    public DatabaseCallExpr? CallOf(PropertyModel member) =>
        DefaultCall.Of(member, Module, All).Sql;
}
