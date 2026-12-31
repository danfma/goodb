using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Schema;
using Goodb.SourceGeneration.Schema.Policies;
using Microsoft.CodeAnalysis.CSharp;

namespace Goodb.SourceGeneration.Emit;

/// <summary>A value an assembled statement binds at one of its placeholders, under one dialect or under all.</summary>
internal sealed record BoundHere(SqlBind Bind, string? Dialect, IReadOnlyList<string> Guards);

/// <summary>Writes the generated <c>PreparedStatement</c> of a unit.</summary>
internal static class PreparedStatementWriter
{
    private const string Statement = "global::Goodb.Abstractions.Querying.PreparedStatement";
    private const string DialectId = "global::Goodb.Abstractions.Providers.DialectId";

    /// <summary>
    /// Writes <c>var {variable} = new PreparedStatement(…)</c>. A statement whose text does not depend on the
    /// parameters is one literal per dialect; otherwise the generated code appends fragments fixed here.
    /// </summary>
    public static void Write(
        SourceWriter writer,
        string variable,
        SqlStatement statement,
        IReadOnlyList<SqlBind> binds,
        string session,
        IReadOnlyList<PolicedEntity> policed,
        bool locksRows,
        bool readsValues
    )
    {
        var initializer = SessionRequirements.Initializer(
            SessionRequirements.PolicedBy(statement, policed),
            SessionRequirements.CommandsOf(statement, policed),
            locksRows,
            readsValues,
            DuplicateKeyInitializer(statement)
        );

        if (IsConditional(statement))
        {
            WriteComposed(writer, variable, statement, binds, session, initializer);
        }
        else
        {
            WriteFixed(writer, variable, statement, binds, session, initializer);
        }
    }

    /// <summary>Whether the text depends on the parameters, so the generated code composes it.</summary>
    public static bool IsConditional(SqlStatement statement) =>
        DialectRenderers.All[0].Compose(statement, placeholders: true).Any(x => x.Guards.Count > 0);

    private static void WriteFixed(
        SourceWriter writer,
        string variable,
        SqlStatement statement,
        IReadOnlyList<SqlBind> binds,
        string session,
        string initializer
    )
    {
        writer.Line($"var {variable} = new {Statement}(");
        DialectSwitch.WriteStatementArg(writer, "    ", session + ".Dialect", statement, ",");
        writer.Line("    __writer =>").Line("    {");

        for (var i = 0; i < binds.Count; i++)
        {
            writer.Line(
                $"        __writer.{Method(binds[i])}({i + 1}, {BoundExpression.Of(binds[i], session)});"
            );
        }

        writer.Line($"    }}){initializer};");
    }

    private static void WriteComposed(
        SourceWriter writer,
        string variable,
        SqlStatement statement,
        IReadOnlyList<SqlBind> binds,
        string session,
        string initializer
    )
    {
        var dialects = writer
            .Renderers.Select(x =>
                (Renderer: x, Fragments: x.Compose(statement, placeholders: false))
            )
            .ToList();

        var values = new List<BoundHere>();

        writer.Line("var __sql = new global::System.Text.StringBuilder();");
        writer.Line("var __p = 0;");
        WritePlaceholderLocal(writer, session);

        var depths = dialects
            .SelectMany(x => x.Fragments)
            .Where(f => f.ConditionKeyword)
            .Select(f => f.ConditionDepth)
            .Distinct()
            .OrderBy(d => d)
            .ToList();

        foreach (var depth in depths)
        {
            writer.Line($"var {KeywordLocal(depth)} = \" WHERE \";");
        }

        // A dialect may have its pieces elsewhere, as where it computes values in a step of their own. Then the
        // command of each is composed apart.
        if (dialects.All(x => Shape(x.Fragments).SequenceEqual(Shape(dialects[0].Fragments))))
        {
            values.AddRange(WritePieces(writer, dialects, binds, session));
        }
        else
        {
            for (var i = 0; i < dialects.Count; i++)
            {
                var dialect = dialects[i].Renderer.EnumMember;

                writer.Open(
                    $"{(i == 0 ? "if" : "else if")} ({session}.Dialect == {DialectId}.{dialect})"
                );

                var bound = WritePieces(writer, [dialects[i]], binds, session);
                values.AddRange(bound.Select(x => x with { Dialect = dialect }));
                writer.Close();
            }
        }

        WriteValues(writer, variable, values, session, initializer);
    }

    // What decides which pieces are written, and when.
    private static IEnumerable<(string, bool, bool, bool, int, string, ConditionClause)> Shape(
        IReadOnlyList<SqlFragment> fragments
    ) =>
        fragments.Select(x =>
            (
                string.Join(",", x.Guards),
                x.ConditionKeyword,
                x.StartsConditions,
                x.Otherwise.Length > 0,
                x.ConditionDepth,
                string.Join(",", x.OtherwiseGuards),
                x.Clause
            )
        );

