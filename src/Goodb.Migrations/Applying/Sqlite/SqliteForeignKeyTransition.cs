using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Applying.Sqlite;

/// <summary>
/// Tracks which delete rules and check times of existing foreign keys are understood or accepted across a SQLite table
/// transition from <c>declared</c> to <c>becoming</c> (048, 084, 097).
/// </summary>
internal sealed class SqliteForeignKeyTransition
{
    private readonly List<string> _declaredWithOptions;
    private readonly List<string> _expectedIdentities;
    private readonly List<string> _becomingWithOptions;
    private readonly List<string> _becomingAll;
    private readonly List<Replacement> _replacements;

    private SqliteForeignKeyTransition(
        List<string> declaredWithOptions,
        List<string> expectedIdentities,
        List<string> becomingWithOptions,
        List<string> becomingAll,
        List<Replacement> replacements
    )
    {
        _declaredWithOptions = declaredWithOptions;
        _expectedIdentities = expectedIdentities;
        _becomingWithOptions = becomingWithOptions;
        _becomingAll = becomingAll;
        _replacements = replacements;
    }

    /// <summary>
    /// Whether an existing key with an <c>ON DELETE</c> action, or one checked at the commit, is understood by this
    /// transition (declared before, declared after, or replaced by the migration being applied).
    /// </summary>
    public bool UnderstandsOptions(SqliteRule rule) =>
        _declaredWithOptions.Remove(rule.Says)
        || _becomingWithOptions.Remove(rule.Says)
        || TakeReplacementOf(rule);

    /// <summary>Records that an expected foreign key was matched verbatim by <paramref name="rule"/>.</summary>
    public void ConsumeDeclared(SqliteRule rule)
    {
        if (rule.Kind == SqliteRuleKind.ForeignKey)
        {
            _expectedIdentities.Remove(rule.ForeignKeyIdentity);
        }
    }

    /// <summary>
    /// Whether an existing foreign key that differs from <c>declared</c> is safely preserved or replaced by
    /// <c>becoming</c> during a rebuild (084).
    /// </summary>
    public bool AcceptsOnRebuild(SqliteRule rule) =>
        rule.Kind == SqliteRuleKind.ForeignKey
        && _expectedIdentities.Remove(rule.ForeignKeyIdentity)
        && (_becomingAll.Remove(rule.Says) || TakeReplacementOf(rule));

    // Each one is for one key of the database.
    private bool TakeReplacementOf(SqliteRule rule)
    {
        var index = _replacements.FindIndex(x =>
            x.Next.ForeignKeyIdentity == rule.ForeignKeyIdentity && x.LosesNothingOf(rule)
        );

        if (index < 0)
        {
            return false;
        }

        _replacements.RemoveAt(index);

        return true;
    }

    public static SqliteForeignKeyTransition Of(
        SqliteTableDefinition declared,
        SqliteTableDefinition? becoming
    )
    {
        var becomingRules = becoming?.Rules ?? [];

        return new SqliteForeignKeyTransition(
            [.. declared.Rules.Where(x => x.HasOptions).Select(x => x.Says)],
            [.. ForeignKeysOf(declared.Rules).Select(x => x.ForeignKeyIdentity)],
            [.. becomingRules.Where(x => x.HasOptions).Select(x => x.Says)],
            [.. ForeignKeysOf(becomingRules).Select(x => x.Says)],
            ReplacementsOf(declared, becomingRules)
        );
    }

    private static IEnumerable<SqliteRule> ForeignKeysOf(IEnumerable<SqliteRule> rules) =>
        rules.Where(x => x.Kind == SqliteRuleKind.ForeignKey);

    // Foreign keys whose delete rule or check time the migration being applied declares, differently from what earlier
    // migrations did: replacing what an adopted key has there is intentional, whereas an unrelated rebuild still refuses
    // with ORM249 so nothing adopted is silently lost (084, 097).
    private static List<Replacement> ReplacementsOf(
        SqliteTableDefinition declared,
        IReadOnlyList<SqliteRule> becoming
    )
    {
        var declaredKeys = ForeignKeysOf(declared.Rules).ToList();
        var replacements = new List<Replacement>();

        foreach (var next in becoming.Where(x => x.HasOptions))
        {
            var priorIndex = declaredKeys.FindIndex(x =>
                x.ForeignKeyIdentity == next.ForeignKeyIdentity
            );

            if (priorIndex < 0)
            {
                continue;
            }

            var prior = declaredKeys[priorIndex];

            if (prior.DeleteRule != next.DeleteRule || prior.CheckTime != next.CheckTime)
            {
                replacements.Add(new Replacement(prior, next));
            }

            declaredKeys.RemoveAt(priorIndex);
        }

        return replacements;
    }

    /// <summary>A key as earlier migrations declare it, and as the one being applied does.</summary>
    private sealed record Replacement(SqliteRule Prior, SqliteRule Next)
    {
        /// <summary>
        /// Whether all that the key of the database says besides its columns is declared, or is what this migration
        /// changes: a migration that says when a key is checked says nothing of an adopted <c>ON DELETE</c>, and the
        /// other way round.
        /// </summary>
        public bool LosesNothingOf(SqliteRule rule) =>
            KeepsDeleteRuleOf(rule) && KeepsCheckTimeOf(rule);

        private bool KeepsDeleteRuleOf(SqliteRule rule) =>
            rule.DeleteRule == ForeignKeyDeleteRule.None
            || rule.DeleteRule == Next.DeleteRule
            || rule.DeleteRule == Prior.DeleteRule
            || (
                Next.DeleteRule != ForeignKeyDeleteRule.None && Next.DeleteRule != Prior.DeleteRule
            );

        private bool KeepsCheckTimeOf(SqliteRule rule) =>
            rule.CheckTime == ForeignKeyCheckTime.Statement
            || rule.CheckTime == Next.CheckTime
            || rule.CheckTime == Prior.CheckTime;
    }
}
