using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Schema;
using Goodb.SourceGeneration.Schema.Policies;
using Microsoft.CodeAnalysis.CSharp;

namespace Goodb.SourceGeneration.Emit;

/// <summary>A value that a composed statement binds at one of its placeholders, and when.</summary>
internal sealed record BoundHere(SqlBind Bind, EquatableArray<string> Guards);

/// <summary>Writes the generated <c>SqlStatement</c> of a unit.</summary>
internal static class SqlStatementWriter
{
    private const string Statement = "global::Goodb.Abstractions.Querying.SqlStatement";

    /// <summary>
    /// Writes <c>var {variable} = new SqlStatement(…)</c>. A statement whose text does not depend on the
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
            SessionRequirements.PolicedViewsOf(statement, policed),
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
        DialectRenderers.All[0].Compose(statement, placeholders: true).Any(x => x.IsConditional);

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

        DialectSwitch.WriteStatementArg(
            writer,
            "    ",
            session + ".Dialect",
            statement,
            ",",
            isAdmitted: true
        );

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
        if (writer.Renderers is [var only])
        {
            var fragments = only.Compose(statement, placeholders: false);
            var values = WriteText(writer, only, fragments, binds, ValueCondition);

            WriteValues(writer, variable, "__sql.ToString()", values, session, initializer);

            return;
        }

