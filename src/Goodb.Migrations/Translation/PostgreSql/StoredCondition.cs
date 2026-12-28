using Goodb.Migrations.Changes;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.Migrations.Translation.PostgreSql;

/// <summary>The condition of a policy as the SQL that PostgreSQL is given, in which every name is quoted.</summary>
internal readonly record struct StoredCondition
{
    private StoredCondition(string sql) => Sql = sql;

    private string Sql { get; }

    /// <summary>Every name that it reads, the columns of its table among them.</summary>
    public IEnumerable<string> Names => QuotedNames.In(Sql);

    /// <summary>The condition as PostgreSQL holds it once its columns have their new names.</summary>
    public StoredCondition Renamed(IReadOnlyDictionary<string, string> columns) =>
        new(QuotedNames.Renamed(Sql, columns));

    public static StoredCondition Of(PolicyDef policy) =>
        new(CheckSqlWriter.Write(policy.Condition, PostgreSqlCheckSql.Instance));
}
