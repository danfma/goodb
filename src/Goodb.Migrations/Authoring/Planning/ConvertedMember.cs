using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.Migrations.Authoring.Writing;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// A value of the migrations that the project has as a relation over the same column, or the other way (086). The two
/// are one member where they have one name, or where the one left, the other is new, and both have the same column.
/// </summary>
/// <param name="Pair">The entity.</param>
/// <param name="Before">The member as the migrations give it.</param>
/// <param name="After">The member as the project declares it.</param>
internal sealed record ConvertedMember(EntityPair Pair, MemberShape Before, MemberShape After)
{
    /// <summary>The entity that the relation refers to, after the conversion or before it.</summary>
    public QualifiedEntityName Target =>
        After.IsReference ? Pair.Target.TargetOf(After) : Pair.Source.TargetOf(Before);

    /// <summary>Those of the live entities, where the column, its type and its size are the same on both sides.</summary>
    public static IReadOnlyList<ConvertedMember> Among(SchemaMatch match) =>
        [.. match.Pairs.Where(x => !x.IsRestored && !x.IsDeclaredWhole).SelectMany(ConvertedIn)];

    /// <summary>The changes of it: the new name, and the member as it is then.</summary>
    public IReadOnlyList<ChangeLine> Lines()
    {
        // A column that has to get values is optional until the rest of the migration fills it.
        var text = DeclarationText.Member(
            Pair.Target.Model,
            After.Name,
            isNullable: Before.IsNullable || After.IsNullable
        );

        var alteration = ChangeLine.Writing(
            "alter",
            text,
            comments: MayFail ? [EntityChanges.MayFail] : null
        );

        return Before.Name == After.Name
            ? [alteration]
            : [new ChangeLine($"rename {Before.Name} to {After.Name}"), alteration];
    }

    // A row may refer to nothing, and a value may have a rule that the relation had not.
    private bool MayFail =>
        After.IsReference
        || Pair.Target.ConstraintsOf(After.Name)
            .Any(x =>
                x.Role is ConstraintRole.Check or ConstraintRole.Regex
                || (
                    x.Role == ConstraintRole.Unique
                    && !Pair.Source.ConstraintsOf(Before.Name).Any(y => y.Role == x.Role)
                )
            );

    private static IEnumerable<ConvertedMember> ConvertedIn(EntityPair pair)
    {
        var gone = pair.Difference.GoneMembers;
        var added = pair.AddedMembers.ToList();

        return pair
            .Target.Members.Select(after =>
                (
                    Before: pair.Source.Member(after.Name)
                        ?? gone.FirstOrDefault(x =>
                            added.Contains(after)
                            && x.Column is not null
                            && x.Column == after.Column
                        ),
                    After: after
                )
            )
            .Where(x => x.Before is { } before && IsOneColumn(pair, before, x.After))
            .Select(x => new ConvertedMember(pair, x.Before!, x.After));
    }

    private static bool IsOneColumn(EntityPair pair, MemberShape before, MemberShape after) =>
        before.IsReference != after.IsReference
        && !IsFilledByTheDatabase(before)
        && !IsFilledByTheDatabase(after)
        && HeldBy(pair.Source, before) is { } held
        && held == HeldBy(pair.Target, after)
        // SQL is not read, and may name the column by the name that it loses (061).
        && (before.Column == after.Column || !HasSql(pair.Source));

    private static bool IsFilledByTheDatabase(MemberShape member) =>
        member.IsGenerated || member.IsConcurrency || member.IsComputed;

    private static bool HasSql(EntityShape entity) =>
        entity.Constraints.Any(x => x.Declaration?.Sql is not null)
        || entity.Indexes.Any(x => x.Declaration.Sql is not null);

    // Null for a relation that has not one column of its own.
    private static ReferenceOwnColumn? HeldBy(EntityShape entity, MemberShape member) =>
        member.IsReference
            ? entity.SingleOwnColumnOf(member)
            : new ReferenceOwnColumn(member.Type, member.ColumnType, member.Size);
}
