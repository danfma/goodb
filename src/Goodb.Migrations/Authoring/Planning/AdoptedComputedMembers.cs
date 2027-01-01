using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.Migrations.Authoring.Writing;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// The members that the database computes (116) of an entity that is adopted (049), with what names them: <c>adopt entity</c>
/// says what an external declaration may have, and that has none of them.
/// </summary>
internal static class AdoptedComputedMembers
{
    private const string AlreadyThere =
        "The table has the column: apply refuses it unless the database computes the same in it.";

    /// <summary>The entity as <c>adopt entity</c> says it.</summary>
    public static EntityPair Without(EntityPair pair) =>
        pair with
        {
            Target = pair.Target.Without(NamesIn(pair)),
        };

    /// <summary>What takes the entity from there to what the project declares.</summary>
    public static IReadOnlyList<ChangeLine> LinesOf(EntityPair pair)
    {
        var names = NamesIn(pair);
        var target = pair.Target;

        return
        [
            .. target.Members.Where(x => x.IsComputed).Select(Member),
            .. target
                .Constraints.Where(x =>
                    x.NamedMembers.Any(names.Contains)
                    && !DeclarationText.IsWrittenOnMember(target.Model, x.Declaration!)
                )
                .Select(x => new ChangeLine(
                    $"add {DeclarationText.OfEntity(x.Declaration!, x.Members)}",
                    [EntityChanges.MayFail]
                )),
            .. target
                .Indexes.Where(x => x.Declaration.NamedMembers.Any(names.Contains))
                .Select(Index),
        ];

        ChangeLine Member(MemberShape member)
        {
            var isThere = pair.Source.Member(member.Name) is not null;

            return ChangeLine.Writing(
                isThere ? "adopt" : "add",
                DeclarationText.Member(target.Model, member.Name),
                comments: [isThere ? AlreadyThere : EntityChanges.WritesTheTableAgain]
            );
        }

        ChangeLine Index(ComparedIndex index)
        {
            var isThere = pair.Source.Indexes.Any(index.SaysTheSameAs);

            return new ChangeLine(
                $"{(isThere ? "adopt" : "add")} {DeclarationText.OfIndex(index.Declaration)}",
                !isThere && index.Declaration.IsUnique ? [EntityChanges.MayFail] : null
            );
        }
    }

    private static HashSet<string> NamesIn(EntityPair pair) =>
        [.. pair.Target.Members.Where(x => x.IsComputed).Select(x => x.Name)];
}
