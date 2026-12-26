namespace Goodb.Migrations.Functions;

/// <summary>Asks a database for the functions that a schema declares (043).</summary>
internal interface IFunctionLookup
{
    /// <summary>Those that the database does not have, each with what it says of them.</summary>
    ValueTask<IReadOnlyList<string>> MissingAsync(
        IReadOnlyList<DeclaredFunction> functions,
        CancellationToken cancellationToken
    );
}
