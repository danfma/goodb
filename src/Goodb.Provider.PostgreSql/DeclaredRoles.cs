using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Goodb.Abstractions.Entities;
using Goodb.Abstractions.Providers;
using Goodb.PostgreSql;

namespace Goodb.Provider.PostgreSql;

/// <summary>Refuses a database without a role that a registered schema names in a policy (065).</summary>
internal static class DeclaredRoles
{
    public static async ValueTask RequireAsync(
        IDbSession session,
        CancellationToken cancellationToken
    )
    {
        var problem = await PolicyRoleCheck
            .ProblemOfAsync(
                session,
                EntityBindings.All().SelectMany(RolesOf),
                "call EnsureCreatedAsync again",
                cancellationToken
            )
            .ConfigureAwait(false);

        if (problem is not null)
        {
            throw new InvalidOperationException($"{PolicyRoleCheck.Code}: {problem}");
        }
    }

    private static IEnumerable<string> RolesOf(IEntityBinding binding) =>
        binding.PolicedTable?.RolePolicies.SelectMany(x => x.Roles) ?? [];
}
