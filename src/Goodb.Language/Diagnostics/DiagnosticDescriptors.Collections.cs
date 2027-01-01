namespace Goodb.SourceGeneration.Diagnostics;

internal static partial class DiagnosticDescriptors
{
    /// <summary>A shape nests a collection inside the elements of another collection (018).</summary>
    public static readonly DiagnosticDescriptor NestedShapeCollection = new(
        id: "ORM037",
        title: "Collection inside a collection",
        messageFormat: "Query '{0}' selects the collection '{1}' inside the elements of another collection, which is not supported yet; read it with a query of its own",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A shape selects a collection whose target has no reference back to the owner (018).</summary>
    public static readonly DiagnosticDescriptor CollectionWithoutBacklink = new(
        id: "ORM038",
        title: "Collection without a reference back to its owner",
        messageFormat: "Query '{0}' selects the collection '{1}', but entity '{2}' has no reference to '{3}' to find its elements by",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A shape selects a collection whose target has several references back to the owner (009 R4).</summary>
    public static readonly DiagnosticDescriptor AmbiguousCollectionBacklink = new(
        id: "ORM039",
        title: "Collection with more than one reference back to its owner",
        messageFormat: "Query '{0}' selects the collection '{1}', but entity '{2}' refers to '{3}' more than once ({4}), so say whose elements it holds after its type, as in '(owner: {5})'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A <c>List</c> without <c>order:</c> (030 FR-001).</summary>
    public static readonly DiagnosticDescriptor ListWithoutOrder = new(
        id: "ORM175",
        title: "List without an order",
        messageFormat: "'{0}' is a List, which has an order: write '{0}: List<{1}>(order: {2})', naming members of '{1}', or 'index: member' for a member that keeps the positions; a Set has no order",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A member of <c>order:</c> that cannot order (030 FR-002).</summary>
    public static readonly DiagnosticDescriptor UnorderableMember = new(
        id: "ORM176",
        title: "Member that cannot order a list",
        messageFormat: "'{0}' cannot be ordered by '{1}': {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A <c>Map</c> without <c>key:</c> (030 FR-005).</summary>
    public static readonly DiagnosticDescriptor MapWithoutKey = new(
        id: "ORM177",
        title: "Map without a key",
        messageFormat: "'{0}' is a Map, which has a key: write '{0}: Map<{2}, {1}>(key: member)', naming a required {2} member of '{1}'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>The same of a map of values that an entity holds (047), whose type is not to be changed.</summary>
    public static readonly DiagnosticDescriptor MapOfValuesWithoutKey = new(
        id: "ORM177",
        title: "Map without a key",
        messageFormat: "'{0}' is a Map, which has a key: write 'key: member' beside 'from:' and 'value:', naming a required {2} member of '{1}'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A <c>key:</c> that names a member that cannot be one (030 FR-006).</summary>
    public static readonly DiagnosticDescriptor UnusableKeyMember = new(
        id: "ORM178",
        title: "Member that cannot be the key of a collection",
        messageFormat: "'{0}' cannot be keyed by '{1}': {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A <c>Map</c> whose key is not unique in its owner (030 FR-008).</summary>
    public static readonly DiagnosticDescriptor SharedMapKey = new(
        id: "ORM179",
        title: "Key that two elements can share",
        messageFormat: "Two elements of '{0}' could have the same '{1}': write 'unique({2}, {1})' in 'rules' of 'entity {3}'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A <c>Map</c> of a key type that cannot identify (030 FR-007).</summary>
    public static readonly DiagnosticDescriptor UnusableKeyType = new(
        id: "ORM180",
        title: "Type that cannot be the key of a collection",
        messageFormat: "'{0}' cannot have keys of type '{1}': a key is of a value type that a primary key takes",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A <c>List</c> whose order could not be total (030 FR-003).</summary>
    public static readonly DiagnosticDescriptor ListOfElementWithoutKey = new(
        id: "ORM181",
        title: "List of an element without a primary key",
        messageFormat: "'{0}' cannot be a List: '{1}' has no primary key, which ends the order; declare one, or use a Bag",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>An option that a collection does not take, or a value an option does not take (034 FR-002).</summary>
    public static readonly DiagnosticDescriptor InvalidCollectionOption = new(
        id: "ORM300",
        title: "Invalid option of a collection",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>An <c>owner:</c> that names no reference of the element back to the entity (034 FR-005).</summary>
    public static readonly DiagnosticDescriptor OwnerThatIsNoBacklink = new(
        id: "ORM301",
        title: "Owner that is no reference back",
        messageFormat: "'{0}' cannot be owned through '{1}', which is no reference of '{2}' to '{3}': {4}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A <c>Set</c> whose elements nothing tells apart (034 FR-007).</summary>
    public static readonly DiagnosticDescriptor SetOfElementWithoutKey = new(
        id: "ORM302",
        title: "Set of an element without a key",
        messageFormat: "'{0}' cannot be a Set: '{1}' has no primary key to tell its elements by; name a member of it with 'key:', or declare the collection a Bag",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A shape of a <c>Set</c> that leaves out a member of its key (034 FR-008).</summary>
    public static readonly DiagnosticDescriptor SetShapeWithoutKey = new(
        id: "ORM303",
        title: "Shape of a Set without its key",
        messageFormat: "Query '{0}' selects the Set '{1}' without {2}, of the key of '{3}'; select it, or declare the collection a Bag",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A member that cannot stand alone for the elements of a collection (034 FR-015).</summary>
    public static readonly DiagnosticDescriptor MemberThatCannotStandAlone = new(
        id: "ORM304",
        title: "Member that cannot stand for the elements",
        messageFormat: "Query '{0}' cannot take '{1}' for the elements of '{2}': {3}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A <c>List</c> with both <c>index:</c> and <c>order:</c> (034 FR-018).</summary>
    public static readonly DiagnosticDescriptor ListWithOrderAndIndex = new(
        id: "ORM310",
        title: "List with an index and an order",
        messageFormat: "'{0}' has both 'index:' and 'order:'; a List is ordered by one of them",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A member that cannot keep the position of the elements (034 FR-019).</summary>
    public static readonly DiagnosticDescriptor UnusableIndexMember = new(
        id: "ORM311",
        title: "Member that cannot keep the position",
        messageFormat: "'{0}' cannot keep its positions in '{1}': {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A <c>start:</c> that the member cannot hold, or without <c>index:</c> (034 FR-020).</summary>
    public static readonly DiagnosticDescriptor UnusableStart = new(
        id: "ORM312",
        title: "Invalid start of a list",
        messageFormat: "'{0}' cannot start at {1}: {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A position that an insert could not compute (034 FR-022).</summary>
    public static readonly DiagnosticDescriptor UncomputablePosition = new(
        id: "ORM313",
        title: "Position that no insert could compute",
        messageFormat: "An insert of '{0}' could not tell which '{1}' to write: {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary><c>on conflict</c> over a position that the insert leaves out (034 FR-024).</summary>
    public static readonly DiagnosticDescriptor ConflictOverNextPosition = new(
        id: "ORM314",
        title: "Conflict on a position left out",
        messageFormat: "Mutation '{0}' leaves out '{1}', which is then a position that no element of its owner has, so it cannot be a conflict target; assign it or name another key",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A type that a collection of values cannot hold (037 FR-003).</summary>
    public static readonly DiagnosticDescriptor UnusableCollectionValueType = new(
        id: "ORM330",
        title: "Type that a collection of values cannot hold",
        messageFormat: "'{0}' cannot be {1} of the collection '{2}'{3}; the types it takes are {4}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A scalar with constraints in a collection of values (037 FR-004).</summary>
    public static readonly DiagnosticDescriptor ConstrainedScalarInCollection = new(
        id: "ORM331",
        title: "Scalar with constraints in a collection of values",
        messageFormat: "'{0}' of the collection '{1}' has constraints, and the items of a collection take none; use its base type, or keep the values as entities of their own, with the constraints on their member",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>An annotation or a constraint that speaks of one value, over a collection of them (037 FR-005).</summary>
    public static readonly DiagnosticDescriptor ConstraintOfOneValue = new(
        id: "ORM332",
        title: "Annotation of one value over a collection",
        messageFormat: "{0} is about one value, and '{1}' is a collection of values",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>An optional element or collection of values (037 FR-006).</summary>
    public static readonly DiagnosticDescriptor MissingValueCollection = new(
        id: "ORM333",
        title: "Collection of values that may be missing",
        messageFormat: "'{0}' is a collection of values, and neither it nor its items may be missing; an empty collection is how it holds none; only a query leaves a list out, declared as 'ids: List<Int>? = null'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>What the options of a collection with a table say wrongly (048).</summary>
    public static readonly DiagnosticDescriptor InvalidCollectionTableOption = new(
        id: "ORM410",
        title: "Invalid option of a collection with a table",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A <c>Bag</c> with <c>table:</c> (048).</summary>
    public static readonly DiagnosticDescriptor BagWithTable = new(
        id: "ORM411",
        title: "Bag with a table",
        messageFormat: "'{0}' is a Bag, which holds equal values, so nothing tells the rows of its table apart; use a List, which has positions, or a Set",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>An entity as the element or the key of a collection with a table (048).</summary>
    public static readonly DiagnosticDescriptor EntityInCollectionTable = new(
        id: "ORM412",
        title: "Entity in a collection with a table",
        messageFormat: "'{0}' is an entity, and a collection with a table of its own holds values or a record; many-to-many is not there yet",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>What a <c>record</c> cannot declare (048).</summary>
    public static readonly DiagnosticDescriptor InvalidRecord = new(
        id: "ORM413",
        title: "Invalid record",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A <c>record</c> where none can be used (048).</summary>
    public static readonly DiagnosticDescriptor MisusedRecord = new(
        id: "ORM414",
        title: "Record outside a collection with a table",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>An owner of a collection with a table without a primary key (048).</summary>
    public static readonly DiagnosticDescriptor CollectionTableOwnerWithoutKey = new(
        id: "ORM415",
        title: "Collection with a table in an entity without a key",
        messageFormat: "'{0}' has a table of its own, whose rows are of one '{1}', which has no primary key",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>Two members of the table of a collection with one name (048).</summary>
    public static readonly DiagnosticDescriptor RepeatedCollectionTableMember = new(
        id: "ORM416",
        title: "Two members of a collection's table with one name",
        messageFormat: "The rows of '{0}', a collection of '{1}', would have two members named '{2}': the reference to the owner is named after it, beside the key, the position, the value or the members of the record. Rename the entity or the member of the record",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A member that goes between a column and a table of its own, which <c>create</c> does not write (048).</summary>
    public static readonly DiagnosticDescriptor CollectionMovesData = new(
        id: "ORM418",
        title: "Collection between a column and a table",
        messageFormat: "'{0}' goes between a column and a table of its own, which moves its values. Write it by hand, in a "
            + "migration of 'goodb migration create --empty': add the member under another name, copy the values with "
            + "'sql', drop the old member and rename the new one.",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary><c>struct</c>, which is called <c>record</c> (055).</summary>
    public static readonly DiagnosticDescriptor StructIsRecord = new(
        id: "ORM440",
        title: "'struct' is called 'record'",
        messageFormat: "'struct' is not a word of GoodbQL; write 'record'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A record where it cannot be (055).</summary>
    public static readonly DiagnosticDescriptor MisplacedRecord = new(
        id: "ORM441",
        title: "Record where it cannot be",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary><c>from … in</c> over something that is no parameter of a list of records (055).</summary>
    public static readonly DiagnosticDescriptor NoListOfRecords = new(
        id: "ORM442",
        title: "Rows from something that is no list of records",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>An insert from a list that cannot be (055).</summary>
    public static readonly DiagnosticDescriptor UnsupportedListInsert = new(
        id: "ORM443",
        title: "Insert from a list that cannot be",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A member that a record has not (055).</summary>
    public static readonly DiagnosticDescriptor UnknownRecordMember = new(
        id: "ORM444",
        title: "Unknown member of a record",
        messageFormat: "Record '{0}' has no member '{1}'{2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A member of an item that <c>else update</c> cannot read (055, 083).</summary>
    public static readonly DiagnosticDescriptor UnreadRowMember = new(
        id: "ORM445",
        title: "Member of an item that the conflict cannot read",
        messageFormat: "'{0}.{1}' is read by 'else update' only where the insert assigns it as it is to a column of its type, and a reference that shares members of the row is not",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>An item of a map where none is read, or read wrongly (047).</summary>
    public static readonly DiagnosticDescriptor InvalidItemRead = new(
        id: "ORM405",
        title: "Item of a map that cannot be read",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>What says that the values of a collection are read from an entity, written wrong (047 FR-012).</summary>
    public static readonly DiagnosticDescriptor InvalidReadOfValues = new(
        id: "ORM406",
        title: "Invalid 'from:' or 'value:' of a collection",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A <c>value:</c> that names no member that can be a value of the collection (047 FR-012).</summary>
    public static readonly DiagnosticDescriptor UnusableValueMember = new(
        id: "ORM407",
        title: "Unusable value member of a collection",
        messageFormat: "'value:' of the collection '{0}' cannot be '{1}': {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A write to a collection that only reads (047 FR-016).</summary>
    public static readonly DiagnosticDescriptor WriteOfReadValues = new(
        id: "ORM408",
        title: "Write to values that are read from an entity",
        messageFormat: "'{0}' is read from the entity '{1}', and is not written here; write to '{1}' instead",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A shape of a collection of values (047 FR-015).</summary>
    public static readonly DiagnosticDescriptor ShapeOfValues = new(
        id: "ORM409",
        title: "Shape of a collection of values",
        messageFormat: "'{0}' is a collection of values, which have no members; select it as '{0}', without a shape",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
}
