using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Diagnostics;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests;

public sealed class DiagnosticDescriptorTests
{
    // The constructor takes Roslyn's parameter names; each value is still one property, so that `with` changes it.
    [Test]
    public async Task Holds_each_value_in_one_property()
    {
        var names = typeof(DiagnosticDescriptor)
            .GetProperties()
            .Select(x => x.Name.ToUpperInvariant())
            .ToList();

        await Assert.That(names.Distinct().Count()).IsEqualTo(names.Count);
    }
}
