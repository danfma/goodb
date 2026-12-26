using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>One column of a primary key, in the table of its entity (040).</summary>
/// <param name="Column">The column.</param>
/// <param name="DslType">Its GoodbQL type.</param>
/// <param name="Path">The members from the entity to the value it holds, as <c>seat</c> and <c>row</c>.</param>
/// <param name="Names">What the columns of a reference to the entity are named after.</param>
internal sealed record KeyColumn(
    string Column,
    string DslType,
    EquatableArray<string> Path,
    EquatableArray<string> Names
)
{
    /// <summary>The PostgreSQL type of the column, or null for that of its value type (044).</summary>
    public DatabaseColumnType? ColumnType { get; init; }

    /// <summary>The property of the key type that holds the column, as <c>Row</c>.</summary>
    public string Property => string.Concat(Names.Select(Naming.ToPascalCase));
}

/// <summary>
/// A column of a reference and the part of the key of its target that it holds. A reference is a list of these pairs,
/// one for each column of the key.
/// </summary>
/// <param name="Column">The column of the table that refers.</param>
/// <param name="Referenced">The column of the key that it holds.</param>
/// <param name="DslType">The GoodbQL type of both.</param>
/// <param name="Path">The members from the target to the value, as <see cref="KeyColumn.Path"/>.</param>
/// <param name="Names">The reference and the part: what the column and the C# property are named after.</param>
internal sealed record ReferenceColumn(
    string Column,
    string Referenced,
    string DslType,
    EquatableArray<string> Path,
    EquatableArray<string> Names
)
{
    /// <summary>The PostgreSQL type of the column, which is that of the key it holds (044).</summary>
    public DatabaseColumnType? ColumnType { get; init; }

    /// <summary>The C# property of the entity that holds the column, as <c>SeatRow</c> or <c>WriterId</c>.</summary>
    public string Property => string.Concat(Names.Select(Naming.ToPascalCase));

    /// <summary>The property of the key type of the target that holds it: without the name of the reference.</summary>
    public string KeyProperty => string.Concat(Names.Skip(1).Select(Naming.ToPascalCase));

    /// <summary>What names the part in the column, after the name of the reference.</summary>
    public string Suffix(NamingConvention convention) =>
        string.Join("_", Names.Skip(1).Select(x => NamingConventions.Resolve(x, null, convention)));
}

/// <summary>Why an entity has no key that a reference could hold.</summary>
internal enum KeyProblem
{
    None,

    /// <summary>It has no primary key, or a part of it names nothing.</summary>
    Missing,

    /// <summary>A part of the key leads to an entity without one.</summary>
    Unreachable,

    /// <summary>A part of the key leads back to an entity on the way to it.</summary>
    Cycle,

    /// <summary>More columns than a database takes in a foreign key.</summary>
    TooWide,
}

/// <summary>The columns of the primary key of an entity, or why it has none that can be held.</summary>
internal sealed record EntityKey(IReadOnlyList<KeyColumn> Columns, KeyProblem Problem)
{
    public bool IsComposite => Columns.Count > 1;

    public static EntityKey Of(IReadOnlyList<KeyColumn> columns) => new(columns, KeyProblem.None);

    public static EntityKey Without(KeyProblem problem) => new([], problem);
}

/// <summary>
/// Follows the key of an entity through the references that are parts of it. What an entity is, and how a reference of
/// it is resolved, is for the caller to say: a table looks in its file, a unit in every module.
/// </summary>
internal static class KeyColumns
{
    // What PostgreSQL takes in an index, and so in a foreign key.
    public const int MaxColumns = 32;

    public static EntityKey Of<TEntity>(
        TEntity entity,
        Func<TEntity, EntityModel> model,
        Func<TEntity, ReferenceModel, TEntity?> target,
        NamingConvention convention
    )
        where TEntity : class => Of(entity, model, target, convention, []);

    /// <summary>
    /// The columns of a reference to <paramref name="referred"/>. Without a key that can be held, the one column that a
    /// reference has: what is wrong with it is said by the schema.
    /// </summary>
    public static IReadOnlyList<ReferenceColumn> OfReference<TEntity>(
        ReferenceModel reference,
        TEntity? referred,
        Func<TEntity, EntityModel> model,
        Func<TEntity, ReferenceModel, TEntity?> target,
        NamingConvention convention
    )
        where TEntity : class
    {
        var key = referred is null
            ? EntityKey.Without(KeyProblem.Missing)
            : Of(referred, model, target, convention);

        return Held(reference, key, convention);
    }

    private static IReadOnlyList<ReferenceColumn> Held(
        ReferenceModel reference,
        EntityKey key,
        NamingConvention convention
    )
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
                },
            ];
        }

        return
        [
            .. key.Columns.Select(x => new ReferenceColumn(
                string.Join(
                    "_",
                    x.Names.Prepend(reference.Name)
                        .Select(n => NamingConventions.Resolve(n, null, convention))
                ),
                x.Column,
                x.DslType,
                x.Path,
                new EquatableArray<string>([reference.Name, .. x.Names])
            )
            {
                ColumnType = x.ColumnType,
            }),
        ];
    }

    private static EntityKey Of<TEntity>(
        TEntity entity,
        Func<TEntity, EntityModel> model,
        Func<TEntity, ReferenceModel, TEntity?> target,
        NamingConvention convention,
        List<TEntity> followed
    )
        where TEntity : class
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
                },
            ]);
        }

        var members = EntityColumns.KeyMemberNames(declared);

        // A key of one reference is no key that another could hold.
        if (members.Count < 2)
        {
            return EntityKey.Without(KeyProblem.Missing);
        }

        var columns = new List<KeyColumn>();
        followed.Add(entity);

        try
        {
            foreach (var member in members)
            {
                if (declared.Properties.FirstOrDefault(x => x.Name == member) is { } property)
                {
                    columns.Add(
                        new KeyColumn(
                            EntityColumns.ValueColumn(property, convention),
                            property.DslType,
                            new EquatableArray<string>([member]),
                            new EquatableArray<string>([member])
                        )
                        {
                            ColumnType = property.ColumnType,
                        }
                    );
                }
                else if (
                    EntityColumns.ToOne(declared).FirstOrDefault(x => x.Name == member) is
                    { } reference
                )
                {
                    var next = target(entity, reference);

                    if (next is null)
                    {
                        return EntityKey.Without(KeyProblem.Unreachable);
                    }

                    if (followed.Contains(next))
                    {
                        return EntityKey.Without(KeyProblem.Cycle);
                    }

                    var key = Of(next, model, target, convention, followed);

                    if (key.Problem != KeyProblem.None)
                    {
                        return key.Problem == KeyProblem.Missing
                            ? EntityKey.Without(KeyProblem.Unreachable)
                            : key;
                    }

                    columns.AddRange(
                        Held(reference, key, convention)
                            .Select(x => new KeyColumn(
                                x.Column,
                                x.DslType,
                                new EquatableArray<string>([member, .. x.Path]),
                                x.Names
                            )
                            {
                                ColumnType = x.ColumnType,
                            })
                    );
                }
                else
                {
                    return EntityKey.Without(KeyProblem.Missing);
                }

                if (columns.Count > MaxColumns)
                {
                    return EntityKey.Without(KeyProblem.TooWide);
                }
            }
        }
        finally
        {
            followed.RemoveAt(followed.Count - 1);
        }

        return EntityKey.Of(columns);
    }
}
