using System.Linq;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Replay;

/// <summary>
/// The statement with its calls told apart (105): a name that the module declares a function of at that statement is that
/// function, and any other of the language is the language's.
/// </summary>
internal static class LanguageCallsOfStatement
{
    public static StructuralStatement WithLanguageCalls(
        this StructuralStatement statement,
        ReplayedDatabase database
    ) =>
        statement switch
        {
            CreateEntity x => Of(x, CallsIn(database, x.Entity.Module!)),
            AlterEntity x => Of(x, CallsIn(database, x.Entity.Module!)),
            _ => statement,
        };

    private static LanguageCalls CallsIn(ReplayedDatabase database, string module) =>
        new(x => database.Module(module)?.Function(x) is not null) { AreAsWritten = true };

    private static CreateEntity Of(CreateEntity statement, LanguageCalls calls) =>
        statement with
        {
            Members = new EquatableArray<MigrationMember>([
                .. statement.Members.Select(x => Of(x, calls)),
            ]),
            Indexes = new EquatableArray<IndexModel>([.. statement.Indexes.Select(calls.Of)]),
            Constraints = calls.Of(statement.Constraints),
        };

    private static AlterEntity Of(AlterEntity statement, LanguageCalls calls) =>
        statement with
        {
            Changes = new EquatableArray<MemberChange>([
                .. statement.Changes.Select(x =>
                    x switch
                    {
                        AddMember add => add with { Member = Of(add.Member, calls) },
                        AlterMember alter => alter with { Member = Of(alter.Member, calls) },
                        RestoreMember restore => restore with
                        {
                            Member = Of(restore.Member, calls),
                        },
                        AddEntityAnnotation added => added with
                        {
                            Constraint = calls.Of(added.Constraint),
                        },
                        AddIndex index => index with { Index = calls.Of(index.Index) },
                        _ => x,
                    }
                ),
            ]),
        };

    private static MigrationMember Of(MigrationMember member, LanguageCalls calls) =>
        member with
        {
            Parsed = member.Parsed switch
            {
                ValueMember x => x with
                {
                    Property = calls.Of(x.Property),
                    Indexes = [.. x.Indexes.Select(calls.Of)],
                },
                var other => other with { Indexes = [.. other.Indexes.Select(calls.Of)] },
            },
            Fill = member.Fill is GivenFill fill
                ? new GivenFill(calls.Of(fill.Value))
                : member.Fill,
        };
}
