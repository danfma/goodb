using Goodb.Migrations.Changes;
using Goodb.Migrations.Changes.Sqlite;

namespace Goodb.Migrations.Applying.Sqlite;

/// <summary>The alteration of a table, which runs as what the database holds of it asks.</summary>
internal sealed record SqliteAlterationStatement(
    string Sql,
    StatementSource Source,
    SqliteAlteration Alteration
) : ChangeSql(Sql, Source)
{
    public override IReadOnlyList<RemovalByName> RemovedByName =>
        [
            .. Alteration.Change.RemovedByName.Select(x => new RemovalByName(
                x,
                SqliteStep.DropOfConstraint(Alteration.Table, x)
            )),
        ];

    public override string? Unscriptable =>
        Alteration.MustRebuild
            ? $"{Source} rebuilds \"{Alteration.Table}\", which a script cannot do. Apply this migration with "
                + "'goodb migration apply' and write the script from the next one, or write the rebuild yourself and "
                + "record it with 'goodb migration mark <name> --applied'."
        : Alteration.Change.RemovedByName.Count > 0
            ? $"{Source} removes a constraint of \"{Alteration.Table}\" if it is there, which a script cannot look for."
        : null;
}

/// <summary>The drop of a table, before which the database is looked at.</summary>
internal sealed record SqliteDropTableStatement(
    string Sql,
    StatementSource Source,
    DropSqliteTable Drop
) : ChangeSql(Sql, Source);

/// <summary>The drop of a view (099), before which it is looked for what reads it that no migration knows.</summary>
/// <param name="Sql">The statement.</param>
/// <param name="Source">The statement of the file it comes from.</param>
/// <param name="View">The name of the view in the database.</param>
/// <param name="Others">Those of the views of the migrations that stay, none of which reads it.</param>
internal sealed record SqliteDropViewStatement(
    string Sql,
    StatementSource Source,
    string View,
    IReadOnlyList<string> Others
) : ChangeSql(Sql, Source);

/// <summary>
/// The first read of a view, which fails when something that it reads is not there. A script leaves it out: the shell that
/// runs it has no functions of Goodb, which the view may call (099).
/// </summary>
internal sealed record SqliteReadOfView(string Sql, StatementSource Source)
    : ChangeSql(Sql, Source);
