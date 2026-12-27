using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Planning.Blocking;

/// <summary>A member cannot be written while another, live or kept, has the column it takes.</summary>
internal static class SharedColumnRule
{
    public static void Apply(SchemaMatch match, Blockage blockage)
    {
        foreach (var pair in match.Pairs.Where(x => !x.IsDeclaredWhole))
        {
            foreach (var member in pair.Target.Members)
            {
                if (HolderOf(pair, member) is { } holder)
                {
                    blockage.Block(
                        pair.QualifiedName,
                        $"`{pair.Name}.{member.Name}` takes the column \"{member.Column}\" of `{holder}`: decide "
                            + "between a rename and another column."
                    );

                    blockage.Block(
                        pair.QualifiedName,
                        $"alter entity {pair.Name} {{ rename {holder} to {member.Name}; }}"
                    );
                }
            }
        }
    }

    // The member, live and leaving or kept, whose column a member that is new to the column would take.
    private static string? HolderOf(EntityPair pair, MemberShape member)
    {
        var old = pair.Source.Member(member.Name);

        if (old is not null && Shares(old, member.Columns))
        {
            return null;
        }

        var live = pair.Source.Members.FirstOrDefault(x =>
            x.Name != member.Name
            && Shares(x, member.Columns)
            // Two members that stay and exchange their columns are renamed through a name aside.
            && (old is null || pair.Target.Member(x.Name) is null)
        );

        return live?.Name
            ?? pair.KeptColumns.FirstOrDefault(x =>
                x.Member != member.Name && x.Parts.Any(part => IsAmong(part.Column, member.Columns))
            )?.Member;
    }

    private static bool Shares(MemberShape holder, IEnumerable<string> columns) =>
        holder.Columns.Any(x => IsAmong(x, columns));

    private static bool IsAmong(string column, IEnumerable<string> columns) =>
        columns.Any(x => MemberDeclarations.IsSameName(x, column));
}
