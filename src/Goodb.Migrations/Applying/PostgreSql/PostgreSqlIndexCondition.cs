using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Applying.PostgreSql;

/// <summary>
/// Compares the predicate of an existing partial index with what PostgreSQL produces for the declared one over a
/// temporary copy of the table.
/// </summary>
internal sealed class PostgreSqlIndexCondition(PostgreSqlTableProbe probe)
{
    private const string ProbePredicate =
        "SELECT coalesce(pg_catalog.pg_get_expr(i.indpred, i.indrelid), '') "
        + "FROM pg_catalog.pg_index i "
        + "JOIN pg_catalog.pg_class c ON c.oid = i.indexrelid "
        + "JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace "
        + "WHERE n.oid = pg_catalog.pg_my_temp_schema() AND c.relname = $1::name";

    private static readonly PostgreSqlRenderer Renderer = PostgreSqlRenderer.Instance;

    public async ValueTask<IndexConditionComparison?> CompareAsync(
        CheckCondition condition,
        string actualCondition,
        string quotedTable,
        CancellationToken cancellationToken
    )
    {
        var answer = await probe
            .ReadAsync(
                quotedTable,
                (copy, token) => ReadAsync(copy, condition, actualCondition, token),
                cancellationToken
            )
            .ConfigureAwait(false);

        return answer.Read is { } read
            ? read.IsSame
                ? null
                : new IndexConditionComparison.Differs(actualCondition, read.Declared)
            : new IndexConditionComparison.NotCompared(answer.Unread!);
    }

    private async ValueTask<ReadCondition> ReadAsync(
        TableRef copy,
        CheckCondition condition,
        string actualCondition,
        CancellationToken cancellationToken
    )
    {
        // The condition alone: an index with the columns and the method of the declared one may not be made, as an operator
        // class of the database is none of the schema.
        var declaredCondition = await PredicateOfAsync(
                copy,
                Renderer.IndexCondition(condition),
                cancellationToken
            )
            .ConfigureAwait(false);

        var isSame =
            string.Equals(actualCondition, declaredCondition, StringComparison.Ordinal)
            || await IsSamePredicateOfAsync(
                    copy,
                    actualCondition,
                    declaredCondition,
                    cancellationToken
                )
                .ConfigureAwait(false);

        return new ReadCondition(isSame, declaredCondition);
    }

    // What PostgreSQL writes of a condition is not always what it writes once it has read that text again, as after the
    // dump of a database is restored: an 'IN' over a 'varchar' column is one. So both are read once more. One that
    // fails leaves the condition not compared.
    private async ValueTask<bool> IsSamePredicateOfAsync(
        TableRef copy,
        string actualCondition,
        string declaredCondition,
        CancellationToken cancellationToken
    )
    {
        var actual = await PredicateOfAsync(copy, Joined(actualCondition), cancellationToken)
            .ConfigureAwait(false);

        var declared = await PredicateOfAsync(copy, Joined(declaredCondition), cancellationToken)
            .ConfigureAwait(false);

        return string.Equals(actual, declared, StringComparison.Ordinal);
    }

    private async ValueTask<string> PredicateOfAsync(
        TableRef copy,
        string condition,
        CancellationToken cancellationToken
    )
    {
        var name = $"goodb_i_{Guid.NewGuid().ToString("N")[..16]}";

        await probe
            .ExecuteAsync(
                $"CREATE INDEX {Renderer.Quote(name)} ON {Renderer.QualifyTable(copy)} "
                    + $"((true)) WHERE {condition}",
                cancellationToken
            )
            .ConfigureAwait(false);

        return await probe
                .FirstAsync(
                    ProbePredicate,
                    name,
                    static x => x.GetValue<string>(0),
                    cancellationToken
                )
                .ConfigureAwait(false)
            ?? string.Empty;
    }

    private static string Joined(string condition) =>
        CoalesceText.Joined(condition, DatabaseName.PostgreSql);

    private sealed record ReadCondition(bool IsSame, string Declared);
}
