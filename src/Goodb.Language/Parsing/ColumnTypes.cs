using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>What a declaration makes of the column type that its annotation says (044).</summary>
internal static class ColumnTypes
{
    /// <summary>The type, or null once it is refused for a <paramref name="dslType"/> that it does not keep.</summary>
    public static DatabaseColumnType? Held(
        TokenStream tokens,
        DeclaredColumnType? declared,
        string dslType,
        string holder
    )
    {
        if (declared is null)
        {
            return null;
        }

        if (declared.Type.Holds(dslType))
        {
            return declared.Type;
        }

        var reason =
            dslType == "Uuid"
                ? "a Uuid is kept in uuid, text, varchar, varchar(n) with n of 36 or more, or char(36)"
                : $"a {dslType} has no other column type; only a String and a Uuid have";

        tokens.Report(
            DiagnosticDescriptors.UnusableColumnType,
            declared.Location,
            holder,
            declared.Type.Sql,
            reason
        );

        return null;
    }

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
