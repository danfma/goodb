using System.Linq;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Projects;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using NamingConvention = Goodb.SourceGeneration.Emit.NamingConvention;

namespace Goodb.Language.Tests;

// Feature 098: a list of several queries that is still being written says that it is unfinished, and no rule beside it.
public sealed class CombinedQueriesUnfinishedTests
{
    private const string Schema =
        "module app; entity Payment { id: Int @primary; amount: Decimal } entity Refund { id: Int @primary; reason: String? } ";

    private static readonly ProjectSettings Settings = new(
        "",
        "",
        NamingConvention.SnakeCase,
        default
    );

    [Test]
    [Arguments("from e in (")]
    [Arguments("from e in (from p in Payment")]
    [Arguments("from e in (from p in Payment select {")]
    [Arguments("from e in (from p in Payment select { p.id; x = null")]
    [Arguments("from e in (from p in Payment select { p.id } also")]
    [Arguments("from e in (from p in Payment select { p.id; p.amount } also from")]
    [Arguments(
        "from e in (from p in Payment select { p.id; p.amount } also from r in Refund select { r.id"
    )]
    [Arguments(
        "from e in (from p in Payment select { p.id; p.amount } also from r in Refund select { r.id }"
    )]
    [Arguments("let a = (from p in Payment select { p.id }) from")]
    [Arguments("let a = (from p in Payment select { p.id }) from e in")]
    [Arguments("let a = (from p in Payment select { p.id }) from e in (a also")]
    [Arguments("from p in Payment select { p.id } also")]
    [Arguments("from p in Payment select { p.id } also from r in")]
    [Arguments("from p in Payment select { p.id; p.amount } also from r in Refund select { r.id")]
    public async Task A_query_cut_short_breaks_no_rule_of_the_members(string typed)
    {
        var ids = ProjectCheck
            .Run([new ProjectFile("schema/app.goql", Schema + "query q() { " + typed)], Settings)
            .Diagnostics.Select(x => x.Descriptor.Id)
            .ToList();

        await Assert.That(ids).IsNotEmpty();
        await Assert.That(ids).DoesNotContain("ORM686");
        await Assert.That(ids).DoesNotContain("ORM687");
    }
}
