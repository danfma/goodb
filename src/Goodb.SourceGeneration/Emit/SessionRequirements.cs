using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema.Policies;
using Microsoft.CodeAnalysis.CSharp;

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
                .Where(x => Names(text, x.Table) || ReadsThroughView(text, x))
                .Select(x => x.Binding)
                .Distinct(StringComparer.Ordinal),
        ];
    }

    /// <summary>
    /// The views of a statement that read a table with a policy, as PostgreSQL names them, with those that they are read
    /// through (099).
    /// </summary>
    public static IReadOnlyList<string> PolicedViewsOf(
        SqlStatement statement,
        IReadOnlyList<PolicedEntity> policed
    )
    {
        var views = policed.SelectMany(x => x.Views).ToList();

        if (views.Count == 0)
        {
            return [];
        }

        var text = TextOf(statement);

        return
        [
            .. views
                .Where(x => Names(text, x.Name))
                .SelectMany(x => x.Path)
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
            .. told.Where(x => Names(text, x.Table) || ReadsThroughView(text, x))
                .Select(x => TableCommands(x.Binding, CommandsOn(statement, x, text)))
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
    /// The initializer of what a session holds a statement to: its policed tables and views, its row lock (059), that its unit
    /// reads session values (067), and its list-upsert duplicate-key factory (#26). Empty without any.
    /// </summary>
    public static string Initializer(
        IReadOnlyList<string> bindings,
        IReadOnlyList<string> commands,
        IReadOnlyList<string> views,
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

        if (views.Count > 0)
        {
            members.Add($"PolicedViews = [{string.Join(", ", views.Select(Quoted))}]");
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

    private static bool Names(string text, string table) =>
        text.IndexOf(table, StringComparison.Ordinal) >= 0;

    private static bool ReadsThroughView(string text, PolicedEntity entity) =>
        entity.Views.Any(x => Names(text, x.Name));

    // A view reads, whatever else the statement does to the table (099).
    private static IReadOnlyList<PolicyCommand> CommandsOn(
        SqlStatement statement,
        PolicedEntity entity,
        string text
    )
    {
        var commands = StatementCommands.On(statement, entity.Table);

        return ReadsThroughView(text, entity) && !commands.Contains(PolicyCommand.Select)
            ? [PolicyCommand.Select, .. commands]
            : commands;
    }

    private static string Quoted(string text) => SymbolDisplay.FormatLiteral(text, quote: true);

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
