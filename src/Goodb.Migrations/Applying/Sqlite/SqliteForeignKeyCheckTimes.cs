using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Applying.Sqlite;

/// <summary>
/// When SQLite checks each foreign key of a table (097), which <c>PRAGMA foreign_key_list</c> does not say. It is read
/// from the statement of the table, whatever else a key says there: <see cref="SqliteTableDefinition"/> leaves out the
/// keys that it does not understand whole.
/// </summary>
internal sealed class SqliteForeignKeyCheckTimes
{
    private readonly List<WrittenKey> _keys;

    private SqliteForeignKeyCheckTimes(List<WrittenKey> keys) => _keys = keys;

    /// <summary>When the key over those columns to that table is checked.</summary>
    public ForeignKeyCheckTime Of(string target, IReadOnlyList<ForeignKeyColumn> columns)
    {
        var found = _keys.Where(x => x.Is(target, columns)).ToList();

        // Of two that are one but for this, the one that each statement checks is what a write meets.
        return found.Count > 0 && found.All(x => x.CheckTime == ForeignKeyCheckTime.Commit)
            ? ForeignKeyCheckTime.Commit
            : ForeignKeyCheckTime.Statement;
    }

    public static SqliteForeignKeyCheckTimes Read(string sql)
    {
        var tokens = SqliteToken.Of(sql);
        var open = tokens?.FindIndex(x => x.Is("(")) ?? -1;

        if (tokens is null || open < 0)
        {
            return new SqliteForeignKeyCheckTimes([]);
        }

        var close = SqliteTableDefinition.Closing(tokens, open);

        return new SqliteForeignKeyCheckTimes([
            .. SqliteTableDefinition
                .Elements(tokens, open + 1, close < 0 ? tokens.Count : close)
                .SelectMany(KeysOf),
        ]);
    }

    // A column may refer to several tables, each in a clause of its own.
    private static IEnumerable<WrittenKey> KeysOf(List<SqliteToken> element)
    {
        var outside = OutsideParentheses(element).ToList();
        var starts = outside.Where(x => element[x].Is("references")).ToList();

        for (var i = 0; i < starts.Count; i++)
        {
            var start = starts[i];
            var end = i + 1 < starts.Count ? starts[i + 1] : element.Count;

            if (start + 1 >= end)
            {
                continue;
            }

            var clause = outside.Where(x => x > start && x < end).Select(x => element[x]).ToList();

            yield return new WrittenKey(
                ColumnsOf(element, start),
                element[start + 1].ToString(),
                NamesAt(element, start + 2),
                IsPutOff(clause) ? ForeignKeyCheckTime.Commit : ForeignKeyCheckTime.Statement
            );
        }
    }

    private static IReadOnlyList<string> ColumnsOf(List<SqliteToken> element, int references)
    {
        // The nearest one: SQLite takes two rules of a table with no comma between them.
        var key = element.FindLastIndex(references - 1, references, x => x.Is("foreign"));

        // FOREIGN KEY (…) of the table, or the column that the clause is of.
        return key >= 0 && key + 1 < references && element[key + 1].Is("key")
            ? NamesAt(element, key + 2)
            : [element[0].ToString()];
    }

    // The names in the parentheses at a place; none where there are none.
    private static IReadOnlyList<string> NamesAt(List<SqliteToken> element, int at)
    {
        if (at >= element.Count || !element[at].Is("("))
        {
            return [];
        }

        var close = SqliteTableDefinition.Closing(element, at);

        return close < 0
            ? []
            :
            [
                .. element
                    .GetRange(at + 1, close - at - 1)
                    .Where(x => !x.Is(","))
                    .Select(x => x.ToString()),
            ];
    }

    private static bool IsPutOff(List<SqliteToken> clause)
    {
        var at = clause.FindIndex(x => x.Is("deferrable"));

        return at >= 0
            && (at == 0 || !clause[at - 1].Is("not"))
            && at + 2 < clause.Count
            && clause[at + 1].Is("initially")
            && clause[at + 2].Is("deferred");
    }

    private static IEnumerable<int> OutsideParentheses(List<SqliteToken> element)
    {
        var depth = 0;

        for (var i = 0; i < element.Count; i++)
        {
            if (element[i].Is(")"))
            {
                depth--;
            }
            else if (element[i].Is("("))
            {
                depth++;
            }
            else if (depth == 0)
            {
                yield return i;
            }
        }
    }

    /// <summary>A key as the statement writes it, its names folded.</summary>
    private sealed record WrittenKey(
        IReadOnlyList<string> Columns,
        string Target,
        IReadOnlyList<string> Referenced,
        ForeignKeyCheckTime CheckTime
    )
    {
        // One written without the columns of its target is over the primary key, whose columns the pragma gives.
        public bool Is(string target, IReadOnlyList<ForeignKeyColumn> columns) =>
            Target == SqliteNameComparer.Fold(target)
            && Columns.SequenceEqual(columns.Select(x => SqliteNameComparer.Fold(x.Column)))
            && (
                Referenced.Count == 0
                || Referenced.SequenceEqual(
                    columns.Select(x => SqliteNameComparer.Fold(x.Referenced))
                )
            );
    }
}
