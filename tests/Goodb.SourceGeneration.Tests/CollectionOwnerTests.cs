using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary><c>owner:</c>, which says by which reference the elements of a collection belong to it (034).</summary>
public sealed class CollectionOwnerTests
{
    private const string Others = """
        entity Post {
          id: Long @primary;
          writer: User;
          editor: User?;
          blog: Blog?;
          title: String;
        }
        entity Blog { id: Long @primary; }
        """;

    private const string Query = "query read() { from u in User select u { written: { id } } }";

    [Test]
    public async Task Each_collection_is_of_its_own_reference()
    {
        var schema = Schema("written: Set<Post>(owner: writer); edited: Bag<Post>(owner: editor);");
        const string Units =
            "query read() { from u in User select u { written: { id }, edited: { id } } }";

        var generated = Filled.Generated(schema, Units);

        await Assert.That(Filled.Diagnostics(schema, Units)).IsEmpty();
        await Assert.That(generated).Contains("\"written\".\"writer_id\" = \"u\".\"id\"");
        await Assert.That(generated).Contains("\"edited\".\"editor_id\" = \"u\".\"id\"");
        await Assert.That(Filled.CompileErrors(schema, Units)).IsEmpty();
    }

    [Test]
    public async Task Two_references_without_an_owner_show_how_to_name_one()
    {
        var diagnostics = Filled.Diagnostics(Schema("written: Set<Post>;"), Query);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM039 ");
        await Assert.That(diagnostics[0]).Contains("(owner: writer)");
    }

    [Test]
    [Arguments("missing")]
    [Arguments("title")]
    [Arguments("blog")]
    [Arguments("id")]
    public async Task An_owner_that_is_no_reference_back_is_refused(string owner)
    {
        var diagnostics = Filled.Diagnostics(Schema($"written: Set<Post>(owner: {owner});"), Query);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM301 ");
        await Assert.That(diagnostics[0]).Contains($"'{owner}'");
        await Assert.That(diagnostics[0]).Contains("writer, editor");
    }

    [Test]
    [Arguments("written: Set<Post>(owner: \"writer\");")]
    [Arguments("written: Set<Post>(owner: [writer]);")]
    [Arguments("written: Set<Post>(owner: writer desc);")]
    public async Task An_owner_of_another_form_is_refused_once(string member)
    {
        var diagnostics = Filled.Diagnostics(Schema(member), Query);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM300 ");
    }

    [Test]
    public async Task An_inherited_collection_takes_the_owner_of_the_entity_that_inherits_it()
    {
        const string Schema = """
            module app;
            abstract entity Staffed { assigned: Set<Job>(owner: assignee); }
            entity Team extending Staffed { id: Long @primary; }
            entity Job { id: Long @primary; assignee: Team; reviewer: Team; }
            """;

        const string Units = "query read() { from t in Team select t { assigned: { id } } }";

        await Assert.That(Filled.Diagnostics(Schema, Units)).IsEmpty();
        await Assert
            .That(Filled.Generated(Schema, Units))
            .Contains("\"assigned\".\"assignee_id\" = \"t\".\"id\"");
    }

    [Test]
    public async Task An_entity_that_contains_itself_names_its_owner()
    {
        const string Schema = """
            module app;
            entity Folder {
              id: Long @primary;
              parent: Folder?;
              previous: Folder?;
              children: Set<Folder>(owner: parent);
              successors: Bag<Folder>(owner: previous);
            }
            """;

        const string Units =
            "query read() { from f in Folder select f { children: { id }, successors: { id } } }";

        await Assert.That(Filled.Diagnostics(Schema, Units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Units)).IsEmpty();
    }

    // The unit that reads the collection adds nothing to what the schema already says.
    [Test]
    public async Task A_map_is_unique_in_the_owner_it_names()
    {
        const string Member = "written: Map<String, Post>(key: title, owner: writer);";

        var refused = Filled.Diagnostics(Schema(Member), Query);

        await Assert.That(refused).Count().IsEqualTo(1);
        await Assert.That(refused[0]).StartsWith("ORM179 ");
        await Assert.That(refused[0]).Contains("unique(writer, title);");
        await Assert
            .That(Filled.Diagnostics(Schema(Member, "unique(writer, title);"), Query))
            .IsEmpty();
    }

    [Test]
    public async Task The_options_already_written_stay_where_an_annotation_was()
    {
        var diagnostics = Filled.Diagnostics(
            Schema("@order_by(id) written: List<Post>(owner: writer);"),
            Query
        );

        await Assert.That(diagnostics[0]).StartsWith("ORM105 ");
        await Assert
            .That(diagnostics[0])
            .Contains("'written: List<Post>(order: id, owner: writer);'");
    }

    private static string Schema(string member, string rules = "") =>
        $"module app;\nentity User {{ id: Long @primary; {member} }}\n"
        + (
            string.IsNullOrEmpty(rules)
                ? Others
                : Others.Replace(
                    "  title: String;\n}",
                    $"  title: String;\n  rules {{ {rules} }}\n}}"
                )
        );
}