        WriteComposedApart(writer, variable, statement, binds, session, initializer);
    }

    // Each database composes its text in its own file, told which optional parameters have a value.
    private static void WriteComposedApart(
        SourceWriter writer,
        string variable,
        SqlStatement statement,
        IReadOnlyList<SqlBind> binds,
        string session,
        string initializer
    )
    {
        var texts = writer.Texts!;

        var dialects = writer
            .Renderers.Select(x =>
            {
                var fragments = x.Compose(statement, placeholders: false);
                var body = new SourceWriter();
                var values = WriteText(body, x, fragments, binds, FlagCondition);

                return (Renderer: x, Fragments: fragments, Values: values);
            })
            .ToList();

        var guards = dialects
            .SelectMany(x => x.Fragments)
            .SelectMany(x => x.Parameters)
            .Distinct()
            .ToList();

        var name = texts.AddComposed(
            writer.Unit,
            [.. guards.Select(MethodScope.Identifier)],
            (body, renderer) =>
            {
                WriteText(
                    body,
                    renderer,
                    dialects.Single(x => x.Renderer == renderer).Fragments,
                    binds,
                    FlagCondition
                );

                body.Line("return __sql.ToString();");
            }
        );

        var chosen = texts.Of(session + ".Dialect");
        var text = $"{chosen}.{name}({string.Join(", ", guards.Select(x => ValueCondition([x])))})";
        var first = dialects[0].Values;

        if (dialects.All(x => x.Values.SequenceEqual(first)))
        {
            WriteValues(writer, variable, text, first, session, initializer);

            return;
        }

        // A database may write an operand twice, or its operands in another order, and binds them as its text has them.
        var distinct = dialects.SelectMany(x => x.Values).Distinct().ToList();

        var order = texts.AddOrder(
            writer.Unit,
            renderer =>
                dialects.Single(x => x.Renderer == renderer).Values.Select(x => distinct.IndexOf(x))
        );

        writer.Open($"var {variable} = new {Statement}({text}, __writer =>");
        writer.Line("var __i = 0;");
        writer.Open($"foreach (var __value in {chosen}.{order})");
        writer.Open("switch (__value)");

        for (var i = 0; i < distinct.Count; i++)
        {
            writer.Line($"case {i}: {WriteOf(distinct[i], session)} break;");
        }

        writer.Close().Close();
        writer.CloseWith($"}}){initializer};");
    }

    // Writes the lines that leave the text in '__sql', and gives the values of its placeholders.
    private static List<BoundHere> WriteText(
        SourceWriter writer,
        ISqlDialectRenderer renderer,
        IReadOnlyList<SqlFragment> fragments,
        IReadOnlyList<SqlBind> binds,
        Func<IReadOnlyList<string>, string> condition
    )
    {
        writer.Line("var __sql = new global::System.Text.StringBuilder();");
        writer.Line("var __p = 0;");
        writer.Line($"static string __Ph(int n) => {DynamicPlaceholder.Of(renderer, "n")};");

        var depths = fragments
            .Where(f => f.ConditionKeyword)
            .Select(f => f.ConditionDepth)
            .Distinct()
            .OrderBy(d => d);

        foreach (var depth in depths)
        {
            writer.Line($"var {KeywordLocal(depth)} = \" WHERE \";");
        }

        return WritePieces(writer, fragments, binds, condition);
    }

    private static List<BoundHere> WritePieces(
        SourceWriter writer,
        IReadOnlyList<SqlFragment> fragments,
        IReadOnlyList<SqlBind> binds,
        Func<IReadOnlyList<string>, string> condition
    )
    {
        var values = new List<BoundHere>();
        var conditions = new Dictionary<int, int>();

        foreach (var fragment in fragments)
        {
            var guarded = fragment.IsConditional;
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
                    writer.Line($"{keyword} = \"{ConditionKeywords.Opening(fragment.Clause)}\";");
                }
            }

            if (guarded)
            {
                writer.Open($"if ({Condition(fragment, condition)})");

                if (fragment.ConditionKeyword)
                {
                    writer.Line($"__sql.Append({keyword});");
                    writer.Line($"{keyword} = \" AND \";");
                }
            }

            WritePiece(writer, fragment.Text);

            values.AddRange(
                Placeholders(fragment.Text)
                    .Select(x => new BoundHere(
                        binds[x - 1],
                        new EquatableArray<string>([
                            .. SqlFragment.MergeGuards(fragment.Guards, binds[x - 1].Guards),
                        ])
                    ))
            );

            if (!guarded)
            {
                continue;
            }

            writer.Close();

            if (fragment.Otherwise.Length > 0)
            {
                writer.Open(
                    fragment.OtherwiseGuards.Count > 0
                        ? $"else if ({condition(fragment.OtherwiseGuards)})"
                        : "else"
                );

                WritePiece(writer, fragment.Otherwise);
                writer.Close();
            }
        }

        return values;
    }

    // What has to be there for a piece: every parameter of its own, and enough of the clauses that it asks for.
    private static string Condition(
        SqlFragment fragment,
        Func<IReadOnlyList<string>, string> condition
    )
    {
        if (fragment.Among is not { } among)
        {
            return condition(fragment.Guards);
        }

        var clauses = among.Clauses.Select(x => $"({condition(x)})").Distinct().ToList();

        var enough =
            among.Least == 1
                ? "(" + string.Join(" || ", clauses) + ")"
                : string.Join(" + ", among.Clauses.Select(x => $"({condition(x)} ? 1 : 0)"))
                    + $" >= {among.Least}";

        return fragment.Guards.Count == 0 ? enough : $"{condition(fragment.Guards)} && {enough}";
    }

    private static string KeywordLocal(int depth) =>
        depth == 0
            ? "__keyword"
            : "__keyword" + depth.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static void WriteValues(
        SourceWriter writer,
        string variable,
        string text,
        IReadOnlyList<BoundHere> values,
        string session,
        string initializer
    )
    {
        writer.Open($"var {variable} = new {Statement}({text}, __writer =>");
        writer.Line("var __i = 0;");

        foreach (var value in values)
        {
            writer.Line(WriteOf(value, session));
        }

        writer.CloseWith($"}}){initializer};");
    }

    private static string WriteOf(BoundHere value, string session)
    {
        var write =
            $"__writer.{Method(value.Bind)}(++__i, {BoundExpression.Of(value.Bind, session)});";

        return value.Guards.Count > 0
            ? $"if ({ValueCondition(value.Guards)}) {{ {write} }}"
            : write;
    }

    /// <summary>
    /// Writes <c>var {variable} = new SqlStatement(…)</c> for one pre-rendered SQL text, binding every value of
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
            SessionRequirements.PolicedViewsOf(statement, policed),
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

    // Appends a text, numbering its placeholders at run time.
    private static void WritePiece(SourceWriter writer, string text)
    {
        var pieces = text.Split(SqlDialectRendererBase.Marker);

        // Text and bind numbers alternate between the markers.
        for (var i = 0; i < pieces.Length; i++)
        {
            if (i % 2 == 1)
            {
                writer.Line("__sql.Append(__Ph(++__p));");
            }
            else if (pieces[i].Length > 0)
            {
                writer.Line($"__sql.Append({Literal(pieces[i])});");
            }
        }
    }

    internal static string ValueCondition(IReadOnlyList<string> guards) =>
        string.Join(" && ", guards.Select(x => MethodScope.Identifier(x) + " != null"));

    private static string FlagCondition(IReadOnlyList<string> guards) =>
        string.Join(" && ", guards.Select(MethodScope.Identifier));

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
