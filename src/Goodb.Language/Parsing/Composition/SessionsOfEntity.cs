using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing.Sessions;

namespace Goodb.SourceGeneration.Parsing.Composition;

/// <summary>
/// Writes each session value that a default or a policy of an entity reads with the module that declares it (123). While members are
/// composed every value names it; an entity that has a table then names another module alone, as it does for a call
/// (<see cref="SchemaCallModules"/>).
/// </summary>
internal static class SessionsOfEntity
{
    /// <summary>
    /// Names <paramref name="module"/>, that of an entity which another one extends, in each session value that names none.
    /// </summary>
    public static void Name(EntityMembers members, string module) =>
        ReadAs(members, x => x.Of(module));

    /// <summary>Writes each session value as an entity of <paramref name="module"/> does.</summary>
    public static void SeeFrom(EntityMembers members, string module) =>
        ReadAs(members, x => x.SeenFrom(module));

    /// <summary>The entity with each session value that it reads under another name.</summary>
    public static EntityModel Renamed(
        EntityModel entity,
        System.Func<SessionName, SessionName> named
    ) =>
        entity with
        {
            Properties = new EquatableArray<PropertyModel>([
                .. entity.Properties.Select(x => Renamed(x, named)),
            ]),
            Policies = new EquatableArray<PolicyModel>([
                .. entity.Policies.Select(x => Renamed(x, named)),
            ]),
        };

    private static void ReadAs(EntityMembers members, System.Func<SessionName, SessionName> named)
    {
        for (var i = 0; i < members.Properties.Count; i++)
        {
            members.Properties[i] = Renamed(members.Properties[i], named);
        }

        for (var i = 0; i < members.Policies.Count; i++)
        {
            members.Policies[i] = Renamed(members.Policies[i], named);
        }
    }

    /// <summary>The member with the session value of its default under another name.</summary>
    public static PropertyModel Renamed(
        PropertyModel property,
        System.Func<SessionName, SessionName> named
    ) =>
        property.Default is { Session: { } session } value
            ? property with
            {
                Default = value.Reading(named(session)),
            }
            : property;

    /// <summary>The policy with each session value of its condition under another name.</summary>
    public static PolicyModel Renamed(
        PolicyModel policy,
        System.Func<SessionName, SessionName> named
    ) => policy with { Condition = Renamed(policy.Condition, named) };

    private static Expression Renamed(
        Expression expression,
        System.Func<SessionName, SessionName> named
    ) =>
        expression is SessionExpression session
            ? session with
            {
                Value = named(session.Value),
            }
            : expression.WithChildren(x => Renamed(x, named));
}
