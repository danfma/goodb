using Goodb.SourceGeneration.Projects;

namespace Goodb.SourceGeneration.Names;

/// <summary>What the names of a record, of its members and of the items of a list name (055).</summary>
public sealed class RecordNameTests
{
    private const string Text = """
        module app;

        entity Step { id: Long @primary @generated; label: String; }

        record NewStep { label: String; }

        mutation add_steps(steps: List<NewStep>, one: NewStep) {
            with first = (insert Step a { a.label = one.label })
            insert Step s from row in steps { s.label = row.label }
        }
        """;

    [Test]
    [Arguments("row in", 0, "RowAlias")]
    [Arguments("row.label", 0, "RowAlias")]
    [Arguments("row.label", 4, "Member")]
    [Arguments("steps {", 0, "Parameter")]
    [Arguments("one.label", 0, "Parameter")]
    [Arguments("one.label", 4, "Member")]
    public async Task Each_name_is_said(string marker, int skip, string kind)
    {
        var names = new NameIndex();
        var project = ProjectCheck.Run(
            [new ProjectFile("/sample/app.goql", Text)],
            RepositoryProjects.Settings,
            names
        );
        var at = Text.IndexOf(marker, StringComparison.Ordinal) + skip;

        await Assert.That(project.Diagnostics).IsEmpty();
        await Assert.That(names.At("/sample/app.goql", at)?.Kind.ToString()).IsEqualTo(kind);
    }
}
