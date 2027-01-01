using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests.Replay;

/// <summary>Feature 111: <c>@pure</c> is part of the declaration of a function in a migration.</summary>
public sealed class PureFunctionReplayTests
{
    private const string Created = """
        create module app
        create @pure function tax(amount: Int): Int = "tax"
        create entity Sale { id: Int @primary; amount: Int @default(tax(1)) }
        """;

    [Test]
    public async Task It_is_read_with_the_function() => await Assert.That(IsPure(Created)).IsTrue();

    // 'alter' states the declaration whole.
    [Test]
    [Arguments("alter function tax(amount: Int): Int = \"tax\"", false)]
    [Arguments("alter @pure function tax(amount: Int): Int = \"other\"", true)]
    public async Task Alter_states_it_whole(string line, bool isPure) =>
        await Assert.That(IsPure(Created, $"module app; {line}")).IsEqualTo(isPure);

    [Test]
    [Arguments("create @pure entity Other { id: Int @primary }", "ORM036")]
    [Arguments("create @pure session tenant: Int", "ORM036")]
    [Arguments("create @pure(true) function other(): Int = \"other\"", "ORM109")]
    [Arguments("create @table(\"t\") function other(): Int = \"other\"", "ORM108")]
    public async Task What_it_is_not_for_is_refused(string line, string id) =>
        await Assert.That(Replayed.Said(Created, $"module app; {line}")).StartsWith(id);

    private static bool IsPure(params string[] migrations) =>
        Replayed
            .State(migrations)
            .Modules.SelectMany(x => x.ModuleFunctions)
            .Single(x => x.Name == "tax")
            .IsPure;
}
