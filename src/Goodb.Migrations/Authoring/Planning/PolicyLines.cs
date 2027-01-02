using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.Migrations.Authoring.Writing;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema.Policies;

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
    private readonly IReadOnlyList<(PolicyModel Old, PolicyModel Now)> _forced;
    private readonly IReadOnlyList<(PolicyModel Old, PolicyModel Now)> _unforced;
    private readonly IReadOnlyList<(PolicyModel Old, PolicyModel Now)> _renamed;
    private readonly IReadOnlyList<(PolicyModel Old, PolicyModel Now)> _replaced;
    private readonly IReadOnlyList<PolicyModel> _added;
    private readonly IReadOnlyList<PolicyModel> _gone;

    private PolicyLines(
        EntityModel source,
        EntityModel target,
        System.Func<PolicyModel, PolicyModel, bool> isOneWithoutForce
    )
    {
        _source = source;

        var unmatchedOld = source
            .Policies.Where(x => !target.Policies.Any(y => x.IsSameAs(y)))
            .ToList();

        var unmatchedNew = target
            .Policies.Where(x => !source.Policies.Any(y => x.IsSameAs(y)))
            .ToList();

        var forced = new List<(PolicyModel Old, PolicyModel Now)>();
        var unforced = new List<(PolicyModel Old, PolicyModel Now)>();
        var gone = new List<PolicyModel>();
        var renamed = new List<(PolicyModel Old, PolicyModel Now)>();
        var replaced = new List<(PolicyModel Old, PolicyModel Now)>();

        foreach (var old in unmatchedOld)
        {
            if (
                unmatchedNew.FirstOrDefault(now =>
                    old.IsForced == now.IsForced && isOneWithoutForce(old, now)
                ) is
                { } same
            )
            {
                unmatchedNew.Remove(same);
                renamed.Add((old, same));

                continue;
            }

            // Of both the database holds the same condition, also where the value is now of another module (123).
            var match =
                unmatchedNew.FirstOrDefault(now => old.IsSameWithoutForce(now))
                ?? unmatchedNew.FirstOrDefault(now => isOneWithoutForce(old, now));

            if (
                match is null
                && unmatchedNew.FirstOrDefault(now => SettingsOfPolicy.ReadsAnotherModule(old, now))
                    is { } other
            )
            {
                unmatchedNew.Remove(other);
                replaced.Add((old, other));

                continue;
            }

            if (match is null)
            {
                gone.Add(old);

                continue;
            }

            unmatchedNew.Remove(match);

            if (!old.IsForced && match.IsForced)
            {
                forced.Add((old, match));
            }
            else
            {
                unforced.Add((old, match));
            }
        }

        _forced = forced;
        _unforced = unforced;
        _renamed = renamed;
        _replaced = replaced;
        _added = unmatchedNew;
        _gone = gone;
    }

    public static PolicyLines Between(EntityModel source, EntityModel target) =>
        new(source, target, static (_, _) => false);

    /// <summary>The changes of an entity that the migrations have, whose session values are those of its module (123).</summary>
    public static PolicyLines Between(EntityPair pair, ReplayedSchema replayed, SchemaShape project)
    {
        var target = pair.Target;
        var before = replayed.SessionsSeenBy(target.Module);
        var after = project.Module(target.Module)?.SeenSessions ?? [];

        return new(
            pair.Source.Model,
            target.Model,
            (old, now) => SettingsOfPolicy.AreOneWithoutForce(old, before, now, after)
        );
    }

    /// <summary>Whether a policy that stays in the database reads a session value of that module (123).</summary>
    public bool ReadsSessionOf(string module) =>
        _gone
            .Concat(_unforced.Select(x => x.Old))
            .Concat(_replaced.Select(x => x.Old))
            .SelectMany(SessionReads.Of)
            .Any(x => x.Module == module);

    /// <summary>Whether a policy that stays in the database reads the member, which then cannot leave.</summary>
    public bool Holds(string member) =>
        _gone
            .Concat(_unforced.Select(x => x.Old))
            .Concat(_replaced.Select(x => x.Old))
            .Any(x =>
                x.Condition.DescendantsAndSelf()
                    .OfType<NameExpression>()
                    .Any(y => y.Segments[0].Text == member)
            );

    /// <summary>What a person decides of each policy that the schema no longer has.</summary>
    public IEnumerable<ChangeLine> Removals()
    {
        // A policy of roles cannot stand without that of every role: it goes before it, and comes after it.
        foreach (var policy in _gone.OrderBy(x => x.IsOfRoles ? 0 : 1))
        {
            yield return new ChangeLine(
                string.Empty,
                [
                    "The schema no longer has this policy. Removing it lets sessions read what it kept apart, so it",
                    "stays. To remove it, write:",
                    $"remove {DeclarationText.OfPolicy(policy)}",
                ]
            );
        }
    }

    /// <summary>Every other change, which stands after those.</summary>
    public IEnumerable<ChangeLine> Lines()
    {
        foreach (var (old, now) in _unforced)
        {
            yield return new ChangeLine(
                string.Empty,
                [
                    "The schema no longer forces this policy on the owner of the table. Taking 'force: true' off lets",
                    "the owner read every row, so it stays. To remove it, write:",
                    $"remove {DeclarationText.OfPolicy(old)}",
                    $"add {DeclarationText.OfPolicy(now)}",
                ]
            );
        }

        foreach (var (old, now) in _replaced)
        {
            yield return new ChangeLine(
                string.Empty,
                [
                    "This policy now reads the session value of another module, and is another one in the database. With",
                    "both, a session needs the two values to reach a row, so the one that is there stays alone. Until it",
                    "is changed, a session that gives the new value alone reaches no row.",
                    .. SaidOfForce(old, now),
                    "To change it, write:",
                    $"remove {DeclarationText.OfPolicy(old)}",
                    $"add {DeclarationText.OfPolicy(now)}",
                ]
            );
        }

        foreach (var (old, now) in _renamed)
        {
            yield return new ChangeLine(
                $"remove {DeclarationText.OfPolicy(old)}",
                [
                    "Both read the same setting: the policy of the database stays as it is, and this runs no SQL.",
                ]
            );

            yield return new ChangeLine($"add {DeclarationText.OfPolicy(now)}");
        }

        foreach (var (old, now) in _forced)
        {
            yield return new ChangeLine($"remove {DeclarationText.OfPolicy(old)}");
            yield return new ChangeLine($"add {DeclarationText.OfPolicy(now)}");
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
            var line = $"add {DeclarationText.OfPolicy(policy)}";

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

    // What a change that waits leaves of the protection from the owner of the table, or takes of it (082).
    private static IEnumerable<string> SaidOfForce(PolicyModel old, PolicyModel now) =>
        (old.IsForced, now.IsForced) switch
        {
            (false, true) =>
            [
                "Its 'force: true' waits too: until then this policy is not forced on the owner of the table.",
            ],
            (true, false) =>
            [
                "It also takes 'force: true' off: this policy is then not forced on the owner of the table.",
            ],
            _ => [],
        };
}
