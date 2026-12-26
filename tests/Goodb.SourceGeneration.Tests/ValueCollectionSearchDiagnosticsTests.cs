using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A question that a collection of values does not answer (037) is a build error that says why.</summary>
public sealed class ValueCollectionSearchDiagnosticsTests
{
    private const string Schema = """
        module app;
        entity Product {
          @primary id: Long;
          name: String;
          nick: String?;
          tags: Set<String>;
          images: List<String>;
          titles: Map<String, String>;
        }
        """;

    [Test]
    [Arguments("where p.tags == p.tags", "ORM070")]
    [Arguments("where p.images < p.images", "ORM070")]
    [Arguments("where p.tags != set", "compares it with '!='")]
    [Arguments("where p.tags == set", "a collection is searched with")]
    [Arguments("where set == p.tags", "a collection is searched with")]
    [Arguments("where p.titles == map", "a collection is searched with")]
    [Arguments("where p.tags in set", "a collection is searched with")]
    [Arguments("order by p.tags", "sorts by it")]
    [Arguments("order by p.titles", "sorts by it")]
    [Arguments("group p by p.tags into g", "'group' is not supported")]
    [Arguments("where p.tags.Contains(p.nick)", "can be null")]
    [Arguments("where p.tags.Contains(1)", "not a value of type String")]
    [Arguments("where p.tags.Contains()", "takes one argument")]
    [Arguments("where p.tags.Contains(\"a\", \"b\")", "takes one argument")]
    [Arguments("where p.titles.Contains(\"a\")", "ContainsKey")]
    [Arguments("where \"a\" in p.titles", "ContainsKey")]
    [Arguments("where p.tags.ContainsKey(\"a\")", "a method of a Map")]
    [Arguments("where p.images.Any(x => x == \"a\")", "does not exist yet")]
    [Arguments("where p.tags.Count(x => x == \"a\") > 0", "takes no condition")]
    [Arguments("where p.tags.StartsWith(\"a\")", "does not exist yet")]
    [Arguments("where p.tags like \"a\"", "not a Set<String>")]
    [Arguments("where p.name in set", "'in' takes a list")]
    public async Task A_question_that_cannot_be_is_refused(string clause, string said)
    {
        var select = clause.StartsWith("group", System.StringComparison.Ordinal)
            ? "select { key = g.Key }"
            : "select p";
        var diagnostics = Filled.Diagnostics(
            Schema,
            "query q(set: Set<String>, map: Map<String, String>) "
                + $"{{ from p in Product {clause} {select} }}"
        );

        await Assert.That(string.Join('\n', diagnostics)).Contains(said);
    }

    [Test]
    [Arguments("from p in Product select distinct { tags = p.tags }", "ORM143")]
    public async Task A_shape_that_cannot_be_is_refused(string body, string said)
    {
        var diagnostics = Filled.Diagnostics(Schema, $"query q() {{ {body} }}");

        await Assert.That(string.Join('\n', diagnostics)).Contains(said);
    }

    // The operators a GIN index serves; the conformance tests show that it does.
    [Test]
    [Arguments("p.tags.Contains(\"a\")", "\"tags\" @> ARRAY[CAST(")]
    [Arguments("\"a\" in p.tags", "\"tags\" @> ARRAY[CAST(")]
    [Arguments("p.titles.ContainsKey(\"a\")", "\"titles\" ? CAST(")]
    public async Task PostgreSql_searches_with_the_operator_of_a_gin_index(
        string condition,
        string written
    )
    {
        var generated = Filled.Generated(
            Schema,
            $"query q() {{ from p in Product where {condition} select p }}"
        );

        await Assert.That(generated).Contains(written);
    }
}
