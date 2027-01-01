using System.Data.Common;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.Migrations.Applying.Sqlite;

/// <summary>
/// What is looked at before a table is rebuilt or dropped: whatever the migrations do not know of it would be lost, or
/// broken, so it is refused (<c>ORM249</c>).
/// </summary>
internal static class SqliteTableGuard
{
    private const string Probe = "goodb_probe_table";

    // To SQLite a '$' and a character that is not ASCII go on with a name, but the byte order mark, which is a space. The
    // ranges are made by 'char', so that they put no control character in the text of a script.
    private const string NoPartOfAName =
        "[^a-z0-9_$' || char(128, 45, 65278, 65280, 45, 1114111) || ']";

    private static readonly SqliteRenderer Renderer = SqliteRenderer.Instance;

    /// <summary>Refuses a table that holds what <paramref name="expected"/> does not declare.</summary>
    /// <param name="table">The name of the table.</param>
    /// <param name="read">Its statement in the database.</param>
    /// <param name="expected">The table as the migrations have it.</param>
    /// <param name="removed">The constraints that go by their names, which need not be declared.</param>
    /// <param name="becoming">
    /// The table as the migration being applied declares it, when rebuilding; an adopted delete rule that matches
    /// <paramref name="becoming"/> is preserved, and one on a foreign key whose rule <paramref name="becoming"/>
    /// declares is replaced (084).
    /// </param>
    public static void RefuseUnknown(
        string table,
        SqliteTableDefinition read,
        CreateTableStatement expected,
        IReadOnlyList<string> removed,
        CreateTableStatement? becoming = null
    )
    {
        var declared = Declared(table, expected);
        var next = becoming is null ? null : Declared(table, becoming);
        var real = read.Against(declared, next);

        if (real.Unknown.Count > 0)
        {
            throw Lost(
                table,
                $"holds something that no migration declares: {string.Join("; ", real.Unknown)}",
                [.. real.Unknown]
            );
        }

        RefuseUnknownColumns(table, real.Columns.Select(x => x.Name), expected);

        foreach (var column in declared.Columns)
        {
            var found = real.Columns.FirstOrDefault(x => x.Name == column.Name);

            if (found is null)
            {
                throw Lost(table, $"has no column \"{column.Name}\", which the migrations declare");
            }

            if (found != column)
            {
                throw Lost(
                    table,
                    $"has a column \"{column.Name}\" that is not as the migrations declare it ({Described(found)} "
                        + $"and not {Described(column)})",
                    Described(found),
                    Described(column)
                );
            }
        }

        var said = declared.Rules.Select(x => x.Says).ToList();
        var transition = SqliteForeignKeyTransition.Of(declared, next);

        foreach (var rule in real.Rules)
        {
            if (removed.Any(y => SqliteNameComparer.Instance.Equals(y, rule.Name)))
            {
                continue;
            }

            if (said.Remove(rule.Says))
            {
                transition.ConsumeDeclared(rule);

                continue;
            }

            if (transition.AcceptsOnRebuild(rule))
            {
                continue;
            }

            throw Lost(
                table,
                $"has a constraint that no migration declares: {rule.Says}",
                rule.Says
            );
        }
    }

    /// <summary>The table as the migrations have it, read as that of a database is.</summary>
    public static SqliteTableDefinition Declared(string table, CreateTableStatement expected) =>
        SqliteTableDefinition.Of(
            $"CREATE TABLE {Renderer.Quote(table)} ({Renderer.TableElements(expected)})"
        );

    /// <summary>Refuses a table that has a column which the migrations do not know.</summary>
    public static void RefuseUnknownColumns(
        string table,
        IEnumerable<string> columns,
        CreateTableStatement expected
    )
    {
        var known = expected.Columns.Select(x => x.Name).ToHashSet(SqliteNameComparer.Instance);

        var unknown = columns.FirstOrDefault(x => !known.Contains(x));

        if (unknown is not null)
        {
            throw Lost(table, $"has a column \"{unknown}\" that no migration declares");
        }
    }

