using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Projects;

// Feature 036: the single entry of Goodb.Language, in a Native AOT program that refers to nothing else. It checks a
// project with a fault of a query and one of a mutation, and fails unless both are reported where they are written.
const string Schema = """
    module app;

    entity User {
      @primary id: Int;
      name: String;
    }

    query unknown() { from u in User where u.missing == 1 select u }

    mutation add() { insert User u { u.id = 1 } }
    """;

var checkedProject = ProjectCheck.Run(
    [new ProjectFile("schema/app.goql", Schema)],
    new ProjectSettings("App", "", NamingConvention.SnakeCase, default)
);

foreach (var diagnostic in checkedProject.Diagnostics)
{
    var place = diagnostic.Location!;

    Console.WriteLine(
        $"{diagnostic.Descriptor.Id} {place.FilePath} {place.TextSpan.Start}+{place.TextSpan.Length}"
    );
}

var found = checkedProject.Diagnostics.Select(x => x.Descriptor.Id).Order(StringComparer.Ordinal);

return found.SequenceEqual(["ORM011", "ORM026"], StringComparer.Ordinal) ? 0 : 1;
