namespace Goodb.PostgreSql;

/// <summary>What is asked of an extension of a database (043).</summary>
internal enum ExtensionAction
{
    /// <summary>To be active in the schema.</summary>
    Activate,

    /// <summary>To be in the schema, wherever it is.</summary>
    Move,

    /// <summary>To be gone.</summary>
    Drop,
}

/// <summary>What is asked of one extension, and the statement that does it.</summary>
/// <param name="Action">What is asked.</param>
/// <param name="Name">The extension.</param>
/// <param name="Schema">The schema it is to be in; for one that is dropped, the one it was declared in.</param>
/// <param name="LaterSchemas">
/// Those that statements after this one move it to, in their order. An activation that finds it in one of them needs
/// nothing, and so does a move that the role may not make: it is how an administrator who created it where it is to end
/// settles what is pending.
/// </param>
internal sealed record ExtensionNeed(
    ExtensionAction Action,
    string Name,
    string Schema,
    IReadOnlyList<string> LaterSchemas
)
{
    /// <summary>Where it is to end.</summary>
    public string LastSchema => LaterSchemas.Count > 0 ? LaterSchemas[^1] : Schema;

    /// <summary>Whether one that is active in <paramref name="activeIn"/> needs nothing.</summary>
    public bool IsMetBy(string activeIn) => activeIn == Schema || LaterSchemas.Contains(activeIn);

    /// <summary>
    /// The statement that does it, which looks at the database for itself: it does nothing where nothing is left to do,
    /// and refuses to activate an extension that is in another schema.
    /// </summary>
    public string Statement
    {
        get
        {
            var extension = PostgreSqlText.Identifier(Name);

            if (Action == ExtensionAction.Drop)
            {
                return $"DROP EXTENSION IF EXISTS {extension}";
            }

            var schema = PostgreSqlText.Identifier(Schema);

            var createSchema =
                "IF NOT EXISTS (SELECT 1 FROM pg_catalog.pg_namespace WHERE nspname = "
                + $"{PostgreSqlText.Literal(Schema)}) THEN CREATE SCHEMA {schema}; END IF; ";

            var elsewhere = Action == ExtensionAction.Move ? Moving(createSchema) : Refusing();

            return PostgreSqlText.Block(
                "DECLARE found text; BEGIN "
                    + "SELECT n.nspname INTO found FROM pg_catalog.pg_extension e "
                    + "JOIN pg_catalog.pg_namespace n ON n.oid = e.extnamespace "
                    + $"WHERE e.extname = {PostgreSqlText.Literal(Name)}; "
                    + $"IF found IS NULL THEN {createSchema}CREATE EXTENSION {extension} SCHEMA {schema}; "
                    + $"ELSIF found {Unmet()} THEN {elsewhere}END IF; END"
            );
        }
    }

    // What says that a schema where it is found is not good enough.
    private string Unmet() =>
        Action == ExtensionAction.Move
            ? $"<> {PostgreSqlText.Literal(Schema)}"
            : $"NOT IN ({Listed(LaterSchemas.Prepend(Schema))})";

    private string Moving(string createSchema)
    {
        var move =
            $"{createSchema}ALTER EXTENSION {PostgreSqlText.Identifier(Name)} "
            + $"SET SCHEMA {PostgreSqlText.Identifier(Schema)}; ";

        return LaterSchemas.Count == 0
            ? move
            : $"BEGIN {move}EXCEPTION WHEN insufficient_privilege THEN "
                + $"IF found NOT IN ({Listed(LaterSchemas)}) THEN RAISE; END IF; END; ";
    }

    private string Refusing() =>
        "RAISE EXCEPTION 'the extension % is active in the schema %, not in %: declare that "
        + "one with @schema, or move it with ALTER EXTENSION ... SET SCHEMA', "
        + $"{PostgreSqlText.Literal(Name)}, found, {PostgreSqlText.Literal(Schema)}; ";

    private static string Listed(IEnumerable<string> schemas) =>
        string.Join(", ", schemas.Distinct().Select(PostgreSqlText.Literal));
}
