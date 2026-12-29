using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema.Policies;

namespace Goodb.SourceGeneration.Emit;

/// <summary>What a unit asks of its session before it sends anything (041).</summary>
internal static class SessionRequirements
{
    /// <summary>
    /// The bindings of the policed entities whose table a statement names, in any of its pieces. A table is looked
    /// for in the text, so that no way of reaching one (a join, a subquery, a computed position) can be left out.
    /// </summary>
    public static IReadOnlyList<string> PolicedBy(
        SqlStatement statement,
        IReadOnlyList<PolicedEntity> policed
    )
    {
        if (policed.Count == 0)
        {
            return [];
        }

        var text = TextOf(statement);

        return
        [
            .. policed
                .Where(x => text.IndexOf(x.Table, StringComparison.Ordinal) >= 0)
                .Select(x => x.Binding)
                .Distinct(StringComparer.Ordinal),
        ];
    }

    /// <summary>
    /// What a statement runs on each table that has a policy of one command (069), as the initializer lists it. A
    /// table without such a policy is asked about without its commands.
    /// </summary>
    public static IReadOnlyList<string> CommandsOf(
        SqlStatement statement,
        IReadOnlyList<PolicedEntity> policed
    )
    {
        var told = policed.Where(x => x.TellsCommands).ToList();

        if (told.Count == 0)
        {
            return [];
        }

        var text = TextOf(statement);

        return
        [
            .. told.Where(x => text.IndexOf(x.Table, StringComparison.Ordinal) >= 0)
                .Select(x => TableCommands(x.Binding, StatementCommands.On(statement, x.Table)))
                .Distinct(StringComparer.Ordinal),
        ];
    }

    /// <summary>One entry of <c>PolicedCommands</c>.</summary>
    public static string TableCommands(string binding, IReadOnlyList<PolicyCommand> commands) =>
        $"new({binding}.Policed, "
        + string.Join(
            " | ",
            commands.Select(x => $"global::Goodb.Abstractions.Querying.PolicyCommands.{x}")
        )
        + ")";

    /// <summary>The local of a method that holds the values of a module.</summary>
    public static string ValuesLocal(string recordType)
    {
        var name = recordType.Substring(recordType.LastIndexOf('.') + 1);

        return "__" + char.ToLowerInvariant(name[0]) + name.Substring(1);
    }

    /// <summary>Whether a unit binds a value of the session in any of its statements (067).</summary>
    public static bool ReadsValues(IEnumerable<IReadOnlyList<SqlBind>> statements) =>
        statements.SelectMany(x => x).Any(x => x.Input is SessionInput);

    /// <summary>
    /// The initializer of what a session holds a statement to: its policed tables, its row lock (059), that its unit
    /// reads session values (067), and its list-upsert duplicate-key factory (#26). Empty without any.
    /// </summary>
    public static string Initializer(
        IReadOnlyList<string> bindings,
        IReadOnlyList<string> commands,
        bool locksRows,
        bool readsValues,
        string? duplicateKey = null
    )
    {
        var members = new List<string>();

        if (bindings.Count > 0)
        {
            members.Add($"PolicedTables = {List(bindings)}");
        }

        if (commands.Count > 0)
        {
            members.Add($"PolicedCommands = [{string.Join(", ", commands)}]");
        }

        if (locksRows)
        {
            members.Add("LocksRows = true");
        }

        if (readsValues)
        {
            members.Add("UnitReadsSessionValues = true");
        }

        if (duplicateKey is not null)
        {
            members.Add($"DuplicateKeyInList = {duplicateKey}");
        }

        return members.Count == 0 ? string.Empty : $" {{ {string.Join(", ", members)} }}";
    }

    /// <summary>
    /// Writes the refusals that have to come before the first statement, and the values that the statements bind.
    /// </summary>
    public static void Write(
        SourceWriter writer,
        IReadOnlyList<(SqlStatement Statement, IReadOnlyList<SqlBind> Binds)> steps,
        IReadOnlyList<PolicedEntity> policed,
        string session
    )
    {
        var tables = steps
            .SelectMany(x => PolicedBy(x.Statement, policed))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (tables.Count > 0)
        {
            writer.Line($"{session}.RequirePolicies({List(tables)});");
        }

        var records = steps
            .SelectMany(x => x.Binds)
            .Select(x => x.Input)
            .OfType<SessionInput>()
            .Select(x => x.RecordType)
            .Distinct(StringComparer.Ordinal);

        foreach (var record in records)
        {
            writer.Line($"var {ValuesLocal(record)} = {session}.SessionValues<{record}>();");
        }
    }

    private static string TextOf(SqlStatement statement) =>
        string.Join(
            "\n",
            PostgreSqlRenderer
                .Instance.Compose(statement, placeholders: true)
                .SelectMany(x => new[] { x.Text, x.Otherwise })
        );

    private static string List(IReadOnlyList<string> bindings) =>
        "[" + string.Join(", ", bindings.Select(x => x + ".Policed")) + "]";
}
