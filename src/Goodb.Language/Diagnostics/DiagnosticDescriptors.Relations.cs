using Goodb.SourceGeneration.Emit;

namespace Goodb.SourceGeneration.Diagnostics;

internal static partial class DiagnosticDescriptors
{
    /// <summary>A link targets an entity that is not defined in the schema.</summary>
    public static readonly DiagnosticDescriptor UndefinedLinkTarget = new(
        id: "ORM002",
        title: "Link targets an undefined entity",
        messageFormat: "Link '{0}' targets entity '{1}', which is not defined in the schema, and is no value type; the value types are "
            + TypeMap.ValueTypes,
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>Two tables or constraints would have one name in the database.</summary>
    public static readonly DiagnosticDescriptor RepeatedRelationName = new(
        id: "ORM032",
        title: "Two things of one name in the database",
        messageFormat: "'{0}' would name both {1} and {2} in the database; name a constraint with 'name:'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>Two foreign keys of a table would have one name, which PostgreSQL refuses.</summary>
    public static readonly DiagnosticDescriptor RepeatedForeignKeyName = new(
        id: "ORM032",
        title: "Two things of one name in the database",
        messageFormat: "'{0}' would name both {1} and {2} in the database, and PostgreSQL takes one foreign key of a name in a table; {3} with '@foreign_key(name: \"…\")'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>Two references would be one foreign key twice, which PostgreSQL refuses.</summary>
    public static readonly DiagnosticDescriptor RepeatedForeignKey = new(
        id: "ORM032",
        title: "Two things of one name in the database",
        messageFormat: "'{0}' would name {1} twice in the database, for '{2}' and for '{3}', and PostgreSQL takes one foreign key of a name in a table; remove one of the two references, or give each its own columns",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A reference or a collection targets an abstract entity, which has no table.</summary>
    public static readonly DiagnosticDescriptor AbstractReferenceTarget = new(
        id: "ORM096",
        title: "Reference to an abstract entity",
        messageFormat: "Reference '{0}' targets '{1}', an abstract entity, which has no table; refer to a concrete entity",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A unit follows a reference to, or a collection of, an entity without a key of one column.</summary>
    public static readonly DiagnosticDescriptor JoinWithoutSingleKey = new(
        id: "ORM098",
        title: "Relationship over an entity without a single-column key",
        messageFormat: "'{0}' reads through '{1}', which needs '{2}' to have a primary key of one column",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A reference targets an entity whose composite primary key no columns can hold (040).</summary>
    public static readonly DiagnosticDescriptor CompositeKeyReference = new(
        id: "ORM165",
        title: "Reference to a key that cannot be held",
        messageFormat: "Reference '{0}' targets '{1}', whose primary key ({2}) no columns can hold: {3}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A reference targets an entity that has no primary key.</summary>
    public static readonly DiagnosticDescriptor KeylessReference = new(
        id: "ORM166",
        title: "Reference to an entity without a key",
        messageFormat: "Reference '{0}' targets '{1}', which has no primary key for the reference to hold; mark a member of '{1}' with @primary, or declare a value member here instead of the reference",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A composite key that leads back to its own entity (040).</summary>
    public static readonly DiagnosticDescriptor ReferenceToCircularKey = new(
        id: "ORM340",
        title: "Key that leads back to itself",
        messageFormat: "Reference '{0}' targets '{1}', whose primary key leads back to itself, so no columns could hold it",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary><c>@column</c> on a reference that is held by several columns (040).</summary>
    public static readonly DiagnosticDescriptor ColumnOfSeveralColumns = new(
        id: "ORM341",
        title: "One column name for several columns",
        messageFormat: "Reference '{0}' is held by {1} columns, one for each part of the key of '{2}', which @column cannot name; remove it",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>An entity named as the key type of another (040).</summary>
    public static readonly DiagnosticDescriptor NameOfAKeyType = new(
        id: "ORM343",
        title: "Entity named as the key type of another",
        messageFormat: "Entity '{0}' has the name of the type generated for the composite key of '{1}'; rename one of them",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A key that has a shared column that it does not name (040).</summary>
    public static readonly DiagnosticDescriptor UnnamedKeyColumn = new(
        id: "ORM345",
        title: "Column that a key does not name",
        messageFormat: "{0} of '{1}' names '{2}', which brings the column {3} that it does not name: name {4} too, "
            + "or write {5} in place of '{2}' for a key without {3}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );

    /// <summary>Several columns where one value is expected (040).</summary>
    public static readonly DiagnosticDescriptor SeveralColumnsForOneValue = new(
        id: "ORM342",
        title: "Several columns where one value is expected",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A shared part that is no member of the target (040).</summary>
    public static readonly DiagnosticDescriptor UnknownSharedPart = new(
        id: "ORM350",
        title: "Shared part that the target does not have",
        messageFormat: "Reference '{0}' targets '{1}', which has no member '{2}' that a column holds",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A member of the owner that cannot hold a part of what is referred to (040).</summary>
    public static readonly DiagnosticDescriptor UnfitSharedMember = new(
        id: "ORM351",
        title: "Member that cannot hold a shared part",
        messageFormat: "Reference '{0}' cannot take '{2}' of '{1}' from '{3}': {4}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>Parts in <c>by (…)</c> that match neither the primary key nor an unconditional <c>unique</c> (040, 086).</summary>
    public static readonly DiagnosticDescriptor SharedPartWithoutUnique = new(
        id: "ORM352",
        title: "Reference key without a primary or unique constraint",
        messageFormat: "Reference '{0}' refers to '{1}' by a key that is neither its primary key nor an unconditional 'unique'; add {2} to '{1}'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    // ORM553 retired — single-part entity keys are valid parameter types (086). Do not reuse.

    /// <summary>ORM595 — invalid <c>@when_deleted</c> argument or target (084).</summary>
    public static readonly DiagnosticDescriptor InvalidWhenDeleted = new(
        id: "ORM595",
        title: "Invalid '@when_deleted' rule",
        messageFormat: "'@when_deleted' on '{0}': {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM596 — <c>@when_deleted(null)</c> on a required reference or a primary key column (084).</summary>
    public static readonly DiagnosticDescriptor InvalidWhenDeletedNull = new(
        id: "ORM596",
        title: "'@when_deleted(null)' cannot null this reference",
        messageFormat: "'@when_deleted(null)' on '{0}.{1}': {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM597 — <c>@when_deleted(null)</c> on a reference with shared parts without <c>GoodbDatabases=PostgreSql</c> (077, 084).</summary>
    public static readonly DiagnosticDescriptor SharedWhenDeletedNullOnSqlite = new(
        id: "ORM597",
        title: "'@when_deleted(null)' with shared columns requires PostgreSQL alone",
        messageFormat: "'@when_deleted(null)' on '{0}.{1}', which shares columns with '{0}', emits 'ON DELETE SET NULL ({2})' on PostgreSQL 15+ and has no form on SQLite; set <GoodbDatabases>PostgreSql</GoodbDatabases> if the project runs on PostgreSQL alone",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM625 — <c>@foreign_key</c> on a reference without a name that a foreign key may have, or with more than it.</summary>
    public static readonly DiagnosticDescriptor InvalidForeignKeyName = new(
        id: "ORM625",
        title: "Invalid name of a foreign key",
        messageFormat: "'@foreign_key' on '{0}': {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM626 — <c>@foreign_key</c> on what is no reference to one entity.</summary>
    public static readonly DiagnosticDescriptor MisplacedForeignKeyName = new(
        id: "ORM626",
        title: "Name of a foreign key where there is none",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM627 — <c>@foreign_key</c> on a reference of an <c>external entity</c>.</summary>
    public static readonly DiagnosticDescriptor ForeignKeyNameOfExternalEntity = new(
        id: "ORM627",
        title: "Name of a foreign key of an external entity",
        messageFormat: "'@foreign_key' on '{0}.{1}': the external entity '{0}' has no foreign key that Goodb creates or changes; leave the annotation out",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM628 — invalid <c>by (…)</c> key clause on a reference or non-reference member (086).</summary>
    public static readonly DiagnosticDescriptor InvalidReferenceKeyClause = new(
        id: "ORM628",
        title: "Invalid 'by' key clause",
        messageFormat: "Reference '{0}' to '{1}': {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM629 — target member named in <c>by (…)</c> cannot be part of a referenced key (086).</summary>
    public static readonly DiagnosticDescriptor UnusableReferenceKeyPart = new(
        id: "ORM629",
        title: "Member cannot be part of a referenced key",
        messageFormat: "Reference '{0}' targets '{1}', whose member '{2}' cannot be part of a referenced key: {3}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM630 — optionality mismatch on a reference whose every part is shared (086).</summary>
    public static readonly DiagnosticDescriptor AllSharedReferenceOptionality = new(
        id: "ORM630",
        title: "All-shared reference optionality mismatch",
        messageFormat: "Reference '{0}' to '{1}': {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM631 — <c>@column</c> on a reference whose every part is shared and owns no column (086).</summary>
    public static readonly DiagnosticDescriptor ColumnOnAllSharedReference = new(
        id: "ORM631",
        title: "'@column' on a reference with no column of its own",
        messageFormat: "Reference '{0}' shares every part of its key and has no column of its own for '@column' to name",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM632 — generated key type name (<c>&lt;Entity&gt;Key</c> or <c>&lt;Entity&gt;By&lt;Parts&gt;</c>) collides with another type or member (086).</summary>
    public static readonly DiagnosticDescriptor KeyTypeNameCollision = new(
        id: "ORM632",
        title: "Generated key type name collides",
        messageFormat: "Key type '{0}' generated for '{1}' collides with {2}; rename one of them",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM633 — invalid <c>by (…)</c> key clause on a parameter or record, or keyless entity parameter without <c>by (…)</c> (086).</summary>
    public static readonly DiagnosticDescriptor InvalidKeyParameterClause = new(
        id: "ORM633",
        title: "Invalid key clause on a parameter or record",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM634 — reference or key compared directly with a plain value instead of naming a key part or passing a key (086).</summary>
    public static readonly DiagnosticDescriptor ReferenceComparedWithPlainValue = new(
        id: "ORM634",
        title: "Reference compared directly with a plain value",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM635 — comparison or assignment between incompatible key types, or plain value assigned directly to a reference (086).</summary>
    public static readonly DiagnosticDescriptor IncompatibleKeyTypes = new(
        id: "ORM635",
        title: "Incompatible key types",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM636 — invalid assignment to an all-shared reference, shared reference part, incomplete parts, mixed whole and part assignment, or a null beside a value in the parts of one reference (086).</summary>
    public static readonly DiagnosticDescriptor InvalidReferencePartAssignment = new(
        id: "ORM636",
        title: "Invalid reference or reference-part assignment",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM637 — <c>insert</c> <c>with</c> binding (primary key) assigned to a reference by an alternate key (086).</summary>
    public static readonly DiagnosticDescriptor InsertBindingKeyMismatch = new(
        id: "ORM637",
        title: "Insert binding holds primary key, not alternate key",
        messageFormat: "Binding '{0}' holds the primary key of '{1}' ('{2}'), which cannot be assigned to '{3}' ('{4}'); add 'returning' to the insert and assign by parts",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM684 — invalid <c>@checked_at</c> argument or target (097).</summary>
    public static readonly DiagnosticDescriptor InvalidCheckedAt = new(
        id: "ORM684",
        title: "Invalid '@checked_at'",
        messageFormat: "'@checked_at' on '{0}': {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM685 — <c>@checked_at(commit)</c> beside <c>@when_deleted(restrict)</c> (097).</summary>
    public static readonly DiagnosticDescriptor CheckedAtCommitWithRestrict = new(
        id: "ORM685",
        title: "'@checked_at(commit)' with '@when_deleted(restrict)'",
        messageFormat: "'{0}.{1}' has '@checked_at(commit)' and '@when_deleted(restrict)', and 'restrict' always refuses the delete at once; leave '@when_deleted' out to have the delete checked at the commit too, or leave '@checked_at(commit)' out",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
}
