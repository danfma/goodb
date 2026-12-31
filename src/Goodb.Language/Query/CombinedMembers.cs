using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>Matches what several queries select by name, and says the type of each member of the row they give (098).</summary>
internal sealed class CombinedMembers(UnitScope scope, PlanningContext context)
{
    private static readonly string[] Ordinals = ["first", "second", "third", "fourth", "fifth"];

    /// <summary>
    /// The members of the row, in the order of the first query, with the literals of each query written as their type; or
    /// <see langword="null"/> after reporting what does not match.
    /// </summary>
    public IReadOnlyList<PropertyModel>? Match(IReadOnlyList<PlannedQueryRows> queries)
    {
        if (!AreNamedOnce(queries) || !HaveTheSameNames(queries))
        {
            return null;
        }

        // The names first: a literal is replaced in its query once its type is known.
        var names = queries[0].Values.Select(x => x.Name).ToList();

        var members = names.Select(x => MemberOf(x, queries)).OfType<PropertyModel>().ToList();

        return members.Count == names.Count ? members : null;
    }

    // SQLite does not tell 'day' from 'Day', and neither does the record that they are members of.
    private bool AreNamedOnce(IReadOnlyList<PlannedQueryRows> queries)
    {
        var repeated = queries
            .SelectMany(x => x.Values.GroupBy(y => Naming.ToPascalCase(y.Name).ToUpperInvariant()))
            .Where(x => x.Count() > 1)
            .ToList();

        foreach (var group in repeated)
        {
            var second = group.ElementAt(1);

            context.Report(
                DiagnosticDescriptors.InvalidSourceQuery,
                second.Member.Location,
                $"two members have the name '{second.Name}'; write another name before '='"
            );
        }

        return repeated.Count == 0;
    }

    private bool HaveTheSameNames(IReadOnlyList<PlannedQueryRows> queries)
    {
        var names = queries.SelectMany(x => x.Values).Select(x => x.Name).Distinct().ToList();

        var lacking = queries
            .SelectMany(
                (query, i) =>
                    names
                        .Where(x => query.Values.All(y => y.Name != x))
                        .Select(x => (Query: query, Index: i, Name: x))
            )
            .ToList();

        foreach (var (query, index, name) in lacking)
        {
            Report(
                query.Query.Location,
                $"{Named(index)} has no member '{name}', which another one has; write '{name} = null' in its 'select', or a value"
            );
        }

        return lacking.Count == 0;
    }

    private PropertyModel? MemberOf(string name, IReadOnlyList<PlannedQueryRows> queries)
    {
        var sides = queries.Select(x => x.Values.First(y => y.Name == name)).ToList();

        if (sides.All(x => x.IsNull))
        {
            Report(
                sides[0].Member.Location,
                sides.Count == 1
                    ? $"'{name}' is 'null', and no other query gives it a type"
                    : $"'{name}' is 'null' in every query, so nothing gives it a type; write a value in one of them, or leave it out"
            );

            return null;
        }

        return
            CommonOf(sides) is { Value: var common } && Settle(name, queries, common) is { } values
            ? PropertyOf(name, common, values, sides)
            : null;
    }

    // The value of the type that all the sides have or are converted to; null after reporting two that have none. The
    // literals are read last: each takes the type of the others where it is a value of it, as beside '??' and ':'.
    private Side? CommonOf(List<SelectedValue> sides)
    {
        var typed = (Side?)null;

        foreach (var index in Enumerable.Range(0, sides.Count).OrderBy(x => sides[x].Value is null))
        {
            var side = sides[index];

            if (side.IsNull)
            {
                continue;
            }

            if (
                (side.Value ?? Tried(side, TypeBesideLiteral(typed))) is not { } value
                || Combined(typed, new Side(value, index), side) is not { } next
            )
            {
                return null;
            }

            typed = next;
        }

        return typed;
    }

    // Beside other literals one says its own type, so that two that do not match are told so in either order.
    private static GoodbType? TypeBesideLiteral(Side? typed) =>
        typed is { Value.IsLiteral: false } ? typed.Value.Type : null;

