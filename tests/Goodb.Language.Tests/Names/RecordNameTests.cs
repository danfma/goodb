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

    // 039, 049, 055: definition and references across files and modules for a record's member types.
    [Test]
    public async Task A_record_member_type_in_another_file_or_module_resolves_definition_and_references()
    {
        const string venues = """
            module app;

            entity Venue {
              tenant: Int;
              id: Int;

              rules {
                primary(tenant, id);
              }
            }
            """;

        const string other = """
            module other;

            scalar Code extending String;

            entity Room {
              tenant: Int;
              id: Int;

              rules {
                primary(tenant, id);
              }
            }
            """;

        const string records = """
            module app;

            record Booking {
              venue: Venue;
              room: other.Room;
              code: other.Code;
            }
            """;

        var names = new NameIndex();

        var project = ProjectCheck.Run(
            [
                new ProjectFile("/sample/records.goql", records),
                new ProjectFile("/sample/venues.goql", venues),
                new ProjectFile("/sample/other.goql", other),
            ],
            RepositoryProjects.Settings,
            names
        );

        await Assert.That(project.Diagnostics).IsEmpty();

        var venueUse = names.At(
            "/sample/records.goql",
            records.IndexOf("Venue", StringComparison.Ordinal)
        );

        var roomUse = names.At(
            "/sample/records.goql",
            records.IndexOf("Room", StringComparison.Ordinal)
        );

        var qualifierUse = names.At(
            "/sample/records.goql",
            records.IndexOf("other.Room", StringComparison.Ordinal)
        );

        var codeUse = names.At(
            "/sample/records.goql",
            records.IndexOf("Code", StringComparison.Ordinal)
        );

        await Assert.That(venueUse?.Kind).IsEqualTo(NameKind.Entity);
        await Assert.That(venueUse?.Declaration?.FilePath).IsEqualTo("/sample/venues.goql");
        await Assert.That(roomUse?.Kind).IsEqualTo(NameKind.Entity);
        await Assert.That(roomUse?.Declaration?.FilePath).IsEqualTo("/sample/other.goql");
        await Assert.That(qualifierUse?.Kind).IsEqualTo(NameKind.Module);
        await Assert.That(qualifierUse?.Declaration?.FilePath).IsEqualTo("/sample/other.goql");
        await Assert.That(codeUse?.Kind).IsEqualTo(NameKind.Scalar);
        await Assert.That(codeUse?.Declaration?.FilePath).IsEqualTo("/sample/other.goql");

        var venueDecl = names.At(
            "/sample/venues.goql",
            venues.IndexOf("Venue", StringComparison.Ordinal)
        )!;

        var roomDecl = names.At(
            "/sample/other.goql",
            other.IndexOf("Room", StringComparison.Ordinal)
        )!;

        string[] files = ["/sample/records.goql", "/sample/venues.goql", "/sample/other.goql"];

        var venueRefs = NameReferences
            .Find(names, files, venueDecl, withDeclarations: false)
            .ToList();

        var roomRefs = NameReferences
            .Find(names, files, roomDecl, withDeclarations: false)
            .ToList();

        await Assert.That(venueRefs.Count).IsEqualTo(1);
        await Assert.That(venueRefs[0].Location.FilePath).IsEqualTo("/sample/records.goql");
        await Assert.That(roomRefs.Count).IsEqualTo(1);
        await Assert.That(roomRefs[0].Location.FilePath).IsEqualTo("/sample/records.goql");
    }
}
