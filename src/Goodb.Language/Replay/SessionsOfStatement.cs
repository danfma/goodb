using System.Linq;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Composition;
using Goodb.SourceGeneration.Parsing.Migrations;

namespace Goodb.SourceGeneration.Replay;

/// <summary>
/// The statement with the session values of the module of its entity written without it (123), as a schema has them: a file by hand
/// may write the module of its own.
/// </summary>
internal static class SessionsOfStatement
{
    public static StructuralStatement WithOwnSessions(this StructuralStatement statement) =>
        statement switch
        {
            CreateEntity x => Of(x, x.Entity.Module!),
            AlterEntity x => Of(x, x.Entity.Module!),
            _ => statement,
        };

    private static CreateEntity Of(CreateEntity statement, string module) =>
        statement with
        {
            Members = new EquatableArray<MigrationMember>([
                .. statement.Members.Select(x => Of(x, module)),
            ]),
            Policies = new EquatableArray<PolicyModel>([
                .. statement.Policies.Select(x => Of(x, module)),
            ]),
        };

    private static AlterEntity Of(AlterEntity statement, string module) =>
        statement with
        {
            Changes = new EquatableArray<MemberChange>([
                .. statement.Changes.Select(x =>
                    x switch
                    {
                        AddMember add => add with { Member = Of(add.Member, module) },
                        AlterMember alter => alter with { Member = Of(alter.Member, module) },
                        RestoreMember restore => restore with
                        {
                            Member = Of(restore.Member, module),
                        },
                        AddPolicy add => add with { Policy = Of(add.Policy, module) },
                        RemovePolicy remove => remove with { Policy = Of(remove.Policy, module) },
                        _ => x,
                    }
                ),
            ]),
        };

    private static MigrationMember Of(MigrationMember member, string module) =>
        member.Parsed is ValueMember value
            ? member with
            {
                Parsed = value with
                {
                    Property = SessionsOfEntity.Renamed(value.Property, x => x.SeenFrom(module)),
                },
            }
            : member;

    private static PolicyModel Of(PolicyModel policy, string module) =>
        SessionsOfEntity.Renamed(policy, x => x.SeenFrom(module));
}
