using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;
using Goodb.SourceGeneration.Schema.Policies;
using Goodb.SourceGeneration.Units;

namespace Goodb.SourceGeneration.Command;

/// <summary>Writes what the method of an insert from a list (055) does that the method of one row does not.</summary>
internal static class ListInsertEmitter
{
    private const string Abs = "global::Goodb.Abstractions";

    private const string DialectId = "global::Goodb.Abstractions.Providers.DialectId";

    /// <summary>The method of a mutation that is this one statement, which is not sent for an empty list.</summary>
    public static string Emit(
        PlannedMutation mutation,
        IReadOnlyList<PolicedEntity> policed,
        SqlTexts texts,
        out RecordDeclaration? projection
    )
    {
        var step = mutation.Terminal;
        var command = step.Command;
        var result = StepResults.Of(step, command.ResultTypeName);
        var cancellationToken = UnitSignature.CancellationToken(command);

        projection = result.Projection;

        var w = MutationMethods.Open(mutation, texts);
        UnitWriter.WriteUnavailable(w, mutation.Unavailable);
        ParameterGuards.Emit(w, mutation);
        EmitItemGuards(w, step);
        WriteNothingForNone(w, result, command.Rows!);
        MutationMethods.Require(w, [step], policed);
        MutationMethods.RequireTimeZones(w, [step]);
        ParameterGuards.EmitDecimalGuardsOfSession(w, mutation);
        SharedPartCheckWriter.Write(w, step.Checks);

        var readsValues = SessionRequirements.ReadsValues([step.BindsWithKeptRead]);

        if (step.Kept is not null && result.Materializer is { } keptMaterializer)
        {
            KeepInsertEmitter.WriteList(
                w,
                command.Rows!,
                step,
                result,
                keptMaterializer,
                suffix: string.Empty,
                local: null,
                ownsTransaction: true,
                cancellationToken,
                policed,
                readsValues
            );

            w.Close();

            return w.ToString().TrimEnd('\n');
        }

        if (command.OrderByItem is not null && result.Materializer is { } orderedMaterializer)
        {
            WriteOrdered(
                w,
                command.Rows!,
                step,
                result,
                orderedMaterializer,
                suffix: string.Empty,
                local: null,
                ownsTransaction: true,
                cancellationToken,
                policed,
                readsValues
            );

            w.Close();

            return w.ToString().TrimEnd('\n');
        }

        WriteStatement(w, MethodScope.Statement, step, policed, readsValues);

        if (result.Materializer is { } materializer)
        {
            WriteList(w, command.Rows!, result.Clr, materializer, cancellationToken);
        }
        else
        {
            w.Line($"return {Write(MethodScope.Statement, cancellationToken)};");
        }

        w.Close();

        return w.ToString().TrimEnd('\n');
    }

    /// <summary>Refuses a null list, a null item and a value of the wrong kind before anything is sent.</summary>
    public static void EmitItemGuards(SourceWriter w, PlannedCommand step)
    {
        if (step.Command.Rows is not { } rows)
        {
            return;
        }

        var list = MethodScope.Identifier(rows.Parameter);
        w.Line($"global::System.ArgumentNullException.ThrowIfNull({list});");
        ItemLoop.Open(w, rows.Parameter);
        w.Open($"if ({ItemLoop.Item} is null)");

        w.Line(
            $"throw new global::System.ArgumentNullException(nameof({list}), $\"Goodb: item at index {{{ItemLoop.Position}}} is null.\");"
        );

        w.Close();

        var guards = step
            .Binds.Select(x =>
                x.Input is RowColumnInput column
                    ? GuardOfMember(
                        x.Type,
                        BoundExpression.ItemOf(column, ItemLoop.Item),
                        column.Converted
                    )
                    : null
            )
            .OfType<string>()
            .Distinct();

        foreach (var guard in guards.Concat(GuardsOfPlaces(step)))
        {
            w.Line(guard);
        }

        w.Close();
    }

    // PostgreSQL would round what has more digits after the point than the column (079).
    private static IEnumerable<string> GuardsOfPlaces(PlannedCommand step) =>
        from bind in step.Binds
        let column = bind.Input as RowColumnInput
        where column is not null
        from limit in column.Limits
        let value = BoundExpression.OfItem(column, bind.Type, ItemLoop.Item)
        select $"_ = {BoundExpression.Within(value, limit, UnitWriter.SessionName)};";