    /// <summary>
    /// Refuses a table that a view, or a trigger of another table, refers to. SQLite says which do: it rewrites them
    /// when the table is renamed, which is tried and taken back.
    /// </summary>
    public static async ValueTask RefuseDependentsAsync(
        SqliteCatalog catalog,
        string table,
        CancellationToken cancellationToken
    )
    {
        if (await catalog.HasTemporaryAsync(table, cancellationToken).ConfigureAwait(false))
        {
            throw Lost(table, "has a temporary object of its name, or one on it");
        }

        await catalog
            .ExecuteAsync("SAVEPOINT goodb_probe", cancellationToken)
            .ConfigureAwait(false);

        try
        {
            await catalog
                .ExecuteAsync(
                    $"ALTER TABLE main.{Renderer.Quote(table)} RENAME TO {Probe}",
                    cancellationToken
                )
                .ConfigureAwait(false);

            var naming = await catalog
                .ViewsAndTriggersNamingAsync(Probe, cancellationToken)
                .ConfigureAwait(false);

            if (naming.Count > 0)
            {
                throw Lost(
                    table,
                    $"is referred to by {string.Join(", ", naming)}; drop it in a 'sql' block before, and create it "
                        + "again after"
                );
            }
        }
        catch (DbException failure)
        {
            throw Lost(
                table,
                $"cannot be renamed, so that what refers to it cannot be told: {failure.Message}"
            );
        }
        finally
        {
            await catalog
                .ExecuteAsync(
                    "ROLLBACK TO goodb_probe; RELEASE goodb_probe",
                    CancellationToken.None
                )
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Refuses to drop a view that another view reads, or that a trigger names, of its own or of a table. Those that the
    /// migrations know are dropped before it, and SQLite says nothing of any other (099).
    /// </summary>
    public static async ValueTask RefuseReadersAsync(
        SqliteCatalog catalog,
        SqliteDropViewStatement drop,
        CancellationToken cancellationToken
    )
    {
        var naming = await catalog
            .ViewsAndTriggersMentioningAsync(drop.View, cancellationToken)
            .ConfigureAwait(false);

        naming.RemoveAll(x => drop.Others.Any(y => x == $"view \"{y}\""));

        if (naming.Count > 0)
        {
            throw Lost(
                drop.View,
                $"is named by {string.Join(", ", naming)}, which would be lost or broken; drop it in a 'sql' block before, and create it again after"
            );
        }
    }

    /// <summary>
    /// The condition that a row of <c>sqlite_schema</c> has where its statement names <paramref name="name"/>. A name with a
    /// point is in quotes; another may stand alone too, where SQLite takes it so, and then it is no part of a longer one.
    /// </summary>
    public static string NamedInStatementCondition(string name)
    {
        var folded = SqliteNameComparer.Fold(name);

        if (folded.All(x => char.IsAsciiLetterOrDigit(x) || x == '_'))
        {
            return NamedAlone(folded, "[^a-z0-9_]");
        }

        if (folded.All(x => char.IsAsciiLetterOrDigit(x) || x is '_' or '$' || !char.IsAscii(x)))
        {
            return NamedAlone(folded, NoPartOfAName);
        }

        string[] written = [$"\"{folded}\"", $"[{folded}]", $"`{folded}`", $"'{folded}'"];

        return string.Join(
            " OR ",
            written.Select(x => $"instr(lower(sql), '{x.Replace("'", "''")}') > 0")
        );
    }

    /// <param name="table">The name of the table.</param>
    /// <param name="problem">What would be lost.</param>
    /// <param name="cited">The SQL of the database that <paramref name="problem"/> cites.</param>
    public static StatementRefusedException Lost(
        string table,
        string problem,
        params string[] cited
    ) =>
        new(
            DiagnosticDescriptors.SqliteWouldLose,
            $"\"{table}\" {problem}; a rebuild or a drop would lose or break it.",
            cited
        );

    // Where the name stands with neither side of it going on.
    private static string NamedAlone(string folded, string boundary) =>
        $"' ' || lower(sql) || ' ' GLOB '*{boundary}{folded}{boundary}*'";

    /// <summary>The column as a message says it.</summary>
    public static string Described(SqliteColumnFacts column) =>
        string.Join(
            " ",
            new[]
            {
                column.Type,
                column.IsNotNull ? "not null" : null,
                column.Default is null ? null : "default " + column.Default,
                column.Collation is null ? null : "collate " + column.Collation,
                column.IsNumbered ? "autoincrement" : null,
                column.Computed is null ? null : $"generated always as ({column.Computed}) stored",
            }.OfType<string>()
        );
}
