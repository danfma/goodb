using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>What a name says of a collection with a table (048): one that <c>let</c> gives it, and that of its table.</summary>
public sealed class CollectionTableNameTests
{
    private const string Schema = """
        module app;
        entity Product {
          id: Long @primary;
          tags: Set<String>(table: "product_tags");
        }
        """;

    [Test]
    [Arguments("where t.Contains(tag)")]
    [Arguments("where tag in t")]
    [Arguments("where any(from x in t where x == tag)")]
    public async Task A_name_of_a_collection_is_asked_as_the_collection(string filter)
    {
        var units =
            $"query q(tag: String) {{ from p in Product let t = p.tags {filter} select p {{ id }} }}";

        await Assert.That(Filled.Diagnostics(Schema, units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, units)).IsEmpty();
    }

    [Test]
    public async Task An_entity_may_be_named_as_the_table_of_a_collection_would_be()
    {
        const string schema = """
            module app;
            entity Product {
              id: Long @primary;
              tags: Set<String>(table: "labels");
            }
            entity Product_tags { id: Long @primary; }
            """;
        const string units = "query q() { from p in Product select p { id } }";

        await Assert.That(Filled.Diagnostics(schema, units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(schema, units)).IsEmpty();
    }
}
