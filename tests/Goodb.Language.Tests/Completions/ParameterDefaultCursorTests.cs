using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Parsing.Types;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

/// <summary>What the parser holds for a default that is being written, while a completion is asked for (100).</summary>
public sealed class ParameterDefaultCursorTests
{
    [Test]
    [Arguments("p: Int = |", true)]
    [Arguments("p: Int? = |", false)]
    public async Task Only_a_type_that_may_be_missing_gets_null(string parameter, bool isRefused)
    {
        var marked = $"query q({parameter}) {{ from b in Book select b }}";
        var cursor = new AskedCursor(marked.IndexOf('|'));

        var result = UnitParser.Parse(
            "/sample/a.goql",
            marked.Replace("|", string.Empty),
            ModuleNames.None,
            said: null,
            cursor
        );

        var read = result.Queries[0].Parameters[0].Default!;

        await Assert.That(read.IsRefused).IsEqualTo(isRefused);
        await Assert.That(read.IsNull).IsEqualTo(!isRefused);
    }
}
