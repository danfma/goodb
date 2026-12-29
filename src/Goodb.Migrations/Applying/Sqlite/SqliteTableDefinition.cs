using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Applying.Sqlite;

internal enum SqliteRuleKind
{
    PrimaryKey,
    Unique,
    Check,
    ForeignKey,
}

/// <summary>A constraint of a table, wherever the statement writes it.</summary>
/// <param name="Kind">What kind.</param>
/// <param name="Name">Its name, or null.</param>
/// <param name="Columns">The columns it is over, folded; none for a check.</param>
/// <param name="Target">The table and column a foreign key refers to, folded.</param>
/// <param name="Expression">The condition of a check.</param>
/// <param name="DeleteRule">The <c>ON DELETE</c> action of a foreign key (048, 084).</param>
internal sealed record SqliteRule(
    SqliteRuleKind Kind,
    string? Name,
    IReadOnlyList<string> Columns,
    string? Target = null,
    string? Expression = null,
    ForeignKeyDeleteRule DeleteRule = ForeignKeyDeleteRule.None
)
{
    /// <summary>The words of the statement for it, where it may turn out not to be understood.</summary>
    public string Written { get; init; } = string.Empty;

    /// <summary>The foreign key without its delete rule, to match an adopted key whose rule is now declared (084).</summary>
    public string ForeignKeyIdentity => $"foreign key ({string.Join(",", Columns)}) to {Target}";

    /// <summary>What it holds a row to; the name counts for a check alone (031, "SQLite").</summary>
    public string Says =>
        Kind switch
        {
            SqliteRuleKind.Check => $"check {Name} ({Expression})",
            SqliteRuleKind.ForeignKey => ForeignKeyIdentity
                + DeleteRule switch
                {
                    ForeignKeyDeleteRule.Delete => " on delete cascade",
                    ForeignKeyDeleteRule.Null => " on delete set null",
                    _ => string.Empty,
                },
            _ => $"{Kind} ({string.Join(",", Columns)})",
        };
}

/// <summary>What a statement says of a column, its constraints apart.</summary>
internal sealed record SqliteColumnFacts(
    string Name,
    string Type,
    bool IsNotNull,
    string? Default,
    string? Collation,
    bool IsNumbered
);

/// <summary>
/// A <c>CREATE TABLE</c> taken apart, so that the table of a database can be compared with the one that the migrations
/// give. What it cannot take apart is in <see cref="Unknown"/>: a rebuild would lose it.
/// </summary>
internal sealed class SqliteTableDefinition
{
    private static readonly string[] ColumnClauses =
    [
        "constraint",
        "primary",
        "not",
        "null",
        "unique",
        "check",
        "default",
        "collate",
        "references",
        "generated",
        "as",
    ];

    private readonly List<SqliteColumnFacts> _columns = [];
    private readonly List<SqliteRule> _rules = [];
    private readonly List<string> _unknown = [];

    private SqliteTableDefinition() { }

    public IReadOnlyList<SqliteColumnFacts> Columns => _columns;

    public IReadOnlyList<SqliteRule> Rules => _rules;

    /// <summary>What the statement holds that is none of the above.</summary>
    public IReadOnlyList<string> Unknown => _unknown;

    /// <summary>
    /// This table as compared with the one that the migrations declare: a key with an <c>ON DELETE</c> action is
    /// understood only where the migrations have it (048, 084), or where the migration being applied declares a rule
    /// for that key.
    /// </summary>
    public SqliteTableDefinition Against(
        SqliteTableDefinition declared,
        SqliteTableDefinition? becoming = null
    )
    {
        var expected = declared
            .Rules.Where(x => x.DeleteRule != ForeignKeyDeleteRule.None)
            .Select(x => x.Says)
            .ToList();

        var expectedAfter = (becoming?.Rules ?? [])
            .Where(x => x.DeleteRule != ForeignKeyDeleteRule.None)
            .Select(x => x.Says)
            .ToList();

        var replacedKeys = ReplacedForeignKeys(declared, becoming);

        var undeclared = _rules
            .Where(x =>
                x.DeleteRule != ForeignKeyDeleteRule.None
                && !expected.Remove(x.Says)
                && !expectedAfter.Remove(x.Says)
                && !replacedKeys.Remove(x.ForeignKeyIdentity)
            )
            .ToList();

        var definition = new SqliteTableDefinition();

        definition._columns.AddRange(_columns);
        definition._rules.AddRange(_rules.Where(x => !undeclared.Any(y => ReferenceEquals(x, y))));
        definition._unknown.AddRange(_unknown);
        definition._unknown.AddRange(undeclared.Select(x => x.Written));

        return definition;
    }

