using System.Linq;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Projects;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using NamingConvention = Goodb.SourceGeneration.Emit.NamingConvention;

namespace Goodb.Language.Tests;

// Feature 078: a file that is still being written says no more of 'a.x ??= v' than of 'a.x = a.x ?? v' (036).
public sealed class CoalesceAssignmentUnfinishedTests
{
    private const string Unit =
        "module app; entity Owner { id: Int @primary; name: String; } "
        + "entity Lease { id: Int @primary; note: String?; owner: Owner?; tags: Set<String>; count: Int; } "
        + "mutation m(id: Int) { update Lease l where l.id == id set { ";

    private static readonly ProjectSettings Settings = new(
        "",
        "",
        NamingConvention.SnakeCase,
        default
    );

    [Test]
    [Arguments("session")]
    [Arguments("l.tags")]
    [Arguments("l.count")]
    [Arguments("\"a\" == \"b\"")]
    [Arguments("l.owner.nam")]
    [Arguments("l.nothing")]
    public async Task A_file_cut_short_says_what_the_long_form_says(string typed)
    {
        var shorthand = DiagnosticsOf($"l.note ??= {typed}");
        var longForm = DiagnosticsOf($"l.note = l.note ?? {typed}");

        await Assert.That(shorthand).IsEquivalentTo(longForm);
    }

    // The member stands before '??=', and a collection or a required member is refused where it stands.
    [Test]
    [Arguments("tags", "session")]
    [Arguments("tags", "l.tags")]
    [Arguments("count", "session")]
    [Arguments("tags", "p")]
    public async Task A_member_that_takes_no_fallback_says_it_as_the_long_form_does(
        string member,
        string typed
    )
    {
        var shorthand = DiagnosticsOf($"l.{member} ??= {typed}");
        var longForm = DiagnosticsOf($"l.{member} = l.{member} ?? {typed}");

        await Assert.That(shorthand).IsEquivalentTo(longForm);
    }

    private static string[] DiagnosticsOf(string assignment) =>
        [
            .. ProjectCheck
                .Run([new ProjectFile("schema/app.goql", Unit + assignment)], Settings)
                .Diagnostics.Select(x => x.Descriptor.Id),
        ];
}
