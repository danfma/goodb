using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;

namespace Goodb.Core.Tests;

/// <summary>What the interfaces that an application or a provider may wrap have to keep.</summary>
public sealed class PortTests
{
    // A member with a default compiles in what wraps the interface without being forwarded, and the default would run in
    // place of what is wrapped.
    [Test]
    [Arguments(typeof(IDataSource))]
    [Arguments(typeof(IDbSession))]
    [Arguments(typeof(IParameterWriter))]
    [Arguments(typeof(ISession))]
    public async Task No_member_has_a_default(Type port)
    {
        await Assert.That(port.GetMethods().Where(x => !x.IsAbstract)).IsEmpty();
    }

    // Opening with the values of one module is opening with a list of one, which a wrapper that leaves it out still gets.
    [Test]
    public async Task The_only_default_of_a_factory_calls_a_member_without_one()
    {
        var withDefault = typeof(ISessionFactory).GetMethods().Single(x => !x.IsAbstract);

        await Assert
            .That(withDefault.GetParameters()[0].ParameterType)
            .IsEqualTo(typeof(ISessionValues));
    }
}
