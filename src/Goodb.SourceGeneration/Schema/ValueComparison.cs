using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>Which GoodbQL value types can be compared, and how.</summary>
internal static class ValueComparison
{
    /// <summary>Whether values of the type have an equality, so they can be filtered or unique.</summary>
    public static bool IsComparable(string dslType) => dslType != "JsonText";

    /// <summary>Whether values of the type can identify a row or its version. A whole document cannot.</summary>
    public static bool CanIdentify(string dslType) => dslType is not ("Json" or "JsonText");

    /// <summary>
    /// Whether values of the type have an order. PostgreSQL has one for <c>Json</c>, but it means nothing to a reader
    /// and differs from the text SQLite sorts by.
    /// </summary>
    public static bool IsSortable(string dslType) => dslType is not ("Json" or "JsonText");

    /// <summary>
    /// Whether values of the two types compare on both databases: those of one type, two numbers, or two texts.
    /// </summary>
    public static bool Compares(string dslType, string otherDslType) =>
        dslType == otherDslType
        || (IsNumber(dslType) && IsNumber(otherDslType))
        || (IsText(dslType) && IsText(otherDslType));

    /// <summary>Whether the type is one of the numbers.</summary>
    public static bool IsNumber(string dslType) =>
        dslType is "Byte" or "Short" or "Int" or "Long" or "Float" or "Double" or "Decimal";

    /// <summary>Whether the values of the type are text.</summary>
    public static bool IsText(string dslType) => dslType is "String" or "Char";

    /// <summary>
    /// Whether one type is an instant and the other a wall-clock time. Both are a <c>DateTime</c> in C#, so only the
    /// build can keep them apart.
    /// </summary>
    public static bool Mixes(string dslType, string otherDslType) =>
        (dslType, otherDslType) is ("DateTime", "LocalDateTime") or ("LocalDateTime", "DateTime");

    /// <summary>
    /// Reports a parameter of a unit that is filtered by or assigned to a member whose type it mixes with (ORM048).
    /// </summary>
    public static DiagnosticInfo? CheckParameter(
        string unitName,
        string filePath,
        string memberName,
        string memberDslType,
        QueryParameter? parameter
    ) =>
        parameter is null || !Mixes(memberDslType, parameter.DslType)
            ? null
            : new(
                DiagnosticDescriptors.MixedDateTimeTypes,
                new LocationInfo(filePath, default, default),
                new EquatableArray<string>([
                    unitName,
                    memberDslType,
                    memberName,
                    parameter.DslType,
                    parameter.Name,
                ])
            );

    /// <summary>
    /// Reports a parameter that a filter cannot compare with a member on both databases: ORM048 for an instant with a
    /// wall-clock time, and ORM058 for any other pair.
    /// </summary>
    public static DiagnosticInfo? CheckFilterParameter(
        string unitName,
        string filePath,
        PropertyModel member,
        QueryParameter? parameter
    )
    {
        // A member that compares with nothing is ORM041.
        if (parameter is null || !IsComparable(member.DslType))
        {
            return null;
        }

        if (Mixes(member.DslType, parameter.DslType))
        {
            return CheckParameter(unitName, filePath, member.Name, member.DslType, parameter);
        }

        return ComparesWithParameter(member.DslType, parameter.DslType)
            ? null
            : new(
                DiagnosticDescriptors.ComparedParameterOfAnotherType,
                new LocationInfo(filePath, default, default),
                new EquatableArray<string>([
                    unitName,
                    member.Name,
                    member.DslType,
                    parameter.DslType,
                    parameter.Name,
                ])
            );
    }

    // A document is bound as its text, so beside the pairs that compare in a check, it compares with a text, and a
    // text with a Json member when it is a document.
    private static bool ComparesWithParameter(string memberType, string parameterType) =>
        Compares(memberType, parameterType)
        || (IsTextOrDocument(memberType) && IsTextOrDocument(parameterType));

    private static bool IsTextOrDocument(string dslType) =>
        IsText(dslType) || dslType is "Json" or "JsonText";

    /// <summary>Reports <paramref name="op"/> on a member whose type does not support it (ORM041).</summary>
    public static DiagnosticInfo? Check(
        string unitName,
        string filePath,
        PropertyModel member,
        CompareOp op
    ) =>
        Supports(member.DslType, op)
            ? null
            : Unsupported(unitName, filePath, member, $"compares it with '{Symbol(op)}'");

    /// <summary>Reports sorting by a member whose type has no order (ORM041).</summary>
    public static DiagnosticInfo? CheckSort(
        string unitName,
        string filePath,
        PropertyModel member
    ) => IsSortable(member.DslType) ? null : Unsupported(unitName, filePath, member, "sorts by it");

    private static bool Supports(string dslType, CompareOp op) =>
        op is CompareOp.Eq or CompareOp.Neq ? IsComparable(dslType) : IsSortable(dslType);

    private static DiagnosticInfo Unsupported(
        string unitName,
        string filePath,
        PropertyModel member,
        string use
    ) =>
        new(
            DiagnosticDescriptors.UnsupportedComparison,
            new LocationInfo(filePath, default, default),
            new EquatableArray<string>([
                member.Name,
                member.DslType,
                unitName,
                use,
                member.DslType == "Json"
                    ? "Json supports only '==' and '!='"
                    : "declare it as Json if '==' and '!=' are enough",
            ])
        );

    private static string Symbol(CompareOp op) =>
        op switch
        {
            CompareOp.Eq => "==",
            CompareOp.Neq => "!=",
            CompareOp.Lt => "<",
            CompareOp.Gt => ">",
            CompareOp.Le => "<=",
            CompareOp.Ge => ">=",
            CompareOp.Like => "like",
            CompareOp.ILike => "ilike",
            _ => op.ToString(),
        };
}