    // Writes the pieces of dialects that have them in the same places.
    private static List<BoundHere> WritePieces(
        SourceWriter writer,
        List<(ISqlDialectRenderer Renderer, IReadOnlyList<SqlFragment> Fragments)> dialects,
        IReadOnlyList<SqlBind> binds,
        string session
    )
    {
        var shape = dialects[0].Fragments;
        var values = new List<BoundHere>();
        var conditions = new Dictionary<int, int>();

        for (var i = 0; i < shape.Count; i++)
        {
            var index = i;
            var fragment = shape[i];
            var text = dialects.Select(x => (x.Renderer, x.Fragments[index].Text)).ToList();
            var guarded = fragment.Guards.Count > 0;
            var keyword = KeywordLocal(fragment.ConditionDepth);

            // The keyword is there already for the first 'WHERE' of each depth in the statement.
            if (fragment.StartsConditions)
            {
                var seen = conditions.TryGetValue(fragment.ConditionDepth, out var count)
                    ? count
                    : 0;

                conditions[fragment.ConditionDepth] = seen + 1;

                if (seen > 0 || fragment.Clause != ConditionClause.Where)
                {
                    var clauseKeyword =
                        fragment.Clause == ConditionClause.Having ? " HAVING " : " WHERE ";

                    writer.Line($"{keyword} = \"{clauseKeyword}\";");
                }
            }

            if (guarded)
            {
                writer.Open($"if ({Condition(fragment.Guards)})");

                if (fragment.ConditionKeyword)
                {
                    writer.Line($"__sql.Append({keyword});");
                    writer.Line($"{keyword} = \" AND \";");
                }
            }

            values.AddRange(WriteFragment(writer, text, binds, fragment.Guards, session));

            if (!guarded)
            {
                continue;
            }

            writer.Close();

            if (dialects.Any(x => x.Fragments[index].Otherwise.Length > 0))
            {
                var otherwise = dialects
                    .Select(x => (x.Renderer, x.Fragments[index].Otherwise))
                    .ToList();

                writer.Open(
                    fragment.OtherwiseGuards.Count > 0
                        ? $"else if ({Condition(fragment.OtherwiseGuards)})"
                        : "else"
                );

                WriteText(writer, otherwise, session);
                writer.Close();
            }
        }

        return values;
    }

    private static string KeywordLocal(int depth) =>
        depth == 0
            ? "__keyword"
            : "__keyword" + depth.ToString(System.Globalization.CultureInfo.InvariantCulture);

    // A dialect may write an operand twice, or its operands in another order. Where their placeholders differ, the
    // text and the values of each dialect are written apart, so that the values are bound as that text has them.
    private static List<BoundHere> WriteFragment(
        SourceWriter writer,
        List<(ISqlDialectRenderer Renderer, string Text)> dialects,
        IReadOnlyList<SqlBind> binds,
        IReadOnlyList<string> fragmentGuards,
        string session
    )
    {
        var numbers = dialects.Select(x => Placeholders(x.Text)).ToList();

        if (numbers.All(x => x.SequenceEqual(numbers[0])))
        {
            WriteText(writer, dialects, session);

            return
            [
                .. numbers[0]
                    .Select(x => new BoundHere(
                        binds[x - 1],
                        Dialect: null,
                        SqlFragment.MergeGuards(fragmentGuards, binds[x - 1].Guards)
                    )),
            ];
        }

        var values = new List<BoundHere>();

        for (var i = 0; i < dialects.Count; i++)
        {
            var dialect = dialects[i].Renderer.EnumMember;

            writer.Open(
                $"{(i == 0 ? "if" : "else if")} ({session}.Dialect == {DialectId}.{dialect})"
            );

            WriteText(writer, [dialects[i]], session);
            writer.Close();

            values.AddRange(
                numbers[i]
                    .Select(x => new BoundHere(
                        binds[x - 1],
                        dialect,
                        SqlFragment.MergeGuards(fragmentGuards, binds[x - 1].Guards)
                    ))
            );
        }

        return values;
    }

    private static void WriteValues(
        SourceWriter writer,
        string variable,
        IReadOnlyList<BoundHere> values,
        string session,
        string initializer
    )
    {
        writer.Open($"var {variable} = new {Statement}(__sql.ToString(), __writer =>");
        writer.Line("var __i = 0;");

        foreach (var (bind, dialect, guards) in values)
        {
            var write = $"__writer.{Method(bind)}(++__i, {BoundExpression.Of(bind, session)});";
            var conditions = new List<string>();

            if (dialect is not null)
            {
                conditions.Add($"{session}.Dialect == {DialectId}.{dialect}");
            }

            if (guards.Count > 0)
            {
                conditions.Add(Condition(guards));
            }

            writer.Line(
                conditions.Count > 0
                    ? $"if ({string.Join(" && ", conditions)}) {{ {write} }}"
                    : write
            );
        }

        writer.CloseWith($"}}){initializer};");
    }

