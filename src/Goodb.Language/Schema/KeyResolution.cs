using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>Which rule of <c>by (…)</c> or shared parts a reference breaks (040, 086).</summary>
internal enum SharedProblemKind
{
    /// <summary>A part that is no member of the target with a column (<c>ORM350</c>).</summary>
    UnknownPart,

    /// <summary>A target part that cannot be part of a referenced key (<c>ORM629</c>).</summary>
    UnusablePart,

    /// <summary>A member of the owner that cannot hold the part (<c>ORM351</c>).</summary>
    UnfitMember,

    /// <summary>The target has neither a primary key nor an unconditional <c>unique</c> over the parts (<c>ORM352</c>).</summary>
    NoUnique,

    /// <summary>Optionality mismatch on an all-shared reference (<c>ORM630</c>).</summary>
    AllSharedOptionality,

    /// <summary><c>@column</c> on an all-shared reference that owns no column (<c>ORM631</c>).</summary>
    ColumnOnAllShared,

    /// <summary>A part and the member that holds it have two column types (<c>ORM394</c>).</summary>
    TwoColumnTypes,

    /// <summary>Parts written in a way that cannot be held (<c>ORM628</c>).</summary>
    Unreadable,

    /// <summary>What the parser refused and said all there is of: the reference has no columns, and nothing is added.</summary>
    ToldByParser,
}

/// <summary>Why the shared parts of a reference cannot be held.</summary>
/// <param name="Kind">The rule.</param>
/// <param name="Location">Where it is broken.</param>
/// <param name="Said">What the message says, after the name of the reference and that of its target.</param>
internal sealed record SharedProblem(
    SharedProblemKind Kind,
    LocationInfo Location,
    EquatableArray<string> Said
)
{
    /// <summary>
    /// Whether the reference has its shared columns all the same, as when only a type differs or the target has no
    /// constraint over them, which a migration passes through between the statement of the target and that of the owner.
    /// </summary>
    public bool HoldsColumns { get; init; }

    /// <summary>
    /// Whether what the reference would hold leads back to itself, so that a key made of it has no columns either.
    /// </summary>
    public bool IsCircular { get; init; }
}

/// <summary>The columns of a reference, with what is wrong with its shared parts.</summary>
internal sealed record ResolvedReference(
    IReadOnlyList<ReferenceColumn> Columns,
    SharedProblem? Problem = null
);

