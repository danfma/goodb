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

    /// <summary>The size that the type of the column declares (079), or null.</summary>
    public TypeSize? Size { get; init; }

    public StoredType Stored => StoredType.Of(DslType, ColumnType);

    /// <summary>The C# type of the user that the value has (045), or null.</summary>
    public CSharpType? CSharp { get; init; }

    /// <summary>The property of the key type that holds the column, as <c>Row</c>.</summary>
    public string Property => string.Concat(Names.Select(Naming.ToPascalCase));

    /// <summary>What names the part in the column of a reference, after the name of the reference.</summary>
    public string Suffix(NamingConvention convention) => SuffixOf(Names, convention);

    public static string SuffixOf(IEnumerable<string> names, NamingConvention convention) =>
        string.Join("_", names.Select(x => NamingConventions.Resolve(x, null, convention)));
}

/// <summary>
/// A column of a reference and the part of the key of its target that it holds. A reference is a list of these pairs,
/// one for each column of the key.
/// </summary>
/// <param name="Column">The column of the table that refers.</param>
/// <param name="Referenced">The column of the key that it holds.</param>
/// <param name="DslType">The GoodbQL type of both.</param>
/// <param name="Path">The members from the target to the value, as <see cref="KeyColumn.Path"/>.</param>
/// <param name="Names">
/// What the column and the C# property are named after: the reference and the part, or, for a shared one, what names the
/// column of the owner.
/// </param>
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

    /// <summary>The size that the type of the column declares (079), or null.</summary>
    public TypeSize? Size { get; init; }

    public StoredType Stored => StoredType.Of(DslType, ColumnType);

    /// <summary>
    /// The member of the owner that holds the column, when the reference shares it (040); null for a column of the
    /// reference itself.
    /// </summary>
    public string? Holder { get; init; }

    /// <summary>
    /// The member of the target that holds the column there, when the part that was written shares it; null when it is of
    /// that part.
    /// </summary>
    public string? PartHolder { get; init; }

    /// <summary>
    /// The one member of the target that <c>reference.part</c> names the column by, whichever of the shared parts led to
    /// it; null without a path.
    /// </summary>
    public string? Part => PartHolder ?? (Path.Count > 0 ? Path[0] : null);

    /// <summary>The C# type of the user that the value has (045), or null.</summary>
    public CSharpType? CSharp { get; init; }

    /// <summary>The members from the owner to the value of a shared column; none for a column of the reference.</summary>
    public EquatableArray<string> HolderPath { get; init; }

    /// <summary>
    /// Whether the owner member that holds this shared column is optional (086); only allowed when every part of the
    /// reference is shared.
    /// </summary>
    public bool HolderIsNullable { get; init; }

    /// <summary>Whether a member of the owner holds the column, which the reference then neither declares nor writes.</summary>
    public bool IsShared => Holder is not null;

    /// <summary>The C# property of the entity that holds the column, as <c>SeatRow</c> or <c>WriterId</c>.</summary>
    public string Property => string.Concat(Names.Select(Naming.ToPascalCase));

    /// <summary>The property of the key type of the target that holds it: without the name of the reference.</summary>
    public string KeyProperty => string.Concat(Names.Skip(1).Select(Naming.ToPascalCase));

    /// <summary>What names the part in the column, after the name of the reference.</summary>
    public string Suffix(NamingConvention convention) =>
        KeyColumn.SuffixOf(Names.Skip(1), convention);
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

/// <summary>The columns that are of the reference itself.</summary>
internal static class ReferenceColumnLists
{
    /// <summary>Without those that members of the owner hold: what the reference declares and writes.</summary>
    public static IReadOnlyList<ReferenceColumn> Own(this IReadOnlyList<ReferenceColumn> columns) =>
        columns.Any(x => x.IsShared) ? [.. columns.Where(x => !x.IsShared)] : columns;

    /// <summary>
    /// The columns that are null when an optional reference is absent: its own columns, or, when every part is shared,
    /// the optional shared members among them (084, 086).
    /// </summary>
    public static IReadOnlyList<ReferenceColumn> NullableColumns(
        this IReadOnlyList<ReferenceColumn> columns
    )
    {
        var own = columns.Own();

        return own.Count > 0 ? own : [.. columns.Where(x => x.HolderIsNullable)];
    }

    /// <summary>
    /// The columns whose non-null presence proves an optional reference is present: the first own column when the
    /// reference owns columns (held together by an all-or-none check), or every distinct optional shared column when
    /// every part is shared (no all-or-none check).
    /// </summary>
    public static IReadOnlyList<ReferenceColumn> GuardColumns(
        this IReadOnlyList<ReferenceColumn> columns
    )
    {
        var own = columns.Own();

        if (own.Count > 0)
        {
            return [own[0]];
        }

        return
        [
            .. columns
                .Where(x => x.HolderIsNullable)
                .GroupBy(x => x.Column, StringComparer.Ordinal)
                .Select(x => x.First()),
        ];
    }

    /// <summary>
    /// The columns that represent a reference's key value when grouped or read as a key: for a reference targeting a
    /// single-column primary key while sharing extra columns with its owner (such as a tenant column), its single own
    /// primary-key column; otherwise all columns of the reference (086, 087).
    /// </summary>
    public static IReadOnlyList<ReferenceColumn> GroupKeyColumns(
        this IReadOnlyList<ReferenceColumn> columns,
        EntityModel target
    )
    {
        if (
            columns.Count > 1
            && EntityColumns.SingleKey(target) is { } singleKey
            && columns.Own() is [var own]
            && own.Path is [var partName]
            && partName == singleKey.Name
        )
        {
            return [own];
        }

        return columns;
    }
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
        where TEntity : class =>
        new KeyResolution<TEntity>(model, target, convention).KeyOf(entity);

    /// <summary>
    /// The columns of a reference of <paramref name="owner"/> to <paramref name="referred"/>. Without a key that can be
    /// held, the one column that a reference has, and without the shared parts that cannot be: what is wrong with them is
    /// said by the schema.
    /// </summary>
    public static IReadOnlyList<ReferenceColumn> OfReference<TEntity>(
        TEntity owner,
        ReferenceModel reference,
        TEntity? referred,
        Func<TEntity, EntityModel> model,
        Func<TEntity, ReferenceModel, TEntity?> target,
        NamingConvention convention
    )
        where TEntity : class =>
        new KeyResolution<TEntity>(model, target, convention)
            .ColumnsOf(owner, reference, referred)
            .Columns;

    /// <summary>What is wrong with the shared parts of a reference, or null.</summary>
    public static SharedProblem? SharedProblemOf<TEntity>(
        TEntity owner,
        ReferenceModel reference,
        TEntity referred,
        Func<TEntity, EntityModel> model,
        Func<TEntity, ReferenceModel, TEntity?> target,
        NamingConvention convention
    )
        where TEntity : class =>
        new KeyResolution<TEntity>(model, target, convention)
            .ColumnsOf(owner, reference, referred)
            .Problem;
}
