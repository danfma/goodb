using Goodb.Migrations.Applying;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests;

/// <summary>Feature 063: the key of an index is compared by its parts, and not by how they are said.</summary>
public sealed class IndexAgreementTests
{
    [Test]
    public async Task A_column_called_as_a_direction_reads_is_not_that_direction()
    {
        var declared = new IndexDef(
            "i",
            new EquatableArray<IndexColumn>([new IndexColumn("code desc", Descending: false)]),
            IsUnique: false,
            Condition: null
        );

        var found = new FoundIndex(
            IsUnique: false,
            Method: null,
            [KeyColumn.From("code", isDescending: true)],
            Included: [],
            HasCondition: false
        );

        var differences = IndexAgreement.Differences(
            declared,
            found,
            method: null,
            static x => x,
            StringComparer.Ordinal,
            SqliteRenderer.Instance
        );

        await Assert.That(differences.Single()).Contains("its key is (code desc), and not");
    }
}
