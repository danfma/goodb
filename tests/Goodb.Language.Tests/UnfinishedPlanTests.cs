using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Command;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Projects;
using Goodb.SourceGeneration.Query;
using Goodb.SourceGeneration.Schema;
using Goodb.SourceGeneration.Views;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using NamingConvention = Goodb.SourceGeneration.Emit.NamingConvention;

namespace Goodb.Language.Tests;

// Feature 036 (FR-009): a unit that anything is left out of has no plan.
public sealed class UnfinishedPlanTests
{
    private const string Schema = "module app; entity User { id: Int @primary; name: String } ";

    private static readonly ProjectSettings Settings = new(
        "",
        "",
        NamingConvention.SnakeCase,
        default
    );

    [Test]
    [Arguments("query q(x: In) { from u in User select u }")]
    [Arguments("query q() { from u in User where u.id == 1")]
    [Arguments("mutation m(id: Int, x: In) { delete User u where u.id == id }")]
    [Arguments("mutation m(id: Int) { delete User u where u.id == id")]
    [Arguments("mutation m(id: Int) { insert User u { u.id = id; u.name = \"a\"; u.name = } }")]
    public async Task A_unit_that_anything_is_left_out_of_has_no_plan(string unit)
    {
        await Assert.That(PlansOf(unit)).IsEqualTo(0);
    }

    [Test]
    [Arguments("query q(x: Int) { from u in User where u.id == x select u }")]
    [Arguments("mutation m(id: Int) { delete User u where u.id == id }")]
    public async Task A_whole_unit_has_its_plan(string unit)
    {
        await Assert.That(PlansOf(unit)).IsEqualTo(1);
    }

    private static int PlansOf(string unit)
    {
        var file = ProjectCheck
            .Run([new ProjectFile("schema/app.goql", Schema + unit)], Settings)
            .Files[0];

        var entities = EntitiesWithViews.Of([file.Schema], Settings);
        var queries = QueryJudge.Judge(QueryFile.Of(file.Path, file.Units), entities);
        var mutations = MutationJudge.Judge(CommandFile.Of(file.Path, file.Units), entities);

        return queries.Queries.Count + mutations.Mutations.Count;
    }
}
