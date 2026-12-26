using Goodb.Abstractions.Providers;

namespace Goodb.PostgreSql;

/// <summary>
/// Says, before anything is changed, why what is asked of extensions cannot be done, as far as the catalogue foretells
/// it. It follows the needs in their order, so that each is judged over what those before it leave.
/// </summary>
/// <param name="session">A session of PostgreSQL. It is only read.</param>
/// <param name="again">What to do once it is settled, such as <c>run apply again</c>.</param>
internal sealed class ExtensionCheck(IDbSession session, string again)
{
    private readonly ExtensionCatalog _catalog = new(session);
    private readonly Dictionary<string, Standing> _standings = new(StringComparer.Ordinal);

    /// <summary>The first need that cannot be met, or null.</summary>
    public async ValueTask<ExtensionProblem?> ProblemOfAsync(
        IReadOnlyList<ExtensionNeed> needs,
        CancellationToken cancellationToken
    )
    {
        if (needs.Count == 0)
        {
            return null;
        }

        var role = await _catalog.RoleAsync(cancellationToken).ConfigureAwait(false);

        foreach (var need in needs)
        {
            var problem = await ProblemOfAsync(need, role, cancellationToken).ConfigureAwait(false);

            if (problem is not null)
            {
                return problem;
            }
        }

        return null;
    }

    private async ValueTask<Standing> StandingAsync(
        string name,
        CancellationToken cancellationToken
    )
    {
        if (!_standings.TryGetValue(name, out var standing))
        {
            var facts = await _catalog
                .ExtensionAsync(name, cancellationToken)
                .ConfigureAwait(false);

            standing = new Standing(facts, facts.ActiveIn, IsCreatedHere: false);
            _standings[name] = standing;
        }

        return standing;
    }

    private async ValueTask<ExtensionProblem?> ProblemOfAsync(
        ExtensionNeed need,
        RoleFacts role,
        CancellationToken cancellationToken
    )
    {
        var standing = await StandingAsync(need.Name, cancellationToken).ConfigureAwait(false);

        var problem = need.Action switch
        {
            ExtensionAction.Drop => ProblemOfDropping(need, standing, role),
            _ when standing.ActiveIn is null => await ProblemOfCreatingAsync(
                    need,
                    standing.Facts,
                    role,
                    cancellationToken
                )
                .ConfigureAwait(false),
            _ when standing.ActiveIn == need.Schema => null,
            ExtensionAction.Activate when need.IsMetBy(standing.ActiveIn) => null,
            ExtensionAction.Activate => ExtensionProblem.Elsewhere(need, standing.ActiveIn),
            _ => await ProblemOfMovingAsync(need, standing, role, cancellationToken)
                .ConfigureAwait(false),
        };

        // The statement of a move that the role may not make leaves it where a later one takes it anyway.
        if (
            problem is { Kind: ExtensionProblemKind.NotAllowed }
            && need.Action == ExtensionAction.Move
            && standing.ActiveIn is { } found
            && need.IsMetBy(found)
        )
        {
            return null;
        }

        // One that an activation finds where it is to end keeps its place.
        var isLeft =
            need.Action == ExtensionAction.Activate
            && standing.ActiveIn is { } activeIn
            && need.IsMetBy(activeIn);

        if (problem is null && !isLeft)
        {
            _standings[need.Name] =
                need.Action == ExtensionAction.Drop
                    ? standing with
                    {
                        ActiveIn = null,
                    }
                    : standing with
                    {
                        ActiveIn = need.Schema,
                        IsCreatedHere = standing.IsCreatedHere || standing.ActiveIn is null,
                    };
        }

        return problem;
    }

