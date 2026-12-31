using Goodb.Migrations.Translation;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Applying;

/// <summary>
/// The key that is made in place of one of the database (084, 097): as the schema declares it, with what the schema
/// leaves to the default as the database has it.
/// </summary>
/// <param name="Definition">The key to make.</param>
/// <param name="Lost">What the key of the database says and this one cannot, as the database writes it.</param>
/// <param name="NoLongerSetToNull">
/// The columns that the key of the database sets to null and this one leaves as they are. No clause is advised for them:
/// the new key may not have the column, or the database may not set some columns of a key alone.
/// </param>
internal sealed record ForeignKeyReplacement(
    ForeignKeyDef Definition,
    IReadOnlyList<string> Lost,
    IReadOnlyList<string> NoLongerSetToNull
)
{
    /// <summary>What to run for it, and what that would lose.</summary>
    public string Remedy(TableRef table, FoundForeignKey found, IConstraintDialect dialect)
    {
        var remedy = dialect.FormatForeignKeyRemedy(table, Definition, found);

        var lost =
            Lost.Count == 0
                ? string.Empty
                : $" That would lose {string.Join(" ", Lost)}, which the foreign key of the database has: add to it "
                    + "what you want to keep.";

        var noLongerSet =
            NoLongerSetToNull.Count == 0
                ? string.Empty
                : $" The new key no longer sets {string.Join(", ", NoLongerSetToNull.Select(x => $"\"{x}\""))} to null, "
                    + "as that of the database does.";

        return remedy + lost + noLongerSet;
    }

    public static ForeignKeyReplacement Of(
        ForeignKeyDef declared,
        FoundForeignKey found,
        IConstraintDialect dialect
    )
    {
        var rule = DeleteRuleOf(declared, found, dialect);

        var time =
            declared.CheckTime == ForeignKeyCheckTime.Statement
                ? found.CheckTime
                : declared.CheckTime;

        var definition = declared with
        {
            DeleteRule = rule.Rule,
            SetNullColumns = new([.. rule.SetNullColumns]),
            CheckTime = time,
        };

        return new ForeignKeyReplacement(
            definition,
            [.. LostOf(found, rule.Lost, time)],
            rule.NoLongerSetToNull
        );
    }

    // In the order in which a database writes them.
    private static IEnumerable<string> LostOf(
        FoundForeignKey found,
        string? lostDeleteRule,
        ForeignKeyCheckTime time
    )
    {
        if (found.IsMatchFull)
        {
            yield return "MATCH FULL";
        }

        if (found.UpdateAction != DatabaseReferentialAction.NoAction)
        {
            yield return ForeignKeyClauseText.OnUpdate(found.UpdateAction);
        }

        if (lostDeleteRule is not null)
        {
            yield return lostDeleteRule;
        }

        if (found.IsDeferrable && time == ForeignKeyCheckTime.Statement)
        {
            yield return "DEFERRABLE INITIALLY IMMEDIATE";
        }
    }

    private static ReplacementDeleteRule DeleteRuleOf(
        ForeignKeyDef declared,
        FoundForeignKey found,
        IConstraintDialect dialect
    )
    {
        if (declared.DeleteRule != ForeignKeyDeleteRule.None)
        {
            return new ReplacementDeleteRule(
                declared.DeleteRule,
                declared.SetNullColumns,
                Lost: null
            );
        }

        return found.Action switch
        {
            DatabaseReferentialAction.Cascade => new(ForeignKeyDeleteRule.Delete, [], Lost: null),
            DatabaseReferentialAction.Restrict => new(
                ForeignKeyDeleteRule.Restrict,
                [],
                Lost: null
            ),
            DatabaseReferentialAction.SetNull => SetNullOf(declared, found, dialect),
            // SET DEFAULT has no word in GoodbQL.
            DatabaseReferentialAction.SetDefault => new(
                ForeignKeyDeleteRule.None,
                [],
                ForeignKeyClauseText.OnDelete(found.Action, [])
            ),
            _ => new(ForeignKeyDeleteRule.None, [], Lost: null),
        };
    }

    // The two keys may be over other columns. The new one sets to null those that the old one did and it has itself: a
    // database takes no other, and a column that was left as it was may take no null.
    private static ReplacementDeleteRule SetNullOf(
        ForeignKeyDef declared,
        FoundForeignKey found,
        IConstraintDialect dialect
    )
    {
        var before =
            found.SetNullColumns.Count > 0
                ? found.SetNullColumns
                : [.. found.Columns.Select(x => x.Column)];

        var kept = declared
            .Columns.Select(x => x.Column)
            .Where(x => before.Contains(dialect.NormalizeName(x), dialect.NameComparer))
            .ToList();

        var isOfAll = kept.Count == declared.Columns.Count;

        if (kept.Count == 0 || (!isOfAll && !dialect.SetsSomeColumnsToNull))
        {
            return new ReplacementDeleteRule(ForeignKeyDeleteRule.None, [], Lost: null)
            {
                NoLongerSetToNull = before,
            };
        }

        var keptNames = kept.Select(dialect.NormalizeName).ToHashSet(dialect.NameComparer);

        return new ReplacementDeleteRule(ForeignKeyDeleteRule.Null, isOfAll ? [] : kept, Lost: null)
        {
            NoLongerSetToNull = [.. before.Where(x => !keptNames.Contains(x))],
        };
    }

    /// <summary>The delete rule of the key that is made, and that of the database where GoodbQL has no word for it.</summary>
    private sealed record ReplacementDeleteRule(
        ForeignKeyDeleteRule Rule,
        IReadOnlyList<string> SetNullColumns,
        string? Lost
    )
    {
        /// <summary>The columns that the key of the database sets to null and the one that is made does not.</summary>
        public IReadOnlyList<string> NoLongerSetToNull { get; init; } = [];
    }
}
