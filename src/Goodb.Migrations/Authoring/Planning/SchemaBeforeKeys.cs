using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.Migrations.Authoring.Planning.Blocking;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>The new keys of external entities that the next <c>create</c> writes, as a <c>todo</c> says it.</summary>
/// <param name="Externals">The external entities, which keep their keys in this migration.</param>
/// <param name="Comments">What each waits for, and what waits for it.</param>
/// <param name="Unwritten">The entities that have more to write than this migration does.</param>
internal sealed record WaitingKeys(
    IReadOnlyList<QualifiedEntityName> Externals,
    IReadOnlyList<string> Comments,
    IReadOnlyCollection<QualifiedEntityName> Unwritten
);

/// <summary>
/// The schema that a migration goes to where the new key of an external entity waits for the next one (#287): the project,
/// with the key that the migrations have, and without what is new and refers to that entity.
/// </summary>
/// <param name="Project">That schema.</param>
/// <param name="Waiting">The keys that wait.</param>
internal sealed record SchemaBeforeKeys(SchemaShape Project, IReadOnlyList<WaitingKeys> Waiting)
{
    /// <param name="replayed">What the migrations give, as shapes.</param>
    /// <param name="given">What the migrations give.</param>
    /// <param name="project">The schema of the project.</param>
    /// <param name="order">What waits for a later migration; the project itself where no key does.</param>
    /// <param name="convention">The naming convention.</param>
    /// <param name="target">The databases of the project.</param>
    public static SchemaBeforeKeys Of(
        ReplayedSchema replayed,
        SchemaState given,
        SchemaShape project,
        PlanOrder order,
        NamingConvention convention,
        TargetDatabase target
    )
    {
        var whole = new SchemaBeforeKeys(project, []);

        return order.ExternalKeysWait ? Settled(whole) : whole;

        // A key that waits may let another one leave late, so what is left of the project is asked again.
        SchemaBeforeKeys Settled(SchemaBeforeKeys schema)
        {
            var (match, blockage) = BlockedEntities.Of(
                replayed,
                schema.Project.Beside(replayed.FunctionsOf),
                order
            );

            var held = HeldExternalKeys.Of(match, blockage, convention);

            return schema.Without(given, replayed.Live, held, convention, target) is { } earlier
                ? Settled(earlier)
                : schema;
        }
    }

    // That schema, or null where no other key has to wait, or what is left of the project is no schema.
    private SchemaBeforeKeys? Without(
        SchemaState given,
        SchemaShape live,
        IReadOnlyList<(EntityShape External, string WaitsFor)> held,
        NamingConvention convention,
        TargetDatabase target
    )
    {
        var keys = held.Where(x =>
                Waiting.All(y => !y.Externals.Contains(x.External.QualifiedName))
            )
            .Where(x => live.Entity(x.External.Module, x.External.Name) is not null)
            .ToLookup(x => x.External.QualifiedName, x => x.WaitsFor);

        if (keys.Count == 0)
        {
            return null;
        }

        var known = Project.Entities.ToLookup(x => KnownAs(x, given, live) is not null);
        var reaching = Reaching(keys.Select(x => x.Key), [.. known[false]]);
        var added = known[false].Select(x => x.QualifiedName).Where(reaching.Contains).ToHashSet();

        var changed = known[true]
            .Where(x => !keys.Contains(x.QualifiedName))
            .Select(x => new EntityBeforeKeys(x, KnownAs(x, given, live)!, reaching))
            .ToDictionary(x => x.Name);

        var postponed = changed.Values.Where(x => x.Postponed.Count > 0).ToList();
        var unwritten = reaching.Concat(postponed.Select(x => x.Name)).ToHashSet();
        var views = ViewsOver(unwritten, live);

        var models = Project
            .Models.Select(x => Before(x, live, reaching, changed))
            .Select(x => WithoutNewViews(x, views, live))
            .ToList();

        if (
            changed.Values.Any(x => x.HasAnotherTargetIn(added))
            || HasProblems(models, convention, target)
        )
        {
            return null;
        }

        var waiting = new WaitingKeys(
            [.. keys.Select(x => x.Key)],
            CommentsOf(keys, added, postponed, views),
            unwritten
        );

        return new SchemaBeforeKeys(
            SchemaShape.Of(models, convention, target),
            [.. Waiting, waiting]
        );
    }

