using System;
using System.Threading;
using System.Threading.Tasks;
using Goodb.Abstractions.Entities;
using Goodb.Abstractions.Providers;
using Goodb.PostgreSql;

namespace Goodb.Provider.PostgreSql;

/// <summary>Refuses a server that cannot hold the views of the registered schema (099).</summary>
internal static class DeclaredViews
{
    public static async ValueTask RequireAsync(
        IDbSession session,
        CancellationToken cancellationToken
    )
    {
        if (EntityBindings.Views().Count == 0)
        {
            return;
        }

        var problem = await ViewServerCheck
            .ProblemOfAsync(session, cancellationToken)
            .ConfigureAwait(false);

        if (problem is not null)
        {
            throw new InvalidOperationException($"{ViewServerCheck.Code}: {problem}");
        }
    }
}
