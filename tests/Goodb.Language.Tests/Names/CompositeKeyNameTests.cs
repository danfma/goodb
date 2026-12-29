using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Hovers;
using Goodb.SourceGeneration.Projects;

namespace Goodb.SourceGeneration.Names;

/// <summary>Definition and hover (039) over composite keys and the parts that a reference shares (040).</summary>
public sealed class CompositeKeyNameTests
{
    private const string Schema = """
        module school;

        entity Student {
            tenant_id: Int;
            id: Int;
            enrollments: Set<Enrollment>(owner: student);

            rules {
              primary(tenant_id, id);
            }
        }

        entity Enrollment {
            id: Int @primary;
            tenant_id: Int;
            student: Student by (tenant_id shared, id);

            rules {
              unique(student.id, id);
            }
        }

        entity Transfer {
            id: Int @primary;
            org_id: Int;
            other: Student by (tenant_id shared with org_id, id);
        }

        entity Badge {
            id: Int @primary;
            holder: Student?;
        }
        """;

    private const string Units = """
        module school;

        query enrollments_of(student: Student) {
            from e in Enrollment
            where e.student == student
            select { id = e.id, tenant = e.student.tenant_id }
        }

        mutation enroll(id: Int, tenant: Int, number: Int) {
            with created = (insert Student s { s.tenant_id = tenant, s.id = number })
            insert Enrollment e { e.id = id, e.tenant_id = tenant, e.student = created }
        }
        """;

    [Test]
    public async Task A_composite_reference_names_each_of_its_columns()
    {
        var hover = HoverOn(Schema, "holder:");

        await Assert.That(Told(hover)).IsEqualTo("Badge school.badge.holder_tenant_id+holder_id");
    }

    [Test]
    public async Task A_reference_that_shares_a_part_names_the_shared_column_too()
    {
        var hover = HoverOn(Schema, "student: Student");

        await Assert
            .That(Told(hover))
            .IsEqualTo("Enrollment school.enrollment.tenant_id+student_id");
    }

    [Test]
    public async Task A_collection_names_the_columns_that_point_back()
    {
        var hover = HoverOn(Schema, "enrollments:");

        await Assert
            .That(Told(hover))
            .IsEqualTo("Enrollment.student school.enrollment.tenant_id+student_id");
    }

    [Test]
    public async Task A_part_name_in_by_is_a_member_of_the_target()
    {
        await Assert
            .That(DeclaredAt(Schema, "Student by (tenant_id shared, id)", "tenant_id"))
            .IsEqualTo(Schema.IndexOf("tenant_id: Int", StringComparison.Ordinal));
    }

    [Test]
    public async Task The_name_after_with_is_a_member_of_the_owner()
    {
        var ofTransfer = Schema.IndexOf("entity Transfer", StringComparison.Ordinal);

        await Assert
            .That(DeclaredAt(Schema, "shared with org_id, id)", "org_id"))
            .IsEqualTo(Schema.IndexOf("org_id: Int", ofTransfer, StringComparison.Ordinal));
    }

    [Test]
    public async Task The_reference_of_a_part_in_a_key_is_the_member()
    {
        await Assert
            .That(DeclaredAt(Schema, "unique(student.id", "student"))
            .IsEqualTo(Schema.IndexOf("student: Student", StringComparison.Ordinal));
    }

    [Test]
    public async Task A_shared_part_read_through_a_reference_is_the_member_of_the_target()
    {
        await Assert
            .That(DeclaredAt(Units, "e.student.tenant_id", "tenant_id"))
            .IsEqualTo(Schema.IndexOf("tenant_id: Int", StringComparison.Ordinal));
    }

    [Test]
    public async Task A_parameter_that_holds_a_key_is_of_its_entity()
    {
        await Assert.That(HoverOn(Units, "student: Student").Type).IsEqualTo("Student");

        await Assert
            .That(DeclaredAt(Units, "student: Student", "Student"))
            .IsEqualTo(Schema.IndexOf("Student {", StringComparison.Ordinal));

        await Assert
            .That(HoverOn(Units, "enrollments_of").Signature!)
            .Contains("StudentKey student");
    }

    [Test]
    public async Task A_binding_of_a_composite_key_is_named_by_its_entity()
    {
        await Assert.That(HoverOn(Units, "created =").Type).IsEqualTo("Student");
    }

    // 'tenant_id shared' is one word that is the part of the target and the member of the owner of that name.
    [Test]
    public async Task A_shared_part_written_short_is_a_reference_of_the_member_of_the_owner_too()
    {
        var owner = Schema.IndexOf(
            "tenant_id: Int;",
            Schema.IndexOf("entity Enrollment", StringComparison.Ordinal),
            StringComparison.Ordinal
        );
        var shared = Schema.IndexOf("tenant_id shared,", StringComparison.Ordinal);
        var target = Schema.IndexOf("tenant_id: Int;", StringComparison.Ordinal);

        await Assert.That(ReferencesAt(owner)).Contains(shared);
        await Assert.That(ReferencesAt(owner)).DoesNotContain(target);
        await Assert.That(ReferencesAt(target)).Contains(shared);
        await Assert.That(ReferencesAt(target)).DoesNotContain(owner);
    }

    // Where the schema names what is named at the offset.
    private static List<int> ReferencesAt(int offset)
    {
        var files = new List<ProjectFile>
        {
            new("/sample/schema.goql", Schema),
            new("/sample/units.goql", Units),
        };

        var names = new NameIndex();
        ProjectCheck.Run(files, RepositoryProjects.Settings, names);

        return NameReferences
            .Find(
                names,
                files.Select(x => x.Path),
                names.At(files[0].Path, offset)!,
                withDeclarations: true
            )
            .Where(x => x.Location.FilePath == files[0].Path)
            .Select(x => x.Location.TextSpan.Start)
            .ToList();
    }

    private static string Told(Hover hover) =>
        string.Join(
            ", ",
            hover.Places.Select(x =>
                $"{x.Owner} {x.Schema}.{x.Table}.{string.Join('+', x.Columns)}"
            )
        );

    private static Hover HoverOn(string text, string marker)
    {
        var (project, names, name, textOf) = Ask(text, marker, marker, 0);

        return Hovering.Of(project, names, name, textOf, NamingConvention.SnakeCase)!;
    }

    private static int DeclaredAt(string text, string marker, string inside, int skip = 0) =>
        Ask(text, marker, inside, skip).Name.Declaration!.TextSpan.Start;

    // The name at the start of 'inside', found at or after the marker.
    private static (
        CheckedProject Project,
        NameIndex Names,
        Name Name,
        Func<string, string?> TextOf
    ) Ask(string text, string marker, string inside, int skip)
    {
        var files = new List<ProjectFile>
        {
            new("/sample/schema.goql", Schema),
            new("/sample/units.goql", Units),
        };

        var names = new NameIndex();
        var project = ProjectCheck.Run(files, RepositoryProjects.Settings, names);
        var from = text.IndexOf(marker, StringComparison.Ordinal);
        var at = text.IndexOf(inside, from, StringComparison.Ordinal) + skip;

        var path = ReferenceEquals(text, Schema) ? files[0].Path : files[1].Path;

        return (project, names, names.At(path, at)!, x => files.First(f => f.Path == x).Text);
    }
}
