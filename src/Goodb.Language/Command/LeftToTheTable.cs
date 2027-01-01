using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Query;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// Leaves to the <c>DEFAULT</c> of the table what the schema gives an insert (125), but for what no table has a
/// <c>DEFAULT</c> for, and for what the statement has to know itself: it would else look for a row by one value while the
/// table wrote another.
/// </summary>
internal static class LeftToTheTable
{
    /// <summary>
    /// The statement of an insert, without the columns that are left to the table.
    /// </summary>
    /// <param name="statement">The insert with every value written.</param>
    /// <param name="command">The command it is of.</param>
    /// <param name="root">The entity it writes.</param>
    /// <param name="convention">The naming convention.</param>
    /// <param name="translated">What the command translates to.</param>
    public static InsertStatement From(
        InsertStatement statement,
        CommandModel command,
        CatalogEntity root,
        NamingConvention convention,
        TranslatedCommand translated
    )
    {
        var known = new HashSet<string>(
            translated.KnownColumns.Concat(ReadByConflict(statement, command, translated)),
            StringComparer.Ordinal
        );

        var left = translated
            .Omitted.BySchema.Where(x => x.Fill == MemberFill.Default && x.Default?.Session is null)
            .Select(x => (Member: x, Column: EntityColumns.ValueColumn(x, convention)))
            .Where(x => !known.Contains(x.Column))
            .ToDictionary(x => x.Column, x => x.Member, StringComparer.Ordinal);

        if (left.Count == 0)
        {
            return statement;
        }

        var values = statement
            .Columns.Zip(statement.Values, (column, value) => new SqlAssignment(column, value))
            .ToList();

        var written = values.Where(x => !left.ContainsKey(x.Column)).ToList();

        return statement with
        {
            Columns = [.. written.Select(x => x.Column)],
            Values = [.. written.Select(x => x.Value)],
            OrderByItem = statement.OrderByItem is { } ordered
                ? ordered with
                {
                    ToldApartBy = [.. ordered.ToldApartBy.Where(x => !left.ContainsKey(x.Column))],
                }
                : null,
            HasTableCall = left.Values.Any(x => x.Default?.Call is not null),
            RowNumber =
                EntityColumns.SingleKey(root.Model) is { } key
                && SqliteRenderer.NumbersRows(key.DslType)
                    ? values.FirstOrDefault(x =>
                        left.TryGetValue(x.Column, out var member) && member == key
                    )
                    : null,
        };
    }

    // What tells the row that is there, and the items of a list from each other, before a row is written.
    private static IEnumerable<string> ReadByConflict(
        InsertStatement statement,
        CommandModel command,
        TranslatedCommand translated
    )
    {
        var isOfList = command.Rows is not null;

        IEnumerable<string> key =
            isOfList || command.Conflict is { KeepsRefusedRow: true } ? translated.ConflictKey : [];

        // The rows of a list are held to the condition of the index before they are written.
        var condition =
            isOfList
            && command.Conflict is { IsUpdate: true }
            && statement.OnConflict?.Condition is { } read
                ? ColumnsOf(read, statement.Columns)
                : [];

        return [.. key, .. condition, .. JoinedBack(statement)];
    }

    // What a constant tells of two items is the same of both; a function may give each another value.
    private static IEnumerable<string> JoinedBack(InsertStatement statement) =>
        statement.OrderByItem is { } ordered
            ? ordered
                .JoinKey.Select(x => x.Column)
                .Concat(
                    ordered.ToldApartBy.Select(x => x.Column).Where(x => IsComputed(statement, x))
                )
            : [];

    private static bool IsComputed(InsertStatement statement, string column) =>
        statement
            .Columns.Zip(statement.Values, (name, value) => (name, value))
            .Any(x => x.name == column && x.value is ComputedValue);

    private static IReadOnlyList<string> ColumnsOf(
        CheckCondition condition,
        IReadOnlyList<string> all
    ) =>
        condition switch
        {
            BoundCondition x => [x.Column.Column],
            OneOfCondition x => [x.Column.Column],
            LengthCondition x => [x.Column.Column],
            ExpressionCondition x => ColumnsOf(x.Expression),
            // Nothing here reads the SQL of an author.
            _ => all,
        };

    private static List<string> ColumnsOf(SqlExpr expression)
    {
        var columns = new List<string>();

        new SqlRewriter(x =>
        {
            columns.Add(x.Column);

            return x;
        })
        {
            ReplacesColumnsOfNoSource = true,
        }.Rewrite(expression);

        return columns;
    }
}