    /// <summary>
    /// The statement that refuses a <paramref name="value"/> of a record of the wrong kind, or null where the type takes
    /// any. The member may be absent, and an absent instant is not asked for its kind, nor given to a converter.
    /// </summary>
    public static string? GuardOfMember(GoodbType type, string value, ConvertedValue? converted)
    {
        if (ValueConversion.Guard(type.Name, value) is null)
        {
            return null;
        }

        if (converted is { MayBeNull: true })
        {
            return GuardOfPresent(
                type,
                value,
                ValueConversion.ToDatabase(converted.Type, "__present"),
                "__present"
            );
        }

        var held = converted is null ? value : ValueConversion.ToDatabase(converted.Type, value);

        return type.Name == "DateTime"
            ? GuardOfPresent(type, held, "__instant", "__instant")
            : $"{ValueConversion.Guard(type.Name, held)};";
    }

    // The name that a pattern declares is of the block that holds the statement, so that two guards do not clash.
    private static string GuardOfPresent(GoodbType type, string value, string asked, string name) =>
        $"{{ if ({value} is {{ }} {name}) {{ {ValueConversion.Guard(type.Name, asked)}; }} }}";

    /// <summary>An empty list writes no row, and nothing is sent for it.</summary>
    private static void WriteNothingForNone(SourceWriter w, StepResult result, RowsFromList rows)
    {
        w.Open($"if ({MethodScope.Identifier(rows.Parameter)}.Count == 0)");

        w.Line(
            result.Materializer is not null
                ? $"return global::System.Array.Empty<{result.Clr}>();"
                : "return 0;"
        );

        w.Close();
    }

    /// <summary>Reads the written rows into one list of their expected size and returns it.</summary>
    private static void WriteList(
        SourceWriter w,
        RowsFromList rows,
        string clr,
        string materializer,
        string cancellationToken
    )
    {
        var list = MethodScope.Identifier(rows.Parameter);
        w.Line(Query(MethodScope.Query, MethodScope.Statement, clr, materializer));

        w.Line(
            $"var {MethodScope.Result} = new global::System.Collections.Generic.List<{clr}>({list}.Count);"
        );

        w.Open(
            $"await foreach (var {MethodScope.Row} in {Rows(MethodScope.Query, cancellationToken)})"
        );
        w.Line($"{MethodScope.Result}.Add({MethodScope.Row});");
        w.Close();
        w.Line($"return {MethodScope.Result};");
    }

    /// <summary>
    /// The statement in a run of its own of a mutation of several, whose rows are read before what holds the run commits.
    /// Only the last command of a mutation gives rows: the others give the count to <paramref name="local"/>, or drop it
    /// when <paramref name="local"/> is null.
    /// </summary>
    public static void WriteStep(
        SourceWriter w,
        RowsFromList rows,
        PlannedCommand step,
        StepResult result,
        string suffix,
        string? local,
        string cancellationToken,
        IReadOnlyList<PolicedEntity> policed,
        bool readsValues
    )
    {
        var list = MethodScope.Identifier(rows.Parameter);
        var statement = MethodScope.Statement + suffix;

        if (result.Materializer is not { } materializer)
        {
            if (local is not null)
            {
                w.Line($"var {local} = 0;");
            }

            w.Open($"if ({list}.Count > 0)");
            WriteStatement(w, statement, step, policed, readsValues);

            w.Line(
                local is null
                    ? $"{Write(statement, cancellationToken)};"
                    : $"{local} = {Write(statement, cancellationToken)};"
            );

            w.Close();

            return;
        }

        if (local is null)
        {
            throw new ArgumentNullException(nameof(local));
        }

        var query = MethodScope.Query + suffix;
        var collected = MethodScope.Rows + suffix;

        w.Line(
            $"var {local} = (global::System.Collections.Generic.IReadOnlyList<{result.Clr}>)global::System.Array.Empty<{result.Clr}>();"
        );

        w.Open($"if ({list}.Count > 0)");

        if (step.Kept is not null)
        {
            KeepInsertEmitter.WriteList(
                w,
                rows,
                step,
                result,
                materializer,
                suffix,
                local,
                ownsTransaction: step.Command.Block is null,
                cancellationToken,
                policed,
                readsValues
            );

            w.Close();

            return;
        }

        if (step.Command.OrderByItem is not null)
        {
            WriteOrdered(
                w,
                rows,
                step,
                result,
                materializer,
                suffix,
                local,
                ownsTransaction: step.Command.Block is null,
                cancellationToken,
                policed,
                readsValues
            );

            w.Close();

            return;
        }

        WriteStatement(w, statement, step, policed, readsValues);
        w.Line(Query(query, statement, result.Clr, materializer));

        w.Line(
            $"var {collected} = new global::System.Collections.Generic.List<{result.Clr}>({list}.Count);"
        );

        w.Open($"await foreach (var {MethodScope.Row} in {Rows(query, cancellationToken)})");
        w.Line($"{collected}.Add({MethodScope.Row});");
        w.Close();
        w.Line($"{local} = {collected};");
        w.Close();
    }