    private SchemaModel Before(
        SchemaModel module,
        SchemaShape live,
        HashSet<QualifiedEntityName> reaching,
        Dictionary<QualifiedEntityName, EntityBeforeKeys> changed
    )
    {
        return module with
        {
            Entities = new EquatableArray<EntityModel>([
                .. module.Entities.Select(ModelOf).OfType<EntityModel>(),
            ]),
        };

        // None for a new one that waits.
        EntityModel? ModelOf(EntityModel declared)
        {
            var name = QualifiedEntityName.From(module.ModuleName, declared.Name);

            return changed.TryGetValue(name, out var entity) ? entity.TargetOf(declared)
                : !reaching.Contains(name) ? declared
                : live.Entity(name.Module, name.Entity) is { } external ? WithItsKey(external)
                : null;
        }
    }

    // As the migrations have it, but for a reference to an entity that leaves.
    private EntityModel WithItsKey(EntityShape external) =>
        EntityBeforeKeys.Without(
            external.Model,
            external
                .Members.Where(x =>
                    x.IsReference
                    && !Project.Entities.Any(y => y.QualifiedName == external.TargetOf(x))
                )
                .Select(x => x.Name)
        );

    // The views that are new, or say something else, and read what may not be there yet, themselves or through others.
    private IReadOnlyList<ViewShape> ViewsOver(
        HashSet<QualifiedEntityName> unwritten,
        SchemaShape live
    )
    {
        var tables = Project
            .Entities.Where(x => unwritten.Contains(x.QualifiedName))
            .Select(x => x.Table)
            .ToList();

        return
        [
            .. ViewShape
                .WithReaders(Project.Views, x => x.Reads.Any(tables.Contains))
                .Where(x => x.External is null && !live.Views.Any(x.Says)),
        ];
    }

    // Such a view is as the migrations have it, or not there.
    private static SchemaModel WithoutNewViews(
        SchemaModel module,
        IReadOnlyList<ViewShape> views,
        SchemaShape live
    )
    {
        return module with
        {
            Views = new EquatableArray<EntityModel>([
                .. module.Views.Select(ModelOf).OfType<EntityModel>(),
            ]),
        };

        EntityModel? ModelOf(EntityModel declared) =>
            views.Any(x => IsThat(x, declared))
                ? live.Views.FirstOrDefault(x => x.External is null && IsThat(x, declared))?.Model
                : declared;

        bool IsThat(ViewShape view, EntityModel declared) =>
            view.Module == module.ModuleName && view.Name == declared.Name;
    }

    private static IReadOnlyList<string> CommentsOf(
        ILookup<QualifiedEntityName, string> keys,
        IEnumerable<QualifiedEntityName> added,
        IEnumerable<EntityBeforeKeys> postponed,
        IEnumerable<ViewShape> views
    ) =>
        [
            .. keys.SelectMany(x => x.Distinct(), (x, waitsFor) => MessageOf(x.Key, waitsFor)),
            .. added.Select(x => $"`{x.Entity}` is new, and comes with the key."),
            .. postponed.SelectMany(
                x => x.Postponed,
                (x, member) => $"`{x.Name.Entity}.{member.Name}` is new, and comes with the key."
            ),
            .. views.Select(x => $"The view `{x.Name}` comes with the key."),
            "Take this `todo` away, and run `create` again for the rest.",
        ];

    private static bool HasProblems(
        IReadOnlyList<SchemaModel> models,
        NamingConvention convention,
        TargetDatabase target
    ) =>
        SchemaLinker
            .Link(models, convention, target)
            .SelectMany(x => SchemaReader.ProblemsOf(x, convention, target))
            .Any(x => x.IsError);

    // Those external entities, and the new ones that refer to them, themselves or through others.
    private static HashSet<QualifiedEntityName> Reaching(
        IEnumerable<QualifiedEntityName> externals,
        IReadOnlyList<EntityShape> added
    )
    {
        var reaching = externals.ToHashSet();

        while (
            added.FirstOrDefault(x =>
                !reaching.Contains(x.QualifiedName) && reaching.Any(x.RefersTo)
            )
                is { } next
        )
        {
            reaching.Add(next.QualifiedName);
        }

        return reaching;
    }

    // As it is live, or as it was kept.
    private static EntityModel? KnownAs(EntityShape entity, SchemaState given, SchemaShape live) =>
        live.Entity(entity.Module, entity.Name)?.Model
        ?? given
            .Entities.FirstOrDefault(x => x.Module == entity.Module && x.Entity.Name == entity.Name)
            ?.Entity;

    private static string MessageOf(QualifiedEntityName external, string waitsFor) =>
        $"The key of `{external.Entity}` waits for {waitsFor}, which leaves in this migration and reads the key before.";
}
