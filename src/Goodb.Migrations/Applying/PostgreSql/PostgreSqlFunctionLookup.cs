using System.Data.Common;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Migrations.Functions;
using Goodb.PostgreSql;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Applying.PostgreSql;

/// <summary>
/// Asks a PostgreSQL database for the functions that a schema declares (043): it has the database resolve a call with
/// the types of the parameters, as a query of the generated code casts them, and runs nothing.
/// </summary>
internal sealed class PostgreSqlFunctionLookup(IDbSession session) : IFunctionLookup
{
    private const string Probe = "goodb_function_probe";

    public async ValueTask<IReadOnlyList<string>> MissingAsync(
        IReadOnlyList<DeclaredFunction> functions,
        CancellationToken cancellationToken
    )
    {
        var missing = new List<string>();
        var asked = new HashSet<string>(StringComparer.Ordinal);

        foreach (var declared in functions)
        {
            if (declared.Function.NameIn(DatabaseName.PostgreSql) is not { } name)
            {
                continue;
            }

            var types = declared.Function.Parameters.Select(PostgreSqlColumnCasts.TypeOf).ToList();

            var written = name.Schema is null ? name.Name : $"{name.Schema}.{name.Name}";
            var signature = $"{written}({string.Join(", ", types)})";

            if (!asked.Add(signature))
            {
                continue;
            }

            var quoted = name.Schema is null
                ? PostgreSqlText.Identifier(name.Name)
                : PostgreSqlText.Identifier(name.Schema)
                    + "."
                    + PostgreSqlText.Identifier(name.Name);

            var arguments = string.Join(", ", types.Select(x => $"CAST(NULL AS {x})"));

            var said = await RefusalAsync($"{quoted}({arguments})", cancellationToken)
                .ConfigureAwait(false);

            if (said is not null)
            {
                missing.Add(
                    $"{signature}, declared as {declared.Module}::{declared.Function.Name} ({said})"
                );
            }
        }

        return missing;
    }

    /// <inheritdoc/>
    public async ValueTask<IReadOnlyList<string>> NotPureAsync(
        IReadOnlyList<DeclaredFunction> functions,
        CancellationToken cancellationToken
    )
    {
        var said = new List<string>();

        foreach (var declared in functions.Where(x => x.Function.IsPure))
        {
            if (declared.Function.NameIn(DatabaseName.PostgreSql) is not { } name)
            {
                continue;
            }

            var marks = await PostgreSqlFunctionMark
                .OfAsync(session, name, declared.Function.Parameters, cancellationToken)
                .ConfigureAwait(false);

            if (PostgreSqlFunctionMark.Warning(declared, marks) is { } warning)
            {
                said.Add(warning);
            }
        }

        return said;
    }

    // What the database says against the call, or null when it can resolve it.
    private async ValueTask<string?> RefusalAsync(string call, CancellationToken cancellationToken)
    {
        try
        {
            await ExecuteAsync($"PREPARE {Probe} AS SELECT {call}", cancellationToken)
                .ConfigureAwait(false);
        }
        catch (DbException failure) when (IsOfTheCall(failure.SqlState))
        {
            return failure.Message;
        }

        await ExecuteAsync($"DEALLOCATE {Probe}", cancellationToken).ConfigureAwait(false);

        return null;
    }

    private async ValueTask ExecuteAsync(string sql, CancellationToken cancellationToken) =>
        await session
            .ExecuteAsync(new AdmittedStatement(new SqlStatement(sql)), cancellationToken)
            .ConfigureAwait(false);

    // A function, a schema or a right that is not there; anything else says nothing of the function.
    private static bool IsOfTheCall(string? sqlState) =>
        sqlState is { } state
        && (
            state.StartsWith("42", StringComparison.Ordinal)
            || state.StartsWith("3F", StringComparison.Ordinal)
        );
}