    // Foreign keys whose delete rule is explicitly declared by the migration being applied (different from what
    // earlier migrations declared): replacing an adopted ON DELETE rule on those keys is intentional, whereas an
    // unrelated rebuild still refuses with ORM249 so no adopted rule is silently lost (084).
    internal static List<string> ReplacedForeignKeys(
        SqliteTableDefinition declared,
        SqliteTableDefinition? becoming
    )
    {
        if (becoming is null)
        {
            return [];
        }

        var declaredKeys = declared.Rules.Where(x => x.Kind == SqliteRuleKind.ForeignKey).ToList();

        var replaced = new List<string>();

        foreach (var next in becoming.Rules.Where(x => x.DeleteRule != ForeignKeyDeleteRule.None))
        {
            var priorIndex = declaredKeys.FindIndex(x =>
                x.ForeignKeyIdentity == next.ForeignKeyIdentity
            );

            if (priorIndex < 0)
            {
                continue;
            }

            if (declaredKeys[priorIndex].DeleteRule != next.DeleteRule)
            {
                replaced.Add(next.ForeignKeyIdentity);
            }

            declaredKeys.RemoveAt(priorIndex);
        }

        return replaced;
    }

    public static SqliteTableDefinition Of(string sql)
    {
        var definition = new SqliteTableDefinition();
        var tokens = SqliteToken.Of(sql);
        var open = tokens?.FindIndex(x => x.Is("(")) ?? -1;

        if (tokens is null || open < 0 || tokens.Take(open).Any(x => x.Is("virtual")))
        {
            definition._unknown.Add(sql);

            return definition;
        }

        var close = Closing(tokens, open);

        if (close < 0 || close != tokens.Count - 1)
        {
            // As WITHOUT ROWID or STRICT.
            definition._unknown.Add(close < 0 ? sql : string.Join(" ", tokens.Skip(close + 1)));
        }

        foreach (var element in Elements(tokens, open + 1, close < 0 ? tokens.Count : close))
        {
            definition.Read(new Cursor(element));
        }

        return definition;
    }

    private void Read(Cursor element)
    {
        var name = element.Take("constraint") ? element.Next()?.ToString() : null;

        if (element.Peek is { Kind: SqliteTokenKind.Word } first && IsOfTheTable(first))
        {
            ReadRule(element, name);
        }
        else if (name is null)
        {
            ReadColumn(element);
        }
        else
        {
            _unknown.Add(element.Text);
        }
    }

    private static bool IsOfTheTable(SqliteToken token) =>
        token.Is("primary") || token.Is("unique") || token.Is("check") || token.Is("foreign");

    // A constraint of the table: PRIMARY KEY (…), UNIQUE (…), CHECK (…) or FOREIGN KEY (…) REFERENCES t (c).
    private void ReadRule(Cursor element, string? name)
    {
        var rule =
            element.Take("primary") && element.Take("key")
                ? Named(SqliteRuleKind.PrimaryKey, name, element.Names())
            : element.Take("unique") ? Named(SqliteRuleKind.Unique, name, element.Names())
            : element.Take("check") && element.Group() is { } condition
                ? new SqliteRule(SqliteRuleKind.Check, name, [], Expression: condition)
            : element.Take("foreign") && element.Take("key") && element.Names() is { } columns
                ? References(element, name, columns)
            : null;

        if (rule is null || !element.IsAtEnd)
        {
            _unknown.Add(element.Text);

            return;
        }

        _rules.Add(rule with { Written = element.Text });
    }

    private static SqliteRule? Named(
        SqliteRuleKind kind,
        string? name,
        IReadOnlyList<string>? columns
    ) => columns is null ? null : new SqliteRule(kind, name, columns);

    private static SqliteRule? References(
        Cursor element,
        string? name,
        IReadOnlyList<string> columns
    )
    {
        if (!element.Take("references") || element.Next() is not { } table)
        {
            return null;
        }

        if (element.Names() is not { } referred)
        {
            return null;
        }

        if (DeleteRuleOf(element) is not { } deleteRule)
        {
            return null;
        }

        return new SqliteRule(
            SqliteRuleKind.ForeignKey,
            name,
            columns,
            Target: $"{table} ({string.Join(",", referred)})",
            DeleteRule: deleteRule
        );
    }

    // Any other action (RESTRICT, SET DEFAULT, ON UPDATE) returns null -> unknown.
    private static ForeignKeyDeleteRule? DeleteRuleOf(Cursor element)
    {
        if (!element.Take("on"))
        {
            return ForeignKeyDeleteRule.None;
        }

        if (!element.Take("delete"))
        {
            return null;
        }

        if (element.Take("cascade"))
        {
            return ForeignKeyDeleteRule.Delete;
        }

        if (element.Take("set") && element.Take("null"))
        {
            return ForeignKeyDeleteRule.Null;
        }

        return element.Take("no") && element.Take("action") ? ForeignKeyDeleteRule.None : null;
    }

