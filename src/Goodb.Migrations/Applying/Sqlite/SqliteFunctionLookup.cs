using Goodb.Migrations.Functions;

namespace Goodb.Migrations.Applying.Sqlite;

/// <summary>SQLite has no stored functions: a program registers them on its connections, so none is asked for.</summary>
internal sealed class SqliteFunctionLookup : IFunctionLookup
{
    private SqliteFunctionLookup() { }

    public static SqliteFunctionLookup Instance { get; } = new();

    public ValueTask<IReadOnlyList<string>> MissingAsync(
        IReadOnlyList<DeclaredFunction> functions,
        CancellationToken cancellationToken
    ) => ValueTask.FromResult<IReadOnlyList<string>>([]);

    public ValueTask<IReadOnlyList<string>> NotPureAsync(
        IReadOnlyList<DeclaredFunction> functions,
        CancellationToken cancellationToken
    ) => ValueTask.FromResult<IReadOnlyList<string>>([]);
}
