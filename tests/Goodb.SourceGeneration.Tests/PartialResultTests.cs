using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A user adds members to a generated result record, as to an entity (045).</summary>
public sealed class PartialResultTests
{
    private const string Schema = """
        module app;

        entity Person { id: Int @primary; first: String; boss: Person?; }

        query flat() { from p in Person select { p.id p.first } }

        query shaped() { from p in Person select p { first, boss: { first } } }

        function fold(value: String): String = "fold";

        query called(text: String) { select { text = fold(text) } }

        mutation add(id: Int, first: String) {
          insert Person p { p.id = id p.first = first } returning { p.id p.first }
        }
        """;

    [Test]
    public async Task Users_add_members_to_every_kind_of_result_record()
    {
        var errors = GeneratedCodeCompilation.Errors(
            Schema,
            """
            namespace Schema.App
            {
                public sealed partial record FlatResult
                {
                    public int Doubled => Id * 2;
                }

                public sealed partial record ShapedResult
                {
                    public string Shout => First.ToUpperInvariant();
                }

                public sealed partial record ShapedResultBoss
                {
                    public int Length => First.Length;
                }

                public sealed partial record CalledResult
                {
                    public int Length => Text.Length;
                }

                public sealed partial record AddResult
                {
                    public string Both => Id + First;
                }
            }
            """
        );

        await Assert.That(errors.Select(x => x.ToString())).IsEmpty();
    }
}