/// <summary>
/// The columns of keys and of references, as one walk over the entities: what is followed is held, so that a key or a
/// reference that leads back to itself ends. What is resolved is kept for the walk: there are many ways to each level of
/// a chain of shared keys, and resolving it for each doubles the work at each level. What was cut where it came back to
/// something that was followed before it depends on the way that led there, and is kept only until the walk is back where
/// it started: a circle of references would be followed along every way through it otherwise.
/// </summary>
internal sealed class KeyResolution<TEntity>(
    Func<TEntity, EntityModel> model,
    Func<TEntity, ReferenceModel, TEntity?> target,
    NamingConvention convention
)
    where TEntity : class
{
    // What is followed, each with how deep in the walk it was entered.
    // Keyed by reference identity so record-valued entities (EntityModel, CatalogEntity) do not recursively hash
    // every property, constraint, and policy expression tree on every lookup.
    private readonly Dictionary<TEntity, int> _keys = new(ReferenceIdentity<TEntity>.Instance);

    private readonly Dictionary<(TEntity Owner, string Member), int> _references = new(
        ReferenceMemberIdentity<TEntity>.Instance
    );

    private readonly Dictionary<TEntity, EntityKey> _resolvedKeys = new(
        ReferenceIdentity<TEntity>.Instance
    );

    private readonly Dictionary<
        (TEntity Owner, string Member),
        ResolvedReference
    > _resolvedReferences = new(ReferenceMemberIdentity<TEntity>.Instance);

    // What of the above is kept only until the walk is back where it started.
    private readonly HashSet<TEntity> _passingKeys = new(ReferenceIdentity<TEntity>.Instance);

    private readonly HashSet<(TEntity Owner, string Member)> _passingReferences = new(
        ReferenceMemberIdentity<TEntity>.Instance
    );

    // The least deep of what the walk came back to, since it entered what is being resolved.
    private int _shallowestCut = int.MaxValue;

    private int Depth => _keys.Count + _references.Count;

    public EntityKey KeyOf(TEntity entity)
    {
        if (_resolvedKeys.TryGetValue(entity, out var resolved))
        {
            if (_passingKeys.Contains(entity))
            {
                Cut(0);
            }

            return resolved;
        }

        var (key, isOwn) = Followed(() => WalkKey(entity));

        _resolvedKeys[entity] = key;

        if (!isOwn)
        {
            _passingKeys.Add(entity);
        }

        ForgetPassing();

        return key;
    }

    /// <summary>The columns of an explicit member list (such as a composite <c>unique</c>) on <paramref name="entity"/>.</summary>
    public EntityKey KeyOfMembers(TEntity entity, IReadOnlyList<string> members)
    {
        if (members.Count == 0)
        {
            return EntityKey.Without(KeyProblem.Missing);
        }

        if (_keys.TryGetValue(entity, out var entered))
        {
            Cut(entered);

            return EntityKey.Without(KeyProblem.Cycle);
        }

        _keys.Add(entity, Depth);

        try
        {
            return CompositeKey(entity, model(entity), members);
        }
        finally
        {
            _keys.Remove(entity);
        }
    }

    public ResolvedReference ColumnsOf(
        TEntity owner,
        ReferenceModel reference,
        TEntity? referred
    ) =>
        ColumnsOf(
            owner,
            reference,
            referred,
            referred is null ? EntityKey.Without(KeyProblem.Missing) : KeyOf(referred)
        );

    // With the key at hand: asking for it again at each level of a key doubles the work at each.
    private ResolvedReference ColumnsOf(
        TEntity owner,
        ReferenceModel reference,
        TEntity? referred,
        EntityKey key
    )
    {
        if (referred is null || !reference.HasExplicitKey)
        {
            return new ResolvedReference(Plain(reference, key));
        }

        var named = (owner, reference.Name);

        if (_resolvedReferences.TryGetValue(named, out var resolved))
        {
            if (_passingReferences.Contains(named))
            {
                Cut(0);
            }

            return resolved;
        }

        if (_references.TryGetValue(named, out var entered))
        {
            Cut(entered);

            var first =
                reference.KeyParts.FirstOrDefault(x => x.IsShared)
                ?? (reference.KeyParts.Count > 0 ? reference.KeyParts[0] : null);

            var location = first?.Location ?? reference.TargetLocation;
            var part = first?.Part ?? reference.Name;
            var member = first?.SharedWith ?? part;

            return new ResolvedReference(
                Plain(reference, key),
                new SharedProblem(
                    SharedProblemKind.UnfitMember,
                    location,
                    new EquatableArray<string>([
                        part,
                        member,
                        "it is held through this reference itself",
                    ])
                )
                {
                    IsCircular = true,
                }
            );
        }

        var (columns, isOwn) = Followed(() => Shared(owner, reference, referred, key));

        _resolvedReferences[named] = columns;

        if (!isOwn)
        {
            _passingReferences.Add(named);
        }

        ForgetPassing();

        return columns;
    }

    private ResolvedReference Shared(
        TEntity owner,
        ReferenceModel reference,
        TEntity referred,
        EntityKey key
    )
    {
        var named = (owner, reference.Name);
        _references.Add(named, Depth);

        try
        {
            return new SharedReference<TEntity>(this, model, target, convention).Resolve(
                owner,
                reference,
                referred,
                key
            );
        }
        finally
        {
            _references.Remove(named);
        }
    }

    private void Cut(int entered) => _shallowestCut = Math.Min(_shallowestCut, entered);

    private void ForgetPassing()
    {
        if (Depth > 0)
        {
            return;
        }

        foreach (var entity in _passingKeys)
        {
            _resolvedKeys.Remove(entity);
        }

        foreach (var reference in _passingReferences)
        {
            _resolvedReferences.Remove(reference);
        }

        _passingKeys.Clear();
        _passingReferences.Clear();
    }

    // What 'resolve' gives, and whether it is the same however it is reached: nothing it came back to was entered before
    // it.
    private (T Result, bool IsOwn) Followed<T>(Func<T> resolve)
    {
        var depth = Depth;
        var outer = _shallowestCut;
        _shallowestCut = int.MaxValue;

        var result = resolve();

        var isOwn = _shallowestCut >= depth;
        _shallowestCut = Math.Min(outer, _shallowestCut);

        return (result, isOwn);
    }

    /// <summary>The columns of a reference that shares nothing: one for each column of the key.</summary>
    public IReadOnlyList<ReferenceColumn> Plain(ReferenceModel reference, EntityKey key)
    {
        if (!key.IsComposite)
        {
            var single = key.Columns.Count > 0 ? key.Columns[0] : null;

            return
            [
                new ReferenceColumn(
                    EntityColumns.ForeignKeyColumn(reference, convention),
                    single?.Column ?? "id",
                    single?.DslType ?? "Uuid",
                    single?.Path ?? new EquatableArray<string>(["id"]),
                    new EquatableArray<string>([reference.Name, "id"])
                )
                {
                    ColumnType = single?.ColumnType,
                    Size = single?.Size,
                    CSharp = single?.CSharp,
                },
            ];
        }

        return [.. key.Columns.Select(x => OfPart(reference, x))];
    }

    /// <summary>The column that a reference to a key of several has for one of its parts.</summary>
    public ReferenceColumn OfPart(ReferenceModel reference, KeyColumn part) =>
        new(
            string.Join(
                "_",
                part.Names.Prepend(reference.Name)
                    .Select(n => NamingConventions.Resolve(n, null, convention))
            ),
            part.Column,
            part.DslType,
            part.Path,
            new EquatableArray<string>([reference.Name, .. part.Names])
        )
        {
            ColumnType = part.ColumnType,
            Size = part.Size,
            CSharp = part.CSharp,
        };

    private EntityKey WalkKey(TEntity entity)
    {
        var declared = model(entity);

        if (EntityColumns.SingleKey(declared) is { } single)
        {
            return EntityKey.Of([
                new KeyColumn(
                    EntityColumns.ValueColumn(single, convention),
                    single.DslType,
                    new EquatableArray<string>([single.Name]),
                    new EquatableArray<string>([single.Name])
                )
                {
                    ColumnType = single.ColumnType,
                    Size = single.Size,
                    CSharp = single.CSharp,
                },
            ]);
        }

        var members = EntityColumns.KeyNames(declared);

        // A key of one reference is no key that another could hold.
        if (members.Count < 2)
        {
            return EntityKey.Without(KeyProblem.Missing);
        }

        // A reference that it holds shares a part through the key that is being resolved, whose columns would be of itself.
        if (_keys.TryGetValue(entity, out var entered))
        {
            Cut(entered);

            return EntityKey.Without(KeyProblem.Cycle);
        }

        _keys.Add(entity, Depth);

        try
        {
            return CompositeKey(entity, declared, members);
        }
        finally
        {
            _keys.Remove(entity);
        }
    }

    private EntityKey CompositeKey(
        TEntity entity,
        EntityModel declared,
        IReadOnlyList<string> members
    )
    {
        var columns = new List<KeyColumn>();

        foreach (var member in members)
        {
            if (declared.Properties.FirstOrDefault(x => x.Name == member) is { } property)
            {
                Add(
                    columns,
                    new KeyColumn(
                        EntityColumns.ValueColumn(property, convention),
                        property.DslType,
                        new EquatableArray<string>([member]),
                        new EquatableArray<string>([member])
                    )
                    {
                        ColumnType = property.ColumnType,
                        Size = property.Size,
                        CSharp = property.CSharp,
                    }
                );
            }
            else if (
                EntityColumns
                    .ToOne(declared)
                    .FirstOrDefault(x => x.Name == PartName.MemberOf(member)) is
                { } reference
            )
            {
                var next = target(entity, reference);

                if (next is null)
                {
                    return EntityKey.Without(KeyProblem.Unreachable);
                }

                if (_keys.TryGetValue(next, out var entered))
                {
                    Cut(entered);

                    return EntityKey.Without(KeyProblem.Cycle);
                }

                var key = KeyOf(next);

                if (
                    key.Problem != KeyProblem.None
                    && !(reference.HasExplicitKey && key.Problem == KeyProblem.Missing)
                )
                {
                    return key.Problem == KeyProblem.Missing
                        ? EntityKey.Without(KeyProblem.Unreachable)
                        : key;
                }

                var resolved = ColumnsOf(entity, reference, next, key);

                if (resolved.Problem is { IsCircular: true })
                {
                    return EntityKey.Without(KeyProblem.Cycle);
                }

                var named = PartName.Named(member, resolved.Columns).ToList();

                if (named.Count == 0)
                {
                    return EntityKey.Without(
                        key.Problem == KeyProblem.Missing
                            ? KeyProblem.Unreachable
                            : KeyProblem.Missing
                    );
                }

                foreach (var column in named)
                {
                    // A shared column is that of the member that holds it, which the key may name too.
                    Add(
                        columns,
                        new KeyColumn(
                            column.Column,
                            column.DslType,
                            column.IsShared
                                ? column.HolderPath
                                : new EquatableArray<string>([reference.Name, .. column.Path]),
                            column.Names
                        )
                        {
                            ColumnType = column.ColumnType,
                            Size = column.Size,
                            CSharp = column.CSharp,
                        }
                    );
                }
            }
            else
            {
                return EntityKey.Without(KeyProblem.Missing);
            }

            if (columns.Count > KeyColumns.MaxColumns)
            {
                return EntityKey.Without(KeyProblem.TooWide);
            }
        }

        return EntityKey.Of(columns);
    }

    private static void Add(List<KeyColumn> columns, KeyColumn column)
    {
        if (columns.All(x => x.Column != column.Column))
        {
            columns.Add(column);
        }
    }
}