    private async ValueTask<ExtensionProblem?> ProblemOfCreatingAsync(
        ExtensionNeed need,
        ExtensionFacts facts,
        RoleFacts role,
        CancellationToken cancellationToken
    )
    {
        if (!facts.IsOnTheServer)
        {
            return ExtensionProblem.NotOnTheServer(need, again);
        }

        foreach (var required in facts.Requires)
        {
            var other = await StandingAsync(required, cancellationToken).ConfigureAwait(false);

            if (other.ActiveIn is null)
            {
                return new ExtensionProblem(
                    ExtensionProblemKind.NotAvailable,
                    need,
                    $"The extension \"{need.Name}\" requires \"{required}\", which is neither active nor created "
                        + $"before it: declare 'postgres::extension \"{required}\";' before it."
                );
            }
        }

        var schema = await _catalog
            .SchemaAsync(need.Schema, cancellationToken)
            .ConfigureAwait(false);

        var mayCreate =
            role.IsSuperuser
            || (facts.IsTrusted && role.CreatesSchemas)
            || (!facts.NeedsSuperuser && (!schema.Exists || schema.TakesObjects));

        return mayCreate && (schema.Exists || role.CreatesSchemas)
            ? null
            : new ExtensionProblem(
                ExtensionProblemKind.NotAllowed,
                need,
                $"The role has no right to create the extension \"{need.Name}\" in the schema \"{need.Schema}\".\n"
                    + ExtensionProblem.ForAnAdministrator(
                        need with
                        {
                            Action = ExtensionAction.Activate,
                        },
                        createsSchema: !schema.Exists,
                        again
                    )
            );
    }

    private async ValueTask<ExtensionProblem?> ProblemOfMovingAsync(
        ExtensionNeed need,
        Standing standing,
        RoleFacts role,
        CancellationToken cancellationToken
    )
    {
        if (!standing.Facts.IsRelocatable)
        {
            return new ExtensionProblem(
                ExtensionProblemKind.Elsewhere,
                need,
                $"The extension \"{need.Name}\" is active in the schema \"{standing.ActiveIn}\" and cannot be moved "
                    + $"to \"{need.Schema}\": declare it with @schema(\"{standing.ActiveIn}\")."
            );
        }

        var schema = await _catalog
            .SchemaAsync(need.Schema, cancellationToken)
            .ConfigureAwait(false);

        // What a role creates of a trusted extension belongs to the superuser, and so cannot be moved by that role.
        var mayMove =
            role.IsSuperuser
            || (
                standing.IsCreatedHere
                    ? !standing.Facts.IsTrusted
                    : standing.Facts.IsOwned && !standing.Facts.HasForeignFunctions
            );

        var takesIt = schema.Exists ? schema.TakesObjects : role.CreatesSchemas;

        // One that the same run creates is not there to be moved: an administrator creates it where it is to end.
        var command = standing.IsCreatedHere
            ? need with
            {
                Action = ExtensionAction.Activate,
                Schema = need.LastSchema,
            }
            : need;

        var written =
            command.Schema == need.Schema
                ? schema
                : await _catalog
                    .SchemaAsync(command.Schema, cancellationToken)
                    .ConfigureAwait(false);

        return mayMove && takesIt
            ? null
            : new ExtensionProblem(
                ExtensionProblemKind.NotAllowed,
                need,
                $"The role has no right to move the extension \"{need.Name}\" from the schema "
                    + $"\"{standing.ActiveIn}\" to \"{need.Schema}\".\n"
                    + ExtensionProblem.ForAnAdministrator(
                        command,
                        createsSchema: !written.Exists,
                        again
                    )
            );
    }

    private ExtensionProblem? ProblemOfDropping(
        ExtensionNeed need,
        Standing standing,
        RoleFacts role
    ) =>
        standing.ActiveIn is null
        || role.IsSuperuser
        || standing.Facts.IsOwned
        || standing.IsCreatedHere
            ? null
            : new ExtensionProblem(
                ExtensionProblemKind.NotAllowed,
                need,
                $"The role has no right to drop the extension \"{need.Name}\".\n"
                    + ExtensionProblem.ForAnAdministrator(need, createsSchema: false, again)
            );

    // What an extension is once the needs before have been met.
    private sealed record Standing(ExtensionFacts Facts, string? ActiveIn, bool IsCreatedHere);
}
