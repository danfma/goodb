using System.Linq;
using System.Reflection;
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

    [Test]
    public async Task Every_orm_descriptor_points_at_its_documentation_page()
    {
        var descriptors = typeof(DiagnosticDescriptors)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(x => x.GetValue(null))
            .OfType<DiagnosticDescriptor>()
            .ToList();

        await Assert.That(descriptors).IsNotEmpty();

        foreach (var descriptor in descriptors)
        {
            await Assert
                .That(descriptor.HelpLinkUri)
                .IsEqualTo($"{DiagnosticDescriptor.HelpLinkBase}{descriptor.Id}");
        }
    }

    [Test]
    public async Task Non_orm_descriptors_have_no_default_help_link()
    {
        var internalFailure = new DiagnosticDescriptor(
            id: "analysis-failed",
            title: "Failure",
            messageFormat: "{0}",
            category: "GoodbQL",
            defaultSeverity: DiagnosticSeverity.Warning,
            isEnabledByDefault: true
        );

        var explicitLink = new DiagnosticDescriptor(
            id: "custom",
            title: "Custom",
            messageFormat: "{0}",
            category: "GoodbQL",
            defaultSeverity: DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            helpLinkUri: "https://example.test/custom"
        );

        await Assert.That(internalFailure.HelpLinkUri).IsNull();
        await Assert.That(explicitLink.HelpLinkUri).IsEqualTo("https://example.test/custom");
    }
}
