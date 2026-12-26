using System.Runtime.CompilerServices;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Registers the bindings of the persistence of the user types before the first test, so that <c>EnsureCreatedAsync</c>
/// creates the same tables whichever test runs first.
/// </summary>
internal static class UserTypeBindings
{
    [ModuleInitializer]
    internal static void Register() =>
        RuntimeHelpers.RunModuleConstructor(
            typeof(Goodb.UserTypes.Persistence.EmailConverter).Module.ModuleHandle
        );
}
