using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Views;

/// <summary>A <c>view</c> of the project (099), with its members and with what creates it in a database.</summary>
/// <param name="Model">The view as an entity that is read, with the members that its query selects.</param>
/// <param name="Module">The module that it is declared in.</param>
/// <param name="FilePath">The file that declares it.</param>
/// <param name="Name">What the database calls it.</param>
/// <param name="Columns">The names of its columns, in the order of the select list of <paramref name="Statement"/>.</param>
/// <param name="Statement">Its query.</param>
/// <param name="Binds">The values that the query is written with, in the order of its parameter numbers.</param>
internal sealed record ResolvedView(
    EntityModel Model,
    string Module,
    string FilePath,
    TableRef Name,
    IReadOnlyList<string> Columns,
    SqlStatement Statement,
    IReadOnlyList<SqlBind> Binds
)
{
    /// <summary>The tables and the views that its query names itself.</summary>
    public required IReadOnlyCollection<TableRef> Tables { get; init; }

    /// <summary>Those of <see cref="Tables"/> that are views, each of which is created before this one.</summary>
    public required IReadOnlyList<ResolvedView> ReadsViews { get; init; }

    /// <summary>Whether it reads the table, directly or through other views.</summary>
    public bool Reaches(TableRef table) =>
        Tables.Contains(table) || ReadsViews.Any(x => x.Reaches(table));

    /// <summary>The view and those that it reads the table through.</summary>
    public IEnumerable<ResolvedView> PathTo(TableRef table) =>
        ReadsViews.Where(x => x.Reaches(table)).SelectMany(x => x.PathTo(table)).Prepend(this);
}

/// <summary>What the views of a project are, and what is wrong with those that are left out.</summary>
/// <param name="Views">Those that passed, each after the ones that it reads.</param>
/// <param name="Problems">What is wrong with the others.</param>
internal sealed record ResolvedViews(
    IReadOnlyList<ResolvedView> Views,
    IReadOnlyList<DiagnosticInfo> Problems
)
{
    public static ResolvedViews None { get; } = new([], []);
}
