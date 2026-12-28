using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Units;

namespace Goodb.SourceGeneration.Emit;

/// <summary>
/// The names in a generated unit method, where the parameters and <c>with</c> bindings of the unit, named freely, share
/// the scope with what the generator declares. The generator's names start with <see cref="ReservedPrefix"/>, which a
/// unit may not use (ORM117).
/// </summary>
internal static class MethodScope
{
    public const string ReservedPrefix = ReservedNames.Prefix;
    public const string Query = ReservedPrefix + "query";
    public const string Statement = ReservedPrefix + "statement";
    public const string Check = ReservedPrefix + "check";
    public const string Command = ReservedPrefix + "command";
    public const string Writer = ReservedPrefix + "writer";
    public const string Sql = ReservedPrefix + "sql";
    public const string Conditions = ReservedPrefix + "conds";
    public const string Position = ReservedPrefix + "p";
    public const string Index = ReservedPrefix + "i";
    public const string Placeholder = ReservedPrefix + "Ph";
    public const string Session = ReservedPrefix + "session";
    public const string Transaction = ReservedPrefix + "transaction";
    public const string Disposal = ReservedPrefix + "disposal";
    public const string Result = ReservedPrefix + "result";
    public const string Batch = ReservedPrefix + "batch";
    public const string Answer = ReservedPrefix + "answer";
    public const string Row = ReservedPrefix + "row";
    public const string Rows = ReservedPrefix + "rows";
    public const string HasRow = ReservedPrefix + "hasRow";
    public const string CastPrefix = ReservedPrefix + "castTo";
    public const string CollationPrefix = ReservedPrefix + "collate";
    public const string CollectionReaderPrefix = ReservedPrefix + "Read";
    public const string KeyComparerPrefix = ReservedPrefix + "KeyOf";

    /// <inheritdoc cref="UnitSignature.Identifier"/>
    public static string Identifier(string name) => UnitSignature.Identifier(name);
}
