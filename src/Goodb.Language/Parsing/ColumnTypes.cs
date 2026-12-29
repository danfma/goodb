using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>What a declaration makes of the column type that its annotation says (044).</summary>
internal static class ColumnTypes
{
    /// <summary>
    /// The type, or null once it is refused for a <paramref name="dslType"/> of a <paramref name="size"/> that it does
    /// not keep. One that is forced is not judged (079).
    /// </summary>
    public static DatabaseColumnType? Held(
        TokenStream tokens,
        DeclaredColumnType? declared,
        string dslType,
        TypeSize? size,
        string holder
    )
    {
        if (declared is null)
        {
            return null;
        }

        var refusal = declared.IsForced
            ? null
            : ColumnTypeTable.Refusal(declared.Type, dslType, size);

        if (refusal is null)
        {
            return declared.Type with { IsForced = declared.IsForced };
        }

        Report(tokens, declared, holder, refusal);

        return null;
    }

    /// <summary>ORM393, with the way out that 'force: true' is.</summary>
    public static void Report(
        TokenStream tokens,
        DeclaredColumnType declared,
        string holder,
        string refusal
    ) =>
        tokens.Report(
            DiagnosticDescriptors.UnusableColumnType,
            declared.Location,
            holder,
            declared.Type.Sql,
            refusal + ". 'force: true' takes it anyway"
        );

    /// <summary>The type of the column of a member, which its scalar or the member itself says.</summary>
    public static DatabaseColumnType? Of(
        TokenStream tokens,
        string member,
        ScalarTypeModel? scalar,
        DatabaseColumnType? own,
        DeclaredAnnotations declared
    )
    {
        if (own is { } written && scalar?.ColumnType is { } inherited && written != inherited)
        {
            tokens.Report(
                DiagnosticDescriptors.ConflictingColumnTypes,
                declared.ColumnType!.Location,
                $"Member '{member}' of scalar '{scalar.Name}'",
                inherited.Sql,
                written.Sql
            );
        }

        return own ?? scalar?.ColumnType;
    }
}