    // 080: SQLite inserts one item at a time inside a transaction or savepoint so the order holds by construction;
    // PostgreSQL runs one statement with WITH ORDINALITY and aborts on the server if any written row matches no item.
    private static void WriteOrdered(
        SourceWriter w,
        RowsFromList rows,
        PlannedCommand step,
        StepResult result,
        string materializer,
        string suffix,
        string? local,
        bool ownsTransaction,
        string cancellationToken,
        IReadOnlyList<PolicedEntity> policed,
        bool readsValues
    )
    {
        var insert = (InsertStatement)step.Statement;

        if (!w.Renderers.Any(x => x.Database == DatabaseName.Sqlite))
        {
            WriteOrderedPostgreSql(
                w,
                rows,
                step,
                result,
                materializer,
                suffix,
                local,
                cancellationToken,
                policed,
                readsValues
            );

            return;
        }

        if (w.Database.IsSqliteAlone())
        {
            WriteOrderedSqlite(
                w,
                rows,
                step,
                insert,
                result,
                materializer,
                suffix,
                local,
                ownsTransaction,
                cancellationToken,
                policed,
                readsValues
            );

            return;
        }

        w.Open($"if ({UnitWriter.SessionName}.Dialect == {DialectId}.Sqlite)");

        WriteOrderedSqlite(
            w,
            rows,
            step,
            insert,
            result,
            materializer,
            suffix,
            local,
            ownsTransaction,
            cancellationToken,
            policed,
            readsValues
        );

        w.Close();
        w.Open($"else if ({UnitWriter.SessionName}.Dialect == {DialectId}.PostgreSql)");

        WriteOrderedPostgreSql(
            w,
            rows,
            step,
            result,
            materializer,
            suffix,
            local,
            cancellationToken,
            policed,
            readsValues
        );

        w.Close();
        w.Open("else");

        w.Line(
            $"throw new global::System.NotSupportedException($\"Goodb: dialect '{{{UnitWriter.SessionName}.Dialect}}' does not support ordered list inserts.\");"
        );

        w.Close();
    }

