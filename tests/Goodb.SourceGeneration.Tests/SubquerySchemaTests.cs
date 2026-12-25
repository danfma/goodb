using System.Linq;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>What the schema says of an entity and of a collection (034, 035), in what 026 reads of them.</summary>
public sealed class SubquerySchemaTests
{
    private const string Schema = """
        module app;
        entity Order { @primary id: Long; total: Int; }
        entity Tag { @primary id: Long; order: Order; }
        """;

    private const string Aliases = "alias Sale = Order; alias Label = Tag;";

    [Test]
    [Arguments(
        "from o in Order select { n = (from t in Tag where t.order.id == o.id select t.id) }"
    )]
    [Arguments(
        "from o in Order select { n = (from t in Tag where t.id == o.id select t.id).Count() }"
    )]
    [Arguments("from o in Order join t in Tag on t.id == o.id select { o.id, tag = t.id }")]
    [Arguments("from o in Order left join t in Tag on t.id == o.id select { o.id, tag = t?.id }")]
    [Arguments(
        "from o in Order let n = (from t in Tag select t.id) select { o.id, n = n.Count() }"
    )]
    public async Task An_alias_is_the_entity_wherever_a_query_reads_one(string query)
    {
        var aliased = query.Replace("in Order", "in Sale").Replace("in Tag", "in Label");
        var schema = $"{Schema}\n{Aliases}";

        await Assert.That(Filled.Diagnostics(schema, Read(query))).IsEmpty();
        await Assert.That(Filled.CompileErrors(schema, Read(aliased))).IsEmpty();

        // The snapshot of the schema holds the text of the file, which is all that may differ.
        var generated = Filled
            .Generated(schema, Read(aliased))
            .Replace("in Sale", "in Order")
            .Replace("in Label", "in Tag");

        await Assert.That(generated).IsEqualTo(Filled.Generated(schema, Read(query)));
    }

    [Test]
    [Arguments("from o in Order select { n = (from t in Broken select t.id) }")]
    [Arguments("from o in Order join t in Broken on t.id == o.id select { o.id, tag = t.id }")]
    public async Task A_broken_alias_is_reported_where_it_is_declared_alone(string query)
    {
        var diagnostics = Filled.Diagnostics($"{Schema}\nalias Broken = Nothing;", Read(query));

        await Assert.That(diagnostics.Select(x => x[..6])).IsEquivalentTo(["ORM320"]);
    }

    [Test]
    public async Task A_name_of_the_query_is_not_the_alias_of_the_module()
    {
        const string Units =
            "query read() { from o in Order let Label = (from t in Tag select t.id) select { n = Label.Count() } }";

        await Assert.That(Filled.Diagnostics($"{Schema}\n{Aliases}", Units)).IsEmpty();
    }

    [Test]
    [Arguments("u.written.Count()", "writer_id")]
    [Arguments("u.edited.Sum(p => p.size)", "editor_id")]
    [Arguments("(from p in u.edited select p.id)", "editor_id")]
    public async Task A_collection_is_read_by_the_reference_that_owns_it(
        string value,
        string column
    )
    {
        const string Posts = """
            module app;
            entity User {
              @primary id: Long;
              written: Set<Post>(owner: writer);
              edited: Bag<Post>(owner: editor);
            }
            entity Post { @primary id: Long; writer: User; editor: User?; size: Int; }
            """;

        var units = Read($"from u in User select {{ v = {value} }}");
        var other = column == "writer_id" ? "editor_id" : "writer_id";
        var query = Filled.Generated(Posts, units).Split("Read").Skip(1);

        await Assert.That(Filled.Diagnostics(Posts, units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Posts, units)).IsEmpty();
        await Assert.That(query.Any(x => x.Contains($".\"{column}\" = \"u\".\"id\""))).IsTrue();
        await Assert.That(query.Any(x => x.Contains($".\"{other}\" = \"u\".\"id\""))).IsFalse();
    }

    [Test]
    public async Task Two_references_back_ask_for_the_owner()
    {
        const string Posts = """
            module app;
            entity User { @primary id: Long; written: Set<Post>; }
            entity Post { @primary id: Long; writer: User; editor: User; }
            """;

        var diagnostics = Filled.Diagnostics(
            Posts,
            Read("from u in User select { n = u.written.Count() }")
        );

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM039 ");
        await Assert.That(diagnostics[0]).Contains("(owner: writer)");
    }

    // The schema says it already, so the aggregate adds nothing.
    [Test]
    [Arguments("(owner: missing)", "ORM301")]
    [Arguments("(owner: \"writer\")", "ORM300")]
    public async Task An_owner_that_is_refused_is_refused_once(string options, string expected)
    {
        var schema = $$"""
            module app;
            entity User { @primary id: Long; written: Set<Post>{{options}}; }
            entity Post { @primary id: Long; writer: User; editor: User; }
            """;

        var diagnostics = Filled.Diagnostics(
            schema,
            Read("from u in User select { n = u.written.Count() }")
        );

        await Assert.That(diagnostics.Select(x => x[..6])).IsEquivalentTo([expected]);
    }

    // What the shape computes under the name of the key would compare elements that are not the same.
    [Test]
    [Arguments("id = 1")]
    [Arguments("id = u.id")]
    public async Task A_computed_member_is_not_the_key_of_a_set(string member)
    {
        const string Posts = """
            module app;
            entity User { @primary id: Long; written: Set<Post>; }
            entity Post { @primary id: Long; writer: User; title: String; }
            """;

        var diagnostics = Filled.Diagnostics(
            Posts,
            Read($"from u in User select u {{ written: {{ {member}, title }} }}")
        );

        await Assert.That(diagnostics.Any(x => x[..6] == "ORM303")).IsTrue();
    }

    private static string Read(string query) => $"query read() {{ {query} }}";
}
