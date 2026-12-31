using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// The entities declared whole whose new key gives a reference other columns, which only the SQL of the <c>declare</c>
/// makes. Between the two no statement may run: it would make the foreign key anew, over columns that are not there.
/// </summary>
internal sealed class ExternalKeyChanges
{
    private readonly HashSet<QualifiedEntityName> _entities;

    private ExternalKeyChanges(
        HashSet<QualifiedEntityName> entities,
        IReadOnlyList<DeclaredWhole> beforeReferrers,
        IReadOnlyList<DeclaredWhole> beforeDeclare
    )
    {
        _entities = entities;
        BeforeReferrers = beforeReferrers;
        BeforeDeclare = beforeDeclare;
    }

    /// <summary>What is declared before everything that may refer to it.</summary>
    public IReadOnlyList<DeclaredWhole> BeforeReferrers { get; }

    /// <summary>What is declared right before the <c>declare</c>.</summary>
    public IReadOnlyList<DeclaredWhole> BeforeDeclare { get; }

    /// <param name="statements">The entities that are declared whole.</param>
    /// <param name="match">The entities of the migrations and of the project.</param>
    /// <param name="writable">The other entities whose changes are written now.</param>
    /// <param name="keys">What the <c>declare</c> says of their members.</param>
    public static ExternalKeyChanges Of(
        IReadOnlyList<DeclaredWhole> statements,
        SchemaMatch match,
        IEnumerable<EntityPair> writable,
        KeyRedefinitions keys
    )
    {
        var referredByDeclare = writable
            .Where(x => !x.IsRestored)
            .SelectMany(pair => pair.Source.TargetsOf(keys.DeclaredIn(pair).Has))
            .ToHashSet();

        var stated = statements.Select(x => x.Entity.QualifiedName).ToHashSet();

        var entities = match
            .Pairs.Where(x =>
                stated.Contains(x.QualifiedName)
                && x.HasAnotherKey
                && referredByDeclare.Contains(x.QualifiedName)
            )
            .Select(x => x.QualifiedName)
            .ToHashSet();

        // One that refers to such a key is read with it.
        while (
            statements.FirstOrDefault(x =>
                !entities.Contains(x.Entity.QualifiedName)
                && x.Entity.TargetsOf(_ => true).Any(entities.Contains)
            )
                is { } next
        )
        {
            entities.Add(next.Entity.QualifiedName);
        }

        return new ExternalKeyChanges(
            entities,
            [.. statements.Where(x => !entities.Contains(x.Entity.QualifiedName))],
            [.. statements.Where(x => entities.Contains(x.Entity.QualifiedName))]
        );
    }

    /// <summary>Whether the entity refers to one that is declared right before the <c>declare</c>.</summary>
    public bool AreReferredBy(EntityShape entity) =>
        entity.TargetsOf(_ => true).Any(_entities.Contains);
}
