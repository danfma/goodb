using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// A mutation with bindings checks every moment it binds before its first statement runs, wherever the value is bound.
public sealed partial class BoundMomentGuardTests
{
    private const string Schema = """
        module app;

        entity Visit {
          id: Int @primary;
          code: Int @unique;
          seen: DateTime;
          left: DateTime;
          note: String;
        }
        """;

    private const string Units = """
        module app;

        mutation record(
          assigned: DateTime,
          filtered: DateTime,
          computed: DateTime,
          listed: List<DateTime>,
          conflicting: DateTime,
          unbound: DateTime,
          text: String
        ) {
          with cleared = (delete Visit a where a.seen == filtered && a.left in listed)
          with moved = (update Visit b where b.id == 1 set { b.seen = b.id > 0 ? computed : b.seen })
          insert Visit v matched by v.code { v.id = 2 v.code = 3 v.seen = assigned v.left = assigned v.note = text }
            else update { v.left = conflicting }
        }
        """;

    [Test]
    public async Task Every_moment_that_is_bound_is_guarded_in_the_order_declared()
    {
        var generated = GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText("schema/app.goql", Schema),
                new TestAdditionalText("schema/units.goql", Units)
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult()
            .Results.SelectMany(x => x.GeneratedSources)
            .Select(x => x.SourceText.ToString())
            .Single(x => x.Contains("class AppCommands"));

        var guarded = Guard().Matches(generated).Select(x => x.Groups[1].Value);

        await Assert
            .That(string.Join(",", guarded))
            .IsEqualTo("assigned,filtered,computed,__element,conflicting");
    }

    [GeneratedRegex(@"UtcInstant\.From\((\w+)\);")]
    private static partial Regex Guard();
}
