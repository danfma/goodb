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

    // What the unit itself gives the name to comes before the module, wherever a source stands.
    [Test]
    [Arguments("let Label = (from t in Tag select t.id) select { n = Label.Count() }", "")]
    [Arguments("let Label = o.total select { n = (from t in Label select t.id) }", "ORM140")]
    [Arguments("let Label = o.total join t in Label on t.id == o.id select { o.id }", "ORM140")]
    [Arguments("select { n = (from t in Many select t.id) }", "ORM140")]
    [Arguments("join t in Many on t.id == o.id select { o.id }", "ORM140")]
    [Arguments("where o.id == Sale select { n = (from s in Sale select s.id) }", "")]
    [Arguments("where o.id == Tag select { n = (from t in Tag select t.id) }", "")]
    public async Task A_name_of_the_unit_comes_before_one_of_the_module(
        string clauses,
        string expected
    )
    {
        var schema = $"{Schema}\n{Aliases} alias Many = Tag;";
        var units =
            $"query read(Sale: Long, Tag: Long, Many: List<Long>) {{ from o in Order {clauses} }}";

        await Assert
            .That(string.Join(' ', Filled.Diagnostics(schema, units).Select(x => x[..6])))
            .IsEqualTo(expected);
    }

    // A row is never a source, so its name says nothing of one.
    [Test]
    public async Task A_row_may_have_the_name_of_the_alias_it_is_read_with()
    {
        var units = Read("from Label in Order select { n = (from t in Label select t.id) }");

        await Assert.That(Filled.Diagnostics($"{Schema}\n{Aliases}", units)).IsEmpty();
        await Assert.That(Filled.CompileErrors($"{Schema}\n{Aliases}", units)).IsEmpty();
    }

    // Each 'let' names those above it; the names of the records are found without following a circle.
    [Test]
    [Arguments("let x = y let y = x select { n = x }")]
    [Arguments("let x = y let y = z let z = x select { n = z }")]
    [Arguments("let x = x select { n = x }")]
    [Arguments("select { n = (from t in Tag let x = y let y = x select { v = x }) }")]
    public async Task Lets_that_name_each_other_are_refused(string clauses)
    {
        var diagnostics = Filled.Diagnostics(Schema, Read($"from o in Order {clauses}"));

        await Assert.That(diagnostics).IsNotEmpty();
        await Assert.That(diagnostics.Any(x => x[..6] == "CS8785")).IsFalse();
    }

    [Test]
    public async Task Rows_that_are_counted_have_no_record_to_name()
    {
        const string Tags = """
            module app;
            entity Order { @primary id: Long; tags: Bag<Tag>; }
            entity Tag { @primary id: Long; order: Order; label: String; }
            """;

        var units = Read(
            "from o in Order select { n = (from Label in o.tags select Label { label }).Count() }"
        );

        await Assert.That(Filled.Diagnostics(Tags, units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Tags, units)).IsEmpty();
    }

    [Test]
    public async Task A_path_to_a_collection_is_as_long_as_any_other()
    {
        const string Nodes = """
            module app;
            entity Node { @primary id: Long; up: Node; kids: Bag<Node>; }
            """;

        var path = string.Concat(Enumerable.Repeat(".up", 40));

        var diagnostics = Filled.Diagnostics(
            Nodes,
            Read($"from n in Node select {{ v = (from k in n{path}.kids select k.id) }}")
        );

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).Contains("at most 32 members");
    }

    [Test]
    [Arguments("from o in Order join t in Nothing on t.id == o.id select { o.id }", "Nothing")]
    [Arguments("from o in Order select { n = (from t in Nothing select t.id) }", "Nothing")]
    [Arguments("from o in Order select o { nothing }", "nothing")]
    [Arguments("from o in Order select o { nothing: { id } }", "nothing")]
    public async Task A_problem_is_told_where_it_is_written(string query, string written)
    {
        var text = $"{Schema}\n{Read(query)}";

        var location = GeneratedOutput.Run(text).Diagnostics.Single().Location.SourceSpan;

        await Assert.That(text.Substring(location.Start, location.Length)).IsEqualTo(written);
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