    // Writes the literals now that the type is known, and returns the value of each query, null for 'null'.
    private List<Operand?>? Settle(
        string name,
        IReadOnlyList<PlannedQueryRows> queries,
        Operand common
    )
    {
        var values = new List<Operand?>();

        foreach (var query in queries)
        {
            var index = query.Values.FindIndex(x => x.Name == name);
            var side = query.Values[index];

            if (side is { Value: null, IsNull: false })
            {
                if (Written(side, common.Type) is not { } written)
                {
                    return null;
                }

                side = side with { Value = written };
                query.Values[index] = side;
            }

            values.Add(side.Value);
        }

        return values;
    }

    private Operand? Written(SelectedValue literal, GoodbType? type) =>
        literal.Member.Value.Unwrapped is LiteralExpression { Kind: LiteralKind.Number }
            ? new PredicateTranslator(scope).Hinted(literal.Member.Value, type)
            : new PredicateTranslator(scope).Translate(literal.Member.Value, type);

    // Without a trace: a value that is bound and not written would be a parameter of no type.
    private Operand? Tried(SelectedValue literal, GoodbType? type)
    {
        var checkpoint = scope.Checkpoint();
        var value = Written(literal, type);
        scope.Forget(checkpoint);

        return value;
    }

    // The first two of different types are said, at the second one.
    private Side? Combined(Side? before, Side side, SelectedValue selected)
    {
        if (before is not { } known)
        {
            return side;
        }

        var (one, other) = (known.Value, side.Value);

        if (one.Type.WiderWith(other.Type) is not { } type)
        {
            Report(
                selected.Member.Location,
                $"'{selected.Name}' is {one.TypeName} in {Named(known.Query)} and {other.TypeName} in {Named(side.Query)}, which are not one type"
            );

            return null;
        }

        var converted = Operand.CSharpOfEither(one, other, type);

        var isSame = Equals(
            StoredColumn.TypeOf(one.Sql, one.Type),
            StoredColumn.TypeOf(other.Sql, other.Type)
        );

        return new Side(
            new Operand(
                isSame ? one.Sql : new NullExpr(),
                type,
                one.Member?.IsValueCollection == true ? one.Member : null
            )
            {
                Converted = converted,
                IsLiteral = one.IsLiteral && other.IsLiteral,
            },
            type == one.Type ? known.Query : side.Query
        );
    }

    private PropertyModel? PropertyOf(
        string name,
        Operand common,
        List<Operand?> values,
        List<SelectedValue> sides
    )
    {
        var clrType =
            common.CSharp?.TypeName
            ?? (TypeMap.TryMap(common.Type, out var mapped) ? mapped : common.Member?.ClrType);

        // The parser says that there is no such type.
        if (clrType is null)
        {
            context.IsUnreadable = true;

            return null;
        }

        var isNullable = values.Any(x => x is not { CanBeNull: false });
        var written = sides[0].Member.Location;
        var declared = DeclarationOf(name, written, values[0]);

        if (declared == written)
        {
            context.Names?.Describe(written, common.TypeName + (isNullable ? "?" : string.Empty));
        }

        return new PropertyModel(
            name,
            common.Type,
            clrType,
            IsNullable: isNullable,
            IsPrimary: false,
            IsConcurrency: false,
            NameOverride: name,
            NameLocation: declared
        )
        {
            CSharp = common.CSharp,
            Place = common.Type.IsCollection ? CollectionStorage.Column : null,
            ColumnType = StoredColumn.Of(common.Sql)?.ColumnType,
        };
    }

    // A member with a name of its own is declared where that is written, and any other is the member that it reads.
    private LocationInfo DeclarationOf(string name, LocationInfo written, Operand? value) =>
        context.Names?.StartingAt(written.FilePath, written.TextSpan.Start) switch
        {
            { Kind: NameKind.Member or NameKind.ResultMember, Declaration: { } declaration } =>
                declaration,
            _ => value?.Member is { NameLocation: { } origin } read && read.Name == name
                ? origin
                : written,
        };

    private void Report(LocationInfo location, string problem) =>
        context.Report(DiagnosticDescriptors.UnmatchedQueryMembers, location, problem);

    private static string Named(int index) =>
        index < Ordinals.Length
            ? $"the {Ordinals[index]} query"
            : "query " + (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The value of a member so far, and the query that gave it its type.</summary>
    private sealed record Side(Operand Value, int Query);
}
