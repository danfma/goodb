using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Writing;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// The changes of the policies of one entity (041). A policy that is added narrows what the ones there are let through,
/// since they are joined with <c>AND</c>, and is written to run. One that the schema no longer has is written as a
/// comment, for a person to decide, and so is one that is added with <c>to:</c>, which adds rows to those of its
/// roles (065): <c>create</c> never takes a protection away, or loosens one, by itself.
/// </summary>
internal sealed class PolicyLines
{
    private readonly EntityModel _source;
    private readonly IReadOnlyList<PolicyModel> _added;
    private readonly IReadOnlyList<PolicyModel> _gone;

    private PolicyLines(EntityModel source, EntityModel target)
    {
        _source = source;
        _added = [.. target.Policies.Where(x => !source.Policies.Any(y => IsSame(x, y)))];
        _gone = [.. source.Policies.Where(x => !target.Policies.Any(y => IsSame(x, y)))];
    }

    public static PolicyLines Between(EntityModel source, EntityModel target) =>
        new(source, target);

    /// <summary>Whether a policy that stays in the database reads the member, which then cannot leave.</summary>
    public bool Holds(string member) =>
        _gone.Any(x =>
            x.Condition.DescendantsAndSelf()
                .OfType<NameExpression>()
                .Any(y => y.Segments[0].Text == member)
        );

    public IEnumerable<ChangeLine> Lines()
    {
        // A policy of roles cannot stand without that of every role: it goes before it, and comes after it.
        foreach (var policy in _gone.OrderBy(x => x.IsOfRoles ? 0 : 1))
        {
            yield return new ChangeLine(
                string.Empty,
                [
                    "The schema no longer has this policy. Removing it lets sessions read what it kept apart, so it",
                    "stays. To remove it, write:",
                    $"remove {DeclarationText.OfPolicy(policy)};",
                ]
            );
        }

        // The database has one name for the policy of a table, so a second one cannot be added beside it.
        var names = _source
            .Policies.Concat(_added)
            .Where(x => !x.IsOfRoles)
            .Select(x => x.SqlName)
            .OfType<string>()
            .Distinct()
            .Count();

        foreach (var policy in _added.OrderBy(x => x.IsOfRoles ? 1 : 0))
        {
            var line = $"add {DeclarationText.OfPolicy(policy)};";

            if (policy.IsOfRoles)
            {
                yield return new ChangeLine(
                    string.Empty,
                    [
                        policy.Command is { } command
                            ? $"This policy lets its roles {PolicyCommandWords.WordOf(command)} rows that they may "
                                + "not now; decide, then write:"
                            : "This policy gives its roles more rows than they see now; decide, then write:",
                        line,
                    ]
                );

                continue;
            }

            yield return names > 1
                ? new ChangeLine(
                    string.Empty,
                    [
                        "This policy has another name than the one that stays; decide, then write:",
                        line,
                    ]
                )
                : new ChangeLine(line);
        }
    }

    private static bool IsSame(PolicyModel one, PolicyModel other) =>
        one.Database == other.Database
        && one.SqlName == other.SqlName
        && one.Roles == other.Roles
        && one.Command == other.Command
        && one.Condition.IsSameAs(other.Condition);
}