    private void ReadColumn(Cursor element)
    {
        if (element.Next() is not { } token)
        {
            _unknown.Add(element.Text);

            return;
        }

        var column = token.ToString();
        var type = new List<string>();

        while (element.Peek is { } next && !ColumnClauses.Any(next.Is))
        {
            type.Add(element.Next().ToString()!);
        }

        var facts = new SqliteColumnFacts(column, string.Join(" ", type), false, null, null, false);

        while (!element.IsAtEnd)
        {
            var name = element.Take("constraint") ? element.Next()?.ToString() : null;

            if (ReadClause(element, name, facts) is not { } read)
            {
                _unknown.Add(element.Text);

                return;
            }

            facts = read;
        }

        _columns.Add(facts);
    }

    // One clause of a column, or null for one that is not understood.
    private SqliteColumnFacts? ReadClause(Cursor element, string? name, SqliteColumnFacts facts)
    {
        if (element.Take("not"))
        {
            return element.Take("null") ? facts with { IsNotNull = true } : null;
        }

        if (element.Take("null"))
        {
            return facts;
        }

        if (element.Take("collate"))
        {
            return element.Next() is { } collation
                ? facts with
                {
                    Collation = collation.ToString(),
                }
                : null;
        }

        if (element.Take("default"))
        {
            return element.Value() is { } value ? facts with { Default = value } : null;
        }

        if (element.Take("primary"))
        {
            if (!element.Take("key"))
            {
                return null;
            }

            _rules.Add(new SqliteRule(SqliteRuleKind.PrimaryKey, name, [facts.Name]));
            element.Take("asc");

            return facts with
            {
                IsNumbered = element.Take("autoincrement"),
            };
        }

        var rule =
            element.Take("unique") ? new SqliteRule(SqliteRuleKind.Unique, name, [facts.Name])
            : element.Take("check") && element.Group() is { } condition
                ? new SqliteRule(SqliteRuleKind.Check, name, [], Expression: condition)
            : References(element, name, [facts.Name]);

        if (rule is null)
        {
            return null;
        }

        _rules.Add(rule with { Written = element.Text });

        return facts;
    }

    // The place of the parenthesis that closes the one at a place, or -1.
    private static int Closing(List<SqliteToken> tokens, int open)
    {
        var depth = 0;

        for (var i = open; i < tokens.Count; i++)
        {
            if (tokens[i].Is("("))
            {
                depth++;
            }
            else if (tokens[i].Is(")") && --depth == 0)
            {
                return i;
            }
        }

        return -1;
    }

    private static IEnumerable<List<SqliteToken>> Elements(
        List<SqliteToken> tokens,
        int from,
        int to
    )
    {
        var element = new List<SqliteToken>();
        var depth = 0;

        for (var i = from; i < to; i++)
        {
            depth +=
                tokens[i].Is("(") ? 1
                : tokens[i].Is(")") ? -1
                : 0;

            if (depth == 0 && tokens[i].Is(","))
            {
                yield return element;
                element = [];
            }
            else
            {
                element.Add(tokens[i]);
            }
        }

        yield return element;
    }

    private sealed class Cursor(List<SqliteToken> tokens)
    {
        private int _at;

        public bool IsAtEnd => _at >= tokens.Count;

        public SqliteToken? Peek => IsAtEnd ? null : tokens[_at];

        public string Text => string.Join(" ", tokens);

        public SqliteToken? Next() => IsAtEnd ? null : tokens[_at++];

        public bool Take(string word)
        {
            var isIt = Peek?.Is(word) == true;
            _at += isIt ? 1 : 0;

            return isIt;
        }

        // What stands in the parentheses that start here, or null.
        public string? Group()
        {
            var close = Peek?.Is("(") == true ? Closing(tokens, _at) : -1;

            if (close < 0)
            {
                return null;
            }

            var inside = string.Join(" ", tokens.GetRange(_at + 1, close - _at - 1));
            _at = close + 1;

            return inside;
        }

        // A list of names in parentheses, or null for one that says more of them, as an order.
        public IReadOnlyList<string>? Names()
        {
            var close = Peek?.Is("(") == true ? Closing(tokens, _at) : -1;

            if (close < 0)
            {
                return null;
            }

            var inside = tokens.GetRange(_at + 1, close - _at - 1);
            _at = close + 1;

            var isAList = inside.Select((x, i) => i % 2 == 0 ? !x.Is(",") : x.Is(",")).All(x => x);

            return isAList && inside.Count % 2 == 1
                ? [.. inside.Where((_, i) => i % 2 == 0).Select(x => x.ToString())]
                : null;
        }

        // The value of a default: in parentheses, or one token, which may have a sign.
        public string? Value()
        {
            if (Peek?.Is("(") == true)
            {
                return Group() is { } inside ? $"({inside})" : null;
            }

            var sign =
                Take("-") ? "-"
                : Take("+") ? "+"
                : string.Empty;

            return Next() is { } value ? sign + value : null;
        }
    }
}
