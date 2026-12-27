using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.PostgreSql;

namespace Goodb.Provider.PostgreSql;

/// <summary>
/// Activates the extensions that the registered schemas declare (043), with the refusals of <c>goodb migration apply</c>.
/// </summary>
internal static class DeclaredExtensions
{
    private const string Again = "call EnsureCreatedAsync again";

    public static ValueTask ActivateAsync(
        IDbSession session,
        CancellationToken cancellationToken
    ) => ActivateAsync(session, SchemaSnapshotRegistry.Extensions, cancellationToken);

    public static async ValueTask ActivateAsync(
        IDbSession session,
        IReadOnlyList<ExtensionSnapshot> extensions,
        CancellationToken cancellationToken
    )
    {
        var declared = extensions
            .Select(x => new ExtensionNeed(ExtensionAction.Activate, x.Name, x.Schema, []))
            .ToList();

        if (declared.Count == 0)
        {
            return;
        }

        var needs = await new ExtensionOrder(session)
            .OfAsync(declared, cancellationToken)
            .ConfigureAwait(false);

        var problem = await new ExtensionCheck(session, Again)
            .ProblemOfAsync(needs, cancellationToken)
            .ConfigureAwait(false);

        if (problem is not null)
        {
            throw Refused(problem, null);
        }

        foreach (var need in needs)
        {
            await ActivateAsync(session, need, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async ValueTask ActivateAsync(
        IDbSession session,
        ExtensionNeed need,
        CancellationToken cancellationToken
    )
    {
        try
        {
            await session
                .ExecuteAsync(
                    new AdmittedStatement(new PreparedStatement(need.Statement)),
                    cancellationToken
                )
                .ConfigureAwait(false);
        }
        catch (DbException failure)
        {
            var problem = ExtensionProblem.OfFailure(
                need,
                failure.SqlState,
                failure.Message,
                Again
            );

            if (problem is null)
            {
                throw;
            }

            throw Refused(problem, failure);
        }
    }

    private static InvalidOperationException Refused(
        ExtensionProblem problem,
        Exception? failure
    ) => new($"{problem.Code}: {problem.Message}", failure);
}