    /// <summary>
    /// Writes <c>var {variable} = new PreparedStatement(…)</c> for one pre-rendered SQL text, binding every value of
    /// <paramref name="binds"/> with <paramref name="bindExpression"/> and <paramref name="bindMethod"/>.
    /// </summary>
    public static void WriteRendered(
        SourceWriter writer,
        string variable,
        string sql,
        SqlStatement statement,
        IReadOnlyList<SqlBind> binds,
        IReadOnlyList<PolicedEntity> policed,
        bool locksRows,
        bool readsValues,
        Func<SqlBind, string> bindMethod,
        Func<SqlBind, string> bindExpression,
        bool mapsDuplicateKey = true
    )
    {
        var initializer = SessionRequirements.Initializer(
            SessionRequirements.PolicedBy(statement, policed),
            SessionRequirements.CommandsOf(statement, policed),
            locksRows,
            readsValues,
            mapsDuplicateKey ? DuplicateKeyInitializer(statement) : null
        );

        writer.Line($"var {variable} = new {Statement}(");
        writer.RawArg("    ", sql, ",");
        writer.Line("    __writer =>").Line("    {");

        for (var i = 0; i < binds.Count; i++)
        {
            writer.Line(
                $"        __writer.{bindMethod(binds[i])}({i + 1}, {bindExpression(binds[i])});"
            );
        }

        writer.Line($"    }}){initializer};");
    }

    /// <summary>The method of the parameter writer that binds <paramref name="bind"/>.</summary>
    public static string Method(SqlBind bind) =>
        bind.Input switch
        {
            MapKeyInput => "WriteMapKey",
            MapValueInput => "WriteMapValue",
            _ => ValueCollectionType.Of(bind.Type.Name) is { } collection
                ? collection.IsMap
                    ? "WriteMap"
                    : "WriteArray"
                : bind.IsList
                    ? "WriteList"
                    : "Write",
        };

    // Text and bind numbers alternate between the markers.
    private static List<int> Placeholders(string text) =>
        [
            .. text.Split(SqlDialectRendererBase.Marker)
                .Where((_, i) => i % 2 == 1)
                .Select(x => int.Parse(x, System.Globalization.CultureInfo.InvariantCulture)),
        ];

    // Appends the text of each dialect, numbering the placeholders at run time. The dialects given bind alike.
    private static void WriteText(
        SourceWriter writer,
        List<(ISqlDialectRenderer Renderer, string Text)> dialects,
        string session
    )
    {
        var split = dialects
            .Select(x => (x.Renderer, Pieces: x.Text.Split(SqlDialectRendererBase.Marker)))
            .ToList();

        // Text and bind numbers alternate between the markers.
        for (var i = 0; i < split[0].Pieces.Length; i++)
        {
            if (i % 2 == 1)
            {
                writer.Line("__sql.Append(__Ph(++__p));");
                continue;
            }

            var index = i;
            var pieces = split.Select(x => (x.Renderer, Text: x.Pieces[index])).ToList();

            if (pieces.All(x => x.Text.Length == 0))
            {
                continue;
            }

            if (pieces.All(x => x.Text == pieces[0].Text))
            {
                writer.Line($"__sql.Append({Literal(pieces[0].Text)});");
                continue;
            }

            writer.Line($"__sql.Append({session}.Dialect switch");
            writer.Line("{");

            foreach (var (renderer, text) in pieces)
            {
                writer.Line($"    {DialectId}.{renderer.EnumMember} => {Literal(text)},");
            }

            writer.Line(Unsupported(writer, session));
            writer.Line("});");
        }
    }

    private static void WritePlaceholderLocal(SourceWriter writer, string session)
    {
        writer.Line($"string __Ph(int n) => {session}.Dialect switch");
        writer.Line("{");

        foreach (var renderer in writer.Renderers)
        {
            writer.Line(
                $"    {DialectId}.{renderer.EnumMember} => {DynamicPlaceholder.Of(renderer, "n")},"
            );
        }

        writer.Line(Unsupported(writer, session));
        writer.Line("};");
    }

    internal static string Condition(IReadOnlyList<string> guards) =>
        string.Join(" && ", guards.Select(x => MethodScope.Identifier(x) + " != null"));

    private static string Unsupported(SourceWriter writer, string session) =>
        "    " + DialectSwitch.DefaultArm(writer, session + ".Dialect");

    private static string Literal(string text) => SymbolDisplay.FormatLiteral(text, quote: true);

    private static string? DuplicateKeyInitializer(SqlStatement statement)
    {
        if (
            statement is not InsertStatement insert
            || !ListUpsertDuplicates.MapsCardinalityOnPostgreSql(insert)
        )
        {
            return null;
        }

        var target = insert.OnConflict!.ListTarget!;
        var list = MethodScope.Identifier(target.Parameter);
        var members = string.Join(", ", target.Members.Select(Literal));

        return $"{list}.Count > 1 ? static __cause => new global::Goodb.Abstractions.Sessions.DuplicateKeyInListException("
            + $"{Literal(target.Entity)}, new[] {{ {members} }}, position: null, parameter: nameof({list}), innerException: __cause) : null";
    }
}