    private static void WriteOrderedSqlite(
        SourceWriter w,
        RowsFromList rows,
        PlannedCommand step,
        InsertStatement insert,
        StepResult result,
        string materializer,
        string suffix,
        string? local,
        bool ownsTransaction,
        string cancellationToken,
        IReadOnlyList<PolicedEntity> policed,
        bool readsValues
    )
    {
        var list = MethodScope.Identifier(rows.Parameter);
        var statement = MethodScope.Statement + suffix;
        var query = MethodScope.Query + suffix;
        var collected = local is null ? MethodScope.Result : MethodScope.Rows + suffix;

        if (ownsTransaction)
        {
            var tx = MethodScope.Transaction + "_command" + suffix;
            var disposal = MethodScope.Disposal + "_command" + suffix;

            w.Line(
                $"var {tx} = await {UnitWriter.SessionName}.JoinOrBeginTransactionAsync({cancellationToken}).ConfigureAwait(false);"
            );

            w.Line(
                $"await using var {disposal} = global::System.Threading.Tasks.TaskAsyncEnumerableExtensions.ConfigureAwait({tx}, false);"
            );
        }

        if (SqliteRenderer.Instance.RenderDuplicateTargetCheck(insert) is { } checkSql)
        {
            var check = MethodScope.Check + suffix;

            w.Open($"if ({list}.Count > 1)");

            SqlStatementWriter.WriteRendered(
                w,
                check,
                checkSql,
                step.Statement,
                step.Binds,
                policed,
                locksRows: false,
                readsValues,
                SqlStatementWriter.Method,
                BoundExpression.Of,
                mapsDuplicateKey: false
            );

            w.Line(
                $"await {UnitWriter.SessionName}.QuerySingleOrDefaultAsync(new {Abs}.Querying.CompiledQuery<int>({check}, static _ => 0), {cancellationToken}).ConfigureAwait(false);"
            );

            w.Close();
        }

        var singleSql = SqliteRenderer.Instance.RenderSingleRowInsert(insert);

        w.Line(
            $"var {collected} = new global::System.Collections.Generic.List<{result.Clr}>({list}.Count);"
        );

        ItemLoop.Open(w, rows.Parameter);

        SqlStatementWriter.WriteRendered(
            w,
            statement,
            singleSql,
            step.Statement,
            step.Binds,
            policed,
            locksRows: false,
            readsValues,
            static bind =>
                bind.Input is RowColumnInput
                    ? SqlStatementWriter.Method(bind with { IsList = false })
                    : SqlStatementWriter.Method(bind),
            static bind => BoundExpression.OfItem(bind, ItemLoop.Item),
            mapsDuplicateKey: false
        );

        w.Line(Query(query, statement, result.Clr, materializer));
        w.Open($"await foreach (var {MethodScope.Row} in {Rows(query, cancellationToken)})");
        w.Line($"{collected}.Add({MethodScope.Row});");
        w.Close();
        w.Close();

        if (ownsTransaction)
        {
            var tx = MethodScope.Transaction + "_command" + suffix;
            w.Line($"await {tx}.CommitAsync({cancellationToken}).ConfigureAwait(false);");
        }

        w.Line(local is null ? $"return {collected};" : $"{local} = {collected};");
    }

    private static void WriteOrderedPostgreSql(
        SourceWriter w,
        RowsFromList rows,
        PlannedCommand step,
        StepResult result,
        string materializer,
        string suffix,
        string? local,
        string cancellationToken,
        IReadOnlyList<PolicedEntity> policed,
        bool readsValues
    )
    {
        var list = MethodScope.Identifier(rows.Parameter);
        var statement = MethodScope.Statement + suffix;
        var query = MethodScope.Query + suffix;
        var collected = local is null ? MethodScope.Result : MethodScope.Rows + suffix;
        var postgresSql = PostgreSqlRenderer.Instance.Render(step.Statement);

        SqlStatementWriter.WriteRendered(
            w,
            statement,
            postgresSql,
            step.Statement,
            step.Binds,
            policed,
            locksRows: false,
            readsValues,
            SqlStatementWriter.Method,
            BoundExpression.Of
        );

        w.Line(
            $"var {collected} = new global::System.Collections.Generic.List<{result.Clr}>({list}.Count);"
        );

        w.Line(Query(query, statement, result.Clr, materializer));
        w.Open($"await foreach (var {MethodScope.Row} in {Rows(query, cancellationToken)})");
        w.Line($"{collected}.Add({MethodScope.Row});");
        w.Close();
        w.Line(local is null ? $"return {collected};" : $"{local} = {collected};");
    }

    private static void WriteStatement(
        SourceWriter w,
        string statement,
        PlannedCommand step,
        IReadOnlyList<PolicedEntity> policed,
        bool readsValues
    ) =>
        SqlStatementWriter.Write(
            w,
            statement,
            step.Statement,
            step.Binds,
            UnitWriter.SessionName,
            policed,
            locksRows: false,
            readsValues
        );

    private static string Write(string statement, string cancellationToken) =>
        $"await {UnitWriter.SessionName}.ExecuteWriteAsync({statement}, {cancellationToken}).ConfigureAwait(false)";

    private static string Query(string query, string statement, string clr, string materializer) =>
        $"var {query} = new {Abs}.Querying.CompiledQuery<{clr}>({statement}, {materializer});";

    private static string Rows(string query, string cancellationToken) =>
        "global::System.Threading.Tasks.TaskAsyncEnumerableExtensions.ConfigureAwait("
        + $"{UnitWriter.SessionName}.QueryAsync({query}, {cancellationToken}), false)";
}
