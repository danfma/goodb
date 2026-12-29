using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Applying.Sqlite;

/// <summary>
/// Tracks which existing foreign key delete rules are understood or accepted across a SQLite table transition from
/// <c>declared</c> to <c>becoming</c> (048, 084).
/// </summary>
internal sealed class SqliteForeignKeyTransition
{
    private readonly List<string> _declaredWithRule;
    private readonly List<string> _expectedIdentities;
    private readonly List<string> _becomingWithRule;
    private readonly List<string> _becomingAll;
    private readonly List<string> _replacedIdentities;

    private SqliteForeignKeyTransition(
        List<string> declaredWithRule,
        List<string> expectedIdentities,
        List<string> becomingWithRule,
        List<string> becomingAll,
        List<string> replacedIdentities
    )
    {
        _declaredWithRule = declaredWithRule;
        _expectedIdentities = expectedIdentities;
        _becomingWithRule = becomingWithRule;
        _becomingAll = becomingAll;
        _replacedIdentities = replacedIdentities;
    }

    /// <summary>
    /// Whether an existing key with an <c>ON DELETE</c> action is understood by this transition (declared before,
    /// declared after, or having its delete rule replaced by the migration being applied).
    /// </summary>
    public bool UnderstandsDeleteRule(SqliteRule rule) =>
        _declaredWithRule.Remove(rule.Says)
        || _becomingWithRule.Remove(rule.Says)
        || _replacedIdentities.Remove(rule.ForeignKeyIdentity);

    /// <summary>Records that an expected foreign key was matched verbatim by <paramref name="rule"/>.</summary>
    public void ConsumeDeclared(SqliteRule rule)
    {
        if (rule.Kind == SqliteRuleKind.ForeignKey)
        {
            _expectedIdentities.Remove(rule.ForeignKeyIdentity);
        }
    }

    /// <summary>
    /// Whether an existing foreign key whose rule differs from <c>declared</c> is safely preserved or replaced by
    /// <c>becoming</c> during a rebuild (084).
    /// </summary>
    public bool AcceptsOnRebuild(SqliteRule rule) =>
        rule.Kind == SqliteRuleKind.ForeignKey
        && _expectedIdentities.Remove(rule.ForeignKeyIdentity)
        && (_becomingAll.Remove(rule.Says) || _replacedIdentities.Remove(rule.ForeignKeyIdentity));

    public static SqliteForeignKeyTransition Of(
        SqliteTableDefinition declared,
        SqliteTableDefinition? becoming
    )
    {
        var declaredWithRule = declared
            .Rules.Where(x => x.DeleteRule != ForeignKeyDeleteRule.None)
            .Select(x => x.Says)
            .ToList();

        var expectedIdentities = declared
            .Rules.Where(x => x.Kind == SqliteRuleKind.ForeignKey)
            .Select(x => x.ForeignKeyIdentity)
            .ToList();

        var becomingRules = becoming?.Rules ?? [];

        var becomingWithRule = becomingRules
            .Where(x => x.DeleteRule != ForeignKeyDeleteRule.None)
            .Select(x => x.Says)
            .ToList();

        var becomingAll = becomingRules
            .Where(x => x.Kind == SqliteRuleKind.ForeignKey)
            .Select(x => x.Says)
            .ToList();

        return new SqliteForeignKeyTransition(
            declaredWithRule,
            expectedIdentities,
            becomingWithRule,
            becomingAll,
            ReplacedIdentities(declared, becoming)
        );
    }

    // Foreign keys whose delete rule is explicitly declared by the migration being applied (different from what
    // earlier migrations declared): replacing an adopted ON DELETE rule on those keys is intentional, whereas an
    // unrelated rebuild still refuses with ORM249 so no adopted rule is silently lost (084).
    private static List<string> ReplacedIdentities(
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
}
