using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>A constant written as the key of a map.</summary>
internal static class WrittenKey
{
    // 'true' and 'false' are the constants of a Bool, and of nothing else.
    public static bool IsOf(LiteralExpression literal, GoodbType type) =>
        type == GoodbType.Bool
            ? literal.Kind == LiteralKind.Boolean
            : LiteralTypes.CanBeAssigned(literal.Text, literal.Kind == LiteralKind.Text, type);
}
