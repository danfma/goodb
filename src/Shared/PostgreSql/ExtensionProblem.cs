namespace Goodb.PostgreSql;

/// <summary>Why an extension cannot be had.</summary>
internal enum ExtensionProblemKind
{
    /// <summary>It is, or has to stay, in another schema.</summary>
    Elsewhere,

    /// <summary>The role has no right to do it.</summary>
    NotAllowed,

    /// <summary>It, or one that it requires, is not there to be created.</summary>
    NotAvailable,
}

/// <param name="Kind">Which of the reasons.</param>
/// <param name="Need">What was asked.</param>
/// <param name="Message">What a person is told.</param>
internal sealed record ExtensionProblem(
    ExtensionProblemKind Kind,
    ExtensionNeed Need,
    string Message
)
{
    // insufficient_privilege, and what CREATE EXTENSION says of one that is not installed.
    private const string NoRight = "42501";
    private const string NotInstalled = "0A000";

    /// <summary>The number of the refusal.</summary>
    public string Code =>
        Kind switch
        {
            ExtensionProblemKind.Elsewhere => "ORM252",
            ExtensionProblemKind.NotAllowed => "ORM253",
            _ => "ORM254",
        };

    /// <summary>
    /// The problem that an error of the database is, for what was not foretold, or null when it is of another kind.
    /// </summary>
    /// <param name="need">What the statement that failed asked.</param>
    /// <param name="sqlState">The SQLSTATE of the error.</param>
    /// <param name="said">What the database said.</param>
    /// <param name="again">What to do once it is settled.</param>
    public static ExtensionProblem? OfFailure(
        ExtensionNeed need,
        string? sqlState,
        string said,
        string again
    ) =>
        sqlState switch
        {
            NoRight => new ExtensionProblem(
                ExtensionProblemKind.NotAllowed,
                need,
                $"The role has no right over the extension \"{need.Name}\": {said}\n"
                    + ForAnAdministrator(
                        need,
                        createsSchema: need.Action != ExtensionAction.Drop,
                        again
                    )
            ),
            NotInstalled when need.Action == ExtensionAction.Activate => NotOnTheServer(
                need,
                again
            ),
            _ => null,
        };

    /// <summary>For an extension that the server does not have.</summary>
    public static ExtensionProblem NotOnTheServer(ExtensionNeed need, string again) =>
        new(
            ExtensionProblemKind.NotAvailable,
            need,
            $"The server does not have the extension \"{need.Name}\" (pg_available_extensions): it has to be "
                + $"installed on the server; then {again}."
        );

    /// <summary>For an extension to activate that is active in another schema.</summary>
    public static ExtensionProblem Elsewhere(ExtensionNeed need, string activeIn) =>
        new(
            ExtensionProblemKind.Elsewhere,
            need,
            $"The extension \"{need.Name}\" is active in the schema \"{activeIn}\", not in \"{need.Schema}\": "
                + $"declare it with @schema(\"{activeIn}\"), or move it with "
                + $"ALTER EXTENSION {PostgreSqlText.Identifier(need.Name)} SET SCHEMA "
                + $"{PostgreSqlText.Identifier(need.Schema)};"
        );

    /// <summary>The command that does it, for who has the right to.</summary>
    public static string ForAnAdministrator(ExtensionNeed need, bool createsSchema, string again)
    {
        var extension = PostgreSqlText.Identifier(need.Name);
        var schema = PostgreSqlText.Identifier(need.Schema);

        var command = need.Action switch
        {
            ExtensionAction.Activate => $"CREATE EXTENSION {extension} SCHEMA {schema};",
            ExtensionAction.Move => $"ALTER EXTENSION {extension} SET SCHEMA {schema};",
            _ => $"DROP EXTENSION {extension};",
        };

        var before = createsSchema ? $"CREATE SCHEMA IF NOT EXISTS {schema}; " : string.Empty;

        return $"Ask an administrator to run, in this database: {before}{command}\nThen {again}.";
    }
}
