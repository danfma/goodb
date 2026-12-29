using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>A column that a side of a foreign key has, and what the database holds there.</summary>
/// <param name="Column">Its name.</param>
/// <param name="DslType">The value type.</param>
/// <param name="ColumnType">The type of the column when it is another one (044).</param>
/// <param name="IsNullable">Whether a row may be without a value there.</param>
internal sealed record KeySideColumn(
    string Column,
    string DslType,
    DatabaseColumnType? ColumnType,
    bool IsNullable
);

/// <summary>The columns of the two sides of a <c>@foreign_key</c> (076), read as <c>@unique</c> reads its names.</summary>
internal static class ForeignKeySides
{
    /// <summary>
    /// The columns that the names give, in their order. Null when one of them gives none, which
    /// <paramref name="unknown"/> then is.
    /// </summary>
    public static IReadOnlyList<KeySideColumn>? Columns(
        EntityModel entity,
        IEnumerable<string> names,
        ReferenceTargets targets,
        NamingConvention convention,
        out string? unknown
    )
    {
        var columns = new List<KeySideColumn>();
        unknown = null;

        foreach (var name in names)
        {
            var given = ColumnsOf(entity, name, targets, convention);

            if (given.Count == 0)
            {
                unknown = name;

                return null;
            }

            columns.AddRange(given);
        }

        return columns;
    }

    /// <summary>
    /// The columns of the primary key of an entity, as a reference to it holds them; null when it has none that could be
    /// held.
    /// </summary>
    public static IReadOnlyList<KeySideColumn>? KeyOf(
        EntityModel target,
        ReferenceTargets targets,
        NamingConvention convention
    )
    {
        var key = targets.KeyOf(target, convention);

        return key.Problem == KeyProblem.None
            ?
            [
                .. key.Columns.Select(x => new KeySideColumn(
                    x.Column,
                    x.DslType,
                    x.ColumnType,
                    IsNullable: false
                )),
            ]
            : null;
    }

    /// <summary>
    /// Whether a database lets a key refer to these columns: they are the primary key of the entity, or those of a
    /// <c>unique</c>, in any order.
    /// </summary>
    public static bool IsKey(
        EntityModel target,
        IEnumerable<KeySideColumn> columns,
        ReferenceTargets targets,
        NamingConvention convention
    )
    {
        var wanted = new HashSet<string>(
            columns.Select(x => x.Column),
            System.StringComparer.Ordinal
        );

        bool IsThat(IReadOnlyList<KeySideColumn>? key) =>
            key is not null && wanted.SetEquals(key.Select(x => x.Column));

        return IsThat(KeyOf(target, targets, convention))
            || UniqueKeys
                .Of(target)
                .Any(names => IsThat(Columns(target, names, targets, convention, out _)));
    }

    /// <summary>
    /// The columns of both sides, one pair for each; null when the key cannot be read, as in the middle of a migration,
    /// where the target or a member may still be missing.
    /// </summary>
    public static (
        EntityModel Target,
        IReadOnlyList<KeySideColumn> Own,
        IReadOnlyList<KeySideColumn> Referred
    )? Of(
        EntityModel entity,
        ForeignKeyModel key,
        ReferenceTargets targets,
        NamingConvention convention
    )
    {
        if (targets.Target(key) is not { } target)
        {
            return null;
        }

        var own =
            key.Held?.Columns.ToList()
            ?? Columns(entity, key.Members.Select(x => x.Name), targets, convention, out _);

        var referred =
            key.TargetMembers.Count == 0
                ? KeyOf(target, targets, convention)
                : Columns(
                    target,
                    key.TargetMembers.Select(x => x.Name),
                    targets,
                    convention,
                    out _
                );

        return own is null || referred is null || own.Count != referred.Count
            ? null
            : (target, own, referred);
    }

    /// <summary>The foreign key as the table of the entity declares it; null when it cannot be read.</summary>
    public static ForeignKeyDef? Definition(
        EntityModel entity,
        ForeignKeyModel key,
        ReferenceTargets targets,
        string schema,
        NamingConvention convention
    )
    {
        if (Of(entity, key, targets, convention) is not var (target, own, referred))
        {
            return null;
        }

        return new ForeignKeyDef(
            key.SqlName
                ?? ForeignKeys.NameOf(
                    EntityTables.NameOf(entity, convention),
                    own.Select(x => x.Column)
                ),
            new EquatableArray<ForeignKeyColumn>([
                .. own.Zip(referred, (x, y) => new ForeignKeyColumn(x.Column, y.Column)),
            ]),
            EntityTables.Of(
                target,
                // One of another module is in the schema of that module (049).
                target.Module == entity.Module
                    ? schema
                    : EntityTables.SchemaOf(target, schema, convention),
                convention
            )
        )
        {
            DeleteRule = key.OnDelete?.Action ?? ForeignKeyDeleteRule.None,
            IsDeclared = true,
            IsNameWritten = key.SqlName is not null,
        };
    }

    // A value member gives its column; a reference every column that holds it, or those of the part that is named.
    private static IReadOnlyList<KeySideColumn> ColumnsOf(
        EntityModel entity,
        string name,
        ReferenceTargets targets,
        NamingConvention convention
    )
    {
        if (entity.Properties.FirstOrDefault(x => x.Name == name) is { } property)
        {
            return property.IsValueCollection
                ? []
                :
                [
                    new KeySideColumn(
                        EntityColumns.ValueColumn(property, convention),
                        property.DslType,
                        property.ColumnType,
                        property.IsNullable
                    ),
                ];
        }

        var member = PartName.MemberOf(name);
        var reference = EntityColumns.ToOne(entity).FirstOrDefault(x => x.Name == member);

        if (reference is null || targets.Target(reference) is null)
        {
            return [];
        }

        return
        [
            .. PartName
                .Named(name, targets.ColumnsOf(entity, reference, convention))
                .Select(x => new KeySideColumn(
                    x.Column,
                    x.DslType,
                    x.ColumnType,
                    // A shared column is held by a member that every row has.
                    !x.IsShared && !reference.IsRequired
                )),
        ];
    }
}
