using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Why a rule of the schema does not read a path that starts at a value: a part that a query reads, or a name that
/// the value does not have (#246).
/// </summary>
internal static class RefusedValuePath
{
    /// <param name="member">The value that the path starts at.</param>
    /// <param name="path">The path as written, of two names or more.</param>
    /// <param name="rule">What refuses it, such as <c>a check</c>.</param>
    /// <param name="instead">What to write for a part of the value that the rule cannot read.</param>
    public static string Of(PropertyModel member, NameExpression path, string rule, string instead)
    {
        var type = GoodbType.From(member.DslType);
        var part = path.Segments[1].Text;
        var written = $"{member.Name}.{part}";

        var unknown =
            $"'{part}' is no member of the type {member.TypeName}, and {rule} reads none that an 'extension' computes";

        return type.Name switch
        {
            "DateTime" or "LocalDateTime" when MethodCatalog.MomentMember(part) is not null =>
                NoPartsOfTime(rule, written) + instead,
            "Date" when MethodCatalog.OfDate.Any(x => x.Name == part) => NoPartsOfTime(
                rule,
                written
            ) + instead,
            "Time" => $"GoodbQL reads no part of a Time, such as '{written}'{instead}",
            "String" or "Bytes" when part == MethodCatalog.Length =>
                $"{rule} does not call '{LanguageFunctions.Length.Name}({member.Name})', which '{written}' is now{instead}",
            "Json" or "JsonText" => $"{rule} does not read inside a {member.TypeName}{instead}",
            _ => unknown,
        };
    }

    private static string NoPartsOfTime(string rule, string written) =>
        $"{rule} does not read the parts of a date or of a moment, such as '{written}'";
}
