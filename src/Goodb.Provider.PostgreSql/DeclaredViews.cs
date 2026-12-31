using System;
using System.Threading;
using System.Threading.Tasks;
using Goodb.Abstractions.Entities;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;

namespace Goodb.Provider.PostgreSql;

/// <summary>Refuses a server that cannot hold the views of the registered schema (099).</summary>
internal static class DeclaredViews
{
    private const int FirstWithSecurityInvoker = 150000;

    public static async ValueTask RequireAsync(
        IDbSession session,
        CancellationToken cancellationToken
    )
    {
        if (EntityBindings.Views().Count == 0)
        {
            return;
        }

        var versions = session.QueryAsync(
            new AdmittedStatement(
                new PreparedStatement(
                    "SELECT current_setting('server_version_num')::integer, split_part(current_setting('server_version'), ' ', 1)"
                )
            ),
            static reader => (Number: reader.GetValue<int>(0), Name: reader.GetValue<string>(1)),
            cancellationToken
        );

        await foreach (var version in versions.ConfigureAwait(false))
        {
            if (version.Number < FirstWithSecurityInvoker)
            {
                throw new InvalidOperationException(
                    $"ORM690: A view needs PostgreSQL 15, for 'security_invoker'; this server is {version.Name}."
                );
            }
        }
    }
}
