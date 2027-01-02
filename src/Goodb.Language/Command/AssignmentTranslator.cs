using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Query;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// Turns one assignment into the column it writes and the value it writes there, binding what the value needs through
/// the scope of its command. Any statement that writes a row uses it; the scope says whether there is a row
/// whose values it can read and change.
/// </summary>
internal sealed class AssignmentTranslator(
    CatalogEntity root,
    string alias,
    EntityCatalog entities,
    NamingConvention convention,
    UnitScope scope
)
{
    private readonly List<SharedPartClaim> _claims = [];
    private readonly WrittenReferenceParts _parts = new(alias, scope);

    /// <summary>What the keys that were assigned say of the shared members of the row (040).</summary>
    public IReadOnlyList<SharedPartClaim> Claims => _claims;

    /// <summary>
    /// Says which optional references the assignments translated so far leave half missing (#116). Asked once, after the last
    /// of a block.
    /// </summary>
    public void ReportHalfMissingReferences() => _parts.ReportHalfMissing();

    /// <summary>
    /// Returns the columns that the assignment writes, with their values: one, or those of a composite reference. Empty
    /// after reporting through the scope why there are none. Expects the target to be a member or a single reference of
    /// the entity.
    /// </summary>
    public IReadOnlyList<SqlAssignment> Translate(Assignment assignment)
    {
        // Only the update of a conflict asks this of a collection with a table.
        if (root.Model.PlaceOf(assignment.Column) == CollectionStorage.Table)
        {
            scope.Invalid(
                assignment.Location,
                $"'{assignment.Column}' has a table of its own, and is not written by 'else update'"
            );

            return [];
        }

        if (ReportsJsonKeyWrite(assignment))
        {
            return [];
        }

        if (assignment.IsPartAssignment)
        {
            return TranslatePart(assignment);
        }

        if (ReportsUnwritableReference(assignment))
        {
            return [];
        }

        if (ReportsMissingWhereNoneIsTaken(assignment))
        {
            return [];
        }

        if (assignment.Value.Kind == CommandValueKind.Null)
        {
            return Missing(assignment);
        }

        if (ReportsFallbackOfReference(assignment))
        {
            return [];
        }

        var reference = root.Model.References.FirstOrDefault(x =>
            x.Kind == ReferenceKind.Ref && x.Name == assignment.Column
        );

        if (reference is not null)
        {
            return Keys(assignment, reference);
        }

        RequireHeld(assignment);

        return One(assignment) is { } written ? [written] : [];
    }

    // Translates a dotted own-part assignment such as `b.room.code = code` (086).
    private IReadOnlyList<SqlAssignment> TranslatePart(Assignment assignment)
    {
        var reference = root.Model.References.FirstOrDefault(x =>
            x.Kind == ReferenceKind.Ref && x.Name == assignment.Column
        );

        if (reference is null)
        {
            return [];
        }

        var resolved = ReferenceAssignmentShape.ResolvePart(
            root,
            reference,
            assignment.PartPath,
            entities,
            convention,
            alias
        );

        if (resolved.OwnColumn is not { } column)
        {
            return [];
        }

        if (ReportsMissingWhereNoneIsTaken(assignment))
        {
            return [];
        }

        if (assignment.Value.Kind == CommandValueKind.Null)
        {
            _parts.AddMissing(assignment);

            return [new SqlAssignment(column.Column, new ComputedValue(new NullExpr()))];
        }

        var keyType = GoodbType.From(column.DslType);

        var target = new Target(
            column.Column,
            keyType.Name,
            new StoredType(keyType, column.ColumnType),
            CastType: null,
            !reference.IsRequired,
            IsReference: false
        )
        {
            Limit = DecimalLimit.Of(
                $"{root.Model.Name}.{assignment.WrittenTarget}",
                column.Stored,
                size: null
            ),
        };

        if (
            !assignment.IsCopied
            && IsWrittenWhole(assignment)
            && AssignedPartMember(reference, column) is { } member
        )
        {
            var value = assignment.Value.Tree ?? Tree(assignment);

            scope.RequireListed(member, value);
            scope.RequireFitting(member, value);
        }

        return OneOf(assignment, target) is { } written ? [written] : [];
    }

    private PropertyModel? AssignedPartMember(ReferenceModel reference, ReferenceColumn column)
    {
        if (entities.Target(root, reference) is not { } current)
        {
            return null;
        }

        for (var i = 0; i < column.Path.Count - 1; i++)
        {
            var nextRef = EntityColumns
                .ToOne(current.Model)
                .FirstOrDefault(x => x.Name == column.Path[i]);

            if (nextRef is null || entities.Target(current, nextRef) is not { } next)
            {
                return null;
            }

            current = next;
        }

        var leafName = column.Path.Count > 0 ? column.Path[column.Path.Count - 1] : null;

        return leafName is not null
            ? current.Model.Properties.FirstOrDefault(x => x.Name == leafName)
            : current.Model.Properties.FirstOrDefault(x =>
                EntityColumns.ValueColumn(x, convention) == column.Referenced
            );
    }

    // What is written whole is one of the listed values and fits the size; what '+=' computes from the stored one is for
    // the database. A copied assignment (083 'same') was already checked where it was written.
    private void RequireHeld(Assignment assignment)
    {
        if (
            !assignment.IsCopied
            && IsWrittenWhole(assignment)
            && AssignedMember(assignment.Column) is { } member
        )
        {
            var value = assignment.Value.Tree ?? Tree(assignment);

            scope.RequireListed(member, value);
            scope.RequireFitting(member, value);
        }
    }

    private static bool IsWrittenWhole(Assignment assignment) =>
        assignment.Operator == AssignmentOperator.Replace
        && assignment.Key is null
        && assignment.Value.Kind
            is CommandValueKind.StringLiteral
                or CommandValueKind.NumberLiteral
                or CommandValueKind.Computed;

    // 'row.reference ?? value' is no value in the language, and a key of several columns falls back whole or not at all:
    // one COALESCE for each column would mix two keys (078).
    private bool ReportsFallbackOfReference(Assignment assignment)
    {
        if (
            !assignment.IsCoalescing
            || !root.Model.References.Any(x =>
                x.Kind == ReferenceKind.Ref && x.Name == assignment.Column
            )
        )
        {
            return false;
        }

        scope.Invalid(
            assignment.Location,
            $"'{assignment.Column}' is a reference, and takes no '??='; replace it with '='"
        );

        return true;
    }

    // Writing a key inside a Json or JsonText document is not supported in this version (089).
    private bool ReportsJsonKeyWrite(Assignment assignment)
    {
        if (assignment.Key is not { } key)
        {
            return false;
        }

        var property = root.Model.Properties.FirstOrDefault(x => x.Name == assignment.Column);

        if (property is null || !GoodbType.From(property.DslType).IsJson)
        {
            return false;
        }

        scope.Report(
            DiagnosticDescriptors.JsonValueWriteNotSupported,
            key.Location,
            assignment.Column
        );

        return true;
    }

    private bool ReportsUnwritableReference(Assignment assignment)
    {
        if (
            ReferenceAssignmentShape.UnwritableWholeProblem(
                root,
                entities,
                convention,
                assignment,
                alias
            )
            is not { } problem
        )
        {
            return false;
        }

        scope.Report(
            DiagnosticDescriptors.InvalidReferencePartAssignment,
            assignment.ColumnLocation ?? assignment.Location,
            problem
        );

        return true;
    }

    // 'null' is assigned with '=' alone, and neither it nor a parameter that may be missing is taken by what a row
    // cannot be without (052). A key of an item is refused where the collection is written.
    private bool ReportsMissingWhereNoneIsTaken(Assignment assignment)
    {
        if (assignment.IsCoalescing && assignment.Value.Kind == CommandValueKind.Null)
        {
            scope.Invalid(
                assignment.Value.Location,
                "'??=' takes no 'null': a missing value would stay missing"
            );

            return true;
        }

        var isNull =
            assignment.Value.Kind == CommandValueKind.Null
            || assignment.Value.Tree?.YieldsNull == true;

        if (assignment.Key is not null || assignment.Operator != AssignmentOperator.Replace)
        {
            if (isNull)
            {
                scope.Invalid(
                    assignment.Value.Location,
                    assignment.Key is null
                        ? "'null' is only assigned with '='"
                        : "an item of a collection takes no 'null'"
                );
            }

            return isNull;
        }

        var missing =
            isNull ? "'null' is a missing value"
            : MayBeMissing(assignment.Value) && !scope.IsShownAnywhere(assignment.Value.Text)
                ? $"'{assignment.Value.Text}' may be missing"
            : null;

        if (missing is null || !root.Model.Requires(assignment.Column))
        {
            return false;
        }

        var advice = root.Model.Properties.Any(x =>
            x.Name == assignment.Column && x.IsValueCollection
        )
            ? "; an empty collection is how it holds none"
            : string.Empty;

        scope.Invalid(
            assignment.Value.Location,
            $"'{assignment.Column}' is required, and {missing}{advice}"
        );

        return true;
    }

    private bool MayBeMissing(CommandValue value) =>
        value.Kind == CommandValueKind.Parameter && scope.Unit.MayBeMissing(value.Text);

    // Of a value that is bound as it is: a literal, a parameter or a binding.
    private bool IsNeverMissing(CommandValue value) =>
        !MayBeMissing(value)
        && (
            value.Kind != CommandValueKind.WithRef
            || (
                scope.Unit.Bindings.TryGetValue(value.Text, out var binding)
                && binding is { IsNullable: false }
            )
        );

    // NULL in every column of its own. A shared member of a reference is a member of the row, and stays (040).
    private IReadOnlyList<SqlAssignment> Missing(Assignment assignment)
    {
        var columns = OwnColumns(assignment.Column);

        return [.. columns.Select(x => new SqlAssignment(x, new ComputedValue(new NullExpr())))];
    }

    private IEnumerable<string> OwnColumns(string name)
    {
        var reference = root.Model.References.FirstOrDefault(x =>
            x.Kind == ReferenceKind.Ref && x.Name == name
        );

        return reference is null
            ? TargetOf(name) is { } found
                ? [found.Column]
                : []
            : entities.ColumnsOf(root, reference, convention).Own().Select(x => x.Column);
    }

    // Every to-one reference takes a typed key: of a parameter, of a binding, or of another reference/record (040, 086).
    private IReadOnlyList<SqlAssignment> Keys(Assignment assignment, ReferenceModel reference)
    {
        if (assignment.Key is not null || assignment.Operator != AssignmentOperator.Replace)
        {
            scope.Invalid(
                assignment.Location,
                $"'{assignment.Column}' is a reference; it can only be replaced, with '='"
            );

            return [];
        }

        if (entities.ReferenceKeyOf(root, reference, convention) is not { } resolved)
        {
            return [];
        }

        // The columns that it shares are assigned by their own members.
        var all = resolved.Columns;
        var columns = all.Own();

        if (columns.Count == 0)
        {
            return [];
        }

        var shared = all.Where(x => x.IsShared).ToList();

        var keyPart = KeyPartOf(assignment.Value);

        if (keyPart is null)
        {
            return Copied(assignment, reference, resolved, columns, shared);
        }

        var boundByColumn = resolved.BoundParts.ToDictionary(
            x => x.Column.Column,
            x => x.Part,
            System.StringComparer.Ordinal
        );

        ClaimHeld(reference, columns, shared, boundByColumn, keyPart);

        return Bound(reference, columns, boundByColumn, keyPart);
    }

    // The input that binds one property of the key a parameter or a binding holds; null for any other value.
    private System.Func<ReferenceKeyPart, SqlInput>? KeyPartOf(CommandValue value) =>
        value.Kind switch
        {
            CommandValueKind.Parameter => part =>
                scope.Unit.InputOfParameter(value.Text, readsValue: false, part),
            CommandValueKind.WithRef => part => scope.Unit.InputOfBinding(value.Text, part),
            _ => null,
        };

    // A shared column carried by the assigned key type (e.g. TenantId in RoomByTenantIdAndCode) is checked against the
    // owner's shared member (SharedPartMismatchException). A shared part beside a collapsed primary key is not in the
    // key struct and is enforced by the foreign key (040, 086).
    private void ClaimHeld(
        ReferenceModel reference,
        IReadOnlyList<ReferenceColumn> columns,
        IReadOnlyList<ReferenceColumn> shared,
        Dictionary<string, KeyProperty> boundByColumn,
        System.Func<ReferenceKeyPart, SqlInput> keyPart
    )
    {
        foreach (var column in shared)
        {
            if (boundByColumn.TryGetValue(column.Column, out var part))
            {
                var input = keyPart(new ReferenceKeyPart(part.Name) { CSharp = part.CSharp });

                Claim(
                    reference,
                    column,
                    columns,
                    input,
                    copied: null,
                    mayBeMissing: input
                        is ParameterInput { MayBeMissing: true }
                            or BindingInput { MayBeMissing: true }
                );
            }
        }
    }

    private void Claim(
        ReferenceModel reference,
        ReferenceColumn shared,
        IReadOnlyList<ReferenceColumn> own,
        SqlInput? input,
        SqlExpr? copied,
        bool mayBeMissing
    ) =>
        _claims.Add(
            new SharedPartClaim(
                new SharedMemberName(
                    root.Module + "." + root.Model.Name,
                    reference.Name,
                    shared.Holder!
                ),
                shared.Column,
                shared.Stored,
                own[0].Column
            )
            {
                Input = input,
                Copied = copied,
                MayBeMissing = mayBeMissing,
            }
        );

    private IReadOnlyList<SqlAssignment> Bound(
        ReferenceModel reference,
        IReadOnlyList<ReferenceColumn> columns,
        Dictionary<string, KeyProperty> boundByColumn,
        System.Func<ReferenceKeyPart, SqlInput> input
    ) =>
        [
            .. columns.Select(x =>
            {
                var part = boundByColumn[x.Column];

                return new SqlAssignment(
                    x.Column,
                    new ParamValue(
                        scope.Add(
                            Limited(
                                input(new ReferenceKeyPart(part.Name) { CSharp = part.CSharp }),
                                LimitOf(reference, x)
                            ),
                            GoodbType.From(x.DslType)
                        ),
                        null
                    )
                    {
                        Cast = ColumnCast.Of(x.Stored),
                    }
                );
            }),
        ];

    // SQLite has the foreign key, which holds a part to a key that is there.
    private DecimalLimit? LimitOf(ReferenceModel reference, ReferenceColumn column) =>
        DecimalLimit.Of(
            $"{root.Model.Name}.{reference.Name}.{column.KeyProperty}",
            column.Stored,
            size: null
        );

    private IReadOnlyList<SqlAssignment> Copied(
        Assignment assignment,
        ReferenceModel reference,
        ResolvedCatalogReferenceKey resolved,
        IReadOnlyList<ReferenceColumn> columns,
        IReadOnlyList<ReferenceColumn> shared
    )
    {
        if (assignment.Value.Tree?.Unwrapped is not { } value || !scope.IsKey(value))
        {
            if (assignment.Value.Tree?.Unwrapped is { } nonKey)
            {
                var before = scope.Errors;
                _ = new PredicateTranslator(scope).Read(nonKey);

                if (scope.Errors > before)
                {
                    return [];
                }
            }

            var partHint = ReferenceAssignmentShape.FirstOwnPartHint(root, reference, entities);

            var advice = scope.HasParameters
                ? $"pass a key or assign by parts as '{alias}.{reference.Name}.{partHint} {assignment.AdvisedOperator} …'"
                : $"assign by parts as '{alias}.{reference.Name}.{partHint} {assignment.AdvisedOperator} …'";

            scope.Report(
                DiagnosticDescriptors.IncompatibleKeyTypes,
                assignment.Value.Location,
                $"'{assignment.Column}' expects a key of type '{resolved.KeyType.Name}'; {advice}"
            );

            return [];
        }

        if (!scope.ReadsRow && !CanBeInserted(assignment))
        {
            return [];
        }

        var joinsBefore = scope.Joins.Count;
        var operand = new PredicateTranslator(scope).ReadWhole(value);

        if (operand is null)
        {
            return [];
        }

        if (scope.Joins.Count > joinsBefore)
        {
            scope.Invalid(
                assignment.Location,
                "a computed value reads members of the row being changed, not through a reference"
            );

            return [];
        }

        if (operand.Key is not { } key || key.Identity != resolved.Identity)
        {
            var actual = operand.Key?.KeyType.Name ?? operand.TypeName;

            scope.Report(
                DiagnosticDescriptors.IncompatibleKeyTypes,
                assignment.Value.Location,
                $"Cannot assign key of type '{actual}' to '{assignment.Column}' (expects '{resolved.KeyType.Name}')"
            );

            return [];
        }

        if (operand.CanBeNull && reference.IsRequired)
        {
            scope.Invalid(
                assignment.Location,
                $"'{assignment.Column}' is required and this value can be null"
            );

            return [];
        }

        // A key copied from another reference carries any shared column that reference holds (including one beside a
        // collapsed primary key), which is compared with the target's shared member before writing (040, 086).
        foreach (var column in shared)
        {
            if (key.CarriedPart(column.Referenced) is { } part)
            {
                Claim(
                    reference,
                    column,
                    columns,
                    input: null,
                    part.Sql,
                    operand.IsWrittenAsOptional
                );
            }
        }

        return
        [
            .. columns.Select(x => new SqlAssignment(
                x.Column,
                new ComputedValue(scope.Limited(key.Part(x.Referenced)!.Sql, LimitOf(reference, x)))
                {
                    Cast = ColumnCast.Of(x.Stored),
                }
            )),
        ];
    }

    private SqlAssignment? One(Assignment assignment) =>
        TargetOf(assignment.Column) is { } target ? OneOf(assignment, target) : null;

    private SqlAssignment? OneOf(Assignment assignment, Target target)
    {
        if (ValueCollectionType.Of(target.Type.Name) is { } collection)
        {
            return new CollectionAssignmentTranslator(
                scope,
                alias,
                assignment,
                target.Column,
                collection
            ).Translate();
        }

        if (assignment.Key is { } key)
        {
            scope.Invalid(
                key.Location,
                $"'{assignment.Column}' is not a Map; only a Map is written by key"
            );

            return null;
        }

        if (ReportsNameTakenForMember(assignment, target))
        {
            return null;
        }

        if (
            assignment.Value.Kind == CommandValueKind.Computed
            || assignment.Operator != AssignmentOperator.Replace
        )
        {
            return Computed(assignment, target);
        }

        if (assignment.IsPartAssignment && IsNeverMissing(assignment.Value))
        {
            _parts.AddPresent(assignment);
        }

        return new SqlAssignment(target.Column, Bound(assignment.Value, target));
    }

    // 'p.total = total + amount' would silently take a parameter or a binding named as the member for it.
    private bool ReportsNameTakenForMember(Assignment assignment, Target target)
    {
        if (assignment.IsPartAssignment || CalculationOf(assignment) is not { } calculation)
        {
            return false;
        }

        var nodes = calculation.DescendantsAndSelf().ToList();
        var taken = nodes.FirstOrDefault(x => IsNamed(x, assignment.Column));

        var readsMember = nodes
            .OfType<NameExpression>()
            .Any(x => x.ReadsMemberOf(alias) && x.Segments[1].Text == assignment.Column);

        if (taken is null || readsMember)
        {
            return false;
        }

        var kind = taken is ParameterExpression ? "parameter" : "binding";
        var rename = $"give the {kind} another name";

        // Neither an insert nor a reference has a stored value to read.
        var advice =
            scope.ReadsRow && !target.IsReference
                ? $"write '{alias}.{assignment.Column}' for the member, or {rename}"
                : rename;

        scope.Report(
            DiagnosticDescriptors.NameTakenForMember,
            taken.Location,
            assignment.Column,
            kind,
            advice
        );

        return true;
    }

    // A value written with '=' that is more than a name alone, which is stored as it is.
    private static Expression? CalculationOf(Assignment assignment) =>
        assignment.Operator == AssignmentOperator.Replace
        && assignment.Value.Tree?.Unwrapped
            is { } value
                and not (ParameterExpression or NameExpression { Segments.Count: 1 })
            ? value
            : null;

    private bool IsNamed(Expression expression, string name) =>
        expression switch
        {
            ParameterExpression x => x.Name == name,
            NameExpression x => x.Segments[0].Text == name && scope.Unit.Bindings.ContainsKey(name),
            _ => false,
        };

    private Target? TargetOf(string name)
    {
        var property = root.Model.Properties.FirstOrDefault(x => x.Name == name);

        if (property is null)
        {
            return null;
        }

        return new Target(
            EntityColumns.ValueColumn(property, convention),
            property.TypeName,
            property.Stored,
            property.Stored.Value,
            property.IsNullable,
            IsReference: false
        )
        {
            Limit = DecimalLimit.Of($"{root.Model.Name}.{name}", property.Stored, property.Size),
        };
    }

    // A parameter, a literal or a binding is bound as a positional parameter, as the type of the member.
    private ParamValue Bound(CommandValue value, Target target) =>
        new(
            scope.Add(Limited(Input(value, target.Type), target.Limit), target.Type),
            target.CastType
        )
        {
            Cast = ColumnCast.Of(target.Stored),
        };

    private SqlInput Input(CommandValue value, GoodbType type) =>
        value.Kind switch
        {
            CommandValueKind.Parameter => scope.Unit.InputOfParameter(
                value.Text,
                readsValue: false
            ),
            CommandValueKind.WithRef => scope.Unit.InputOfBinding(value.Text),
            // The validator has refused a literal that is not of the type.
            _ => ConstantInput.Assigned(value.Text, type),
        };

    private SqlAssignment? Computed(Assignment assignment, Target target)
    {
        if (!scope.ReadsRow && !CanBeInserted(assignment))
        {
            return null;
        }

        var joinsBefore = scope.Joins.Count;
        var operand = Value(assignment, target);

        if (operand is null)
        {
            return null;
        }

        if (scope.Joins.Count > joinsBefore)
        {
            scope.Invalid(
                assignment.Location,
                "a computed value reads members of the row being changed, not through a reference"
            );

            return null;
        }

        if (ReportsWrittenNull(assignment, operand))
        {
            return null;
        }

        if (operand.CanBeNull && !target.IsNullable)
        {
            scope.Invalid(
                assignment.Location,
                $"'{assignment.Column}' is required and this value can be null"
            );

            return null;
        }

        if (assignment.IsPartAssignment && !operand.IsWrittenAsOptional)
        {
            _parts.AddPresent(assignment);
        }

        var assigned =
            assignment.Operator == AssignmentOperator.Replace
                ? operand with
                {
                    Sql = scope.Limited(operand.Sql, target.Limit),
                }
                : operand;

        var stored = new ComputedValue(Stored(assigned, target))
        {
            Cast = ColumnCast.Of(target.Stored),
        };

        return new SqlAssignment(target.Column, stored);
    }

    // A 'null' under an operator, or in the body of a function (113). One that the tree shows was told before.
    private bool ReportsWrittenNull(Assignment assignment, Operand value)
    {
        if (!value.Absence.IsWritten || assignment.Value.Tree?.YieldsNull == true)
        {
            return false;
        }

        if (assignment.IsMatchedBy)
        {
            scope.Report(
                DiagnosticDescriptors.InvalidMatchedByOrElse,
                assignment.Value.Location,
                scope.Unit.Name,
                ConflictClause.MissingKeyValue(assignment.WrittenTarget)
            );

            return true;
        }

        if (assignment.Operator == AssignmentOperator.Replace)
        {
            return false;
        }

        scope.Invalid(
            assignment.Value.Location,
            "this value may be 'null', which is only assigned with '='; '??' gives it a value"
        );

        return true;
    }

    private bool CanBeInserted(Assignment assignment)
    {
        var readsTheRow = assignment
            .Value.Tree?.DescendantsAndSelf()
            .OfType<NameExpression>()
            .Any(x => x.ReadsMemberOf(alias));

        if (assignment.Operator == AssignmentOperator.Replace && readsTheRow != true)
        {
            return true;
        }

        scope.Invalid(
            assignment.Location,
            assignment.IsCoalescing
                ? "an insert has no row to read, so it takes no '??='"
                : "an insert has no row to read, so it takes neither its members nor '+=' and '-='"
        );

        return false;
    }

    private Operand? Value(Assignment assignment, Target target)
    {
        var translator = new PredicateTranslator(scope);

        // Only a computed value is replaced here; a simple one is bound as it is.
        if (assignment.Operator == AssignmentOperator.Replace)
        {
            var computed = translator.Assigned(assignment.Value.Tree!, target.Type);

            return Converted(computed, assignment, target);
        }

        if (target.IsReference)
        {
            scope.Invalid(
                assignment.Location,
                $"'{assignment.Column}' is a reference; it can only be replaced, with '='"
            );

            return null;
        }

        if (LanguageFunctions.IsClock(assignment.Value.Tree))
        {
            scope.Invalid(
                assignment.Location,
                $"'{MemberDefault.Clock}' is not a value to add; it is only assigned with '='"
            );

            return null;
        }

        var member = new NameExpression(
            new EquatableArray<NameSegment>([
                new NameSegment(alias, assignment.Location),
                new NameSegment(assignment.Column, assignment.Location),
            ]),
            assignment.Location
        );

        return translator.Compound(
            member,
            assignment.Operator == AssignmentOperator.Add
                ? ArithmeticOperator.Add
                : ArithmeticOperator.Subtract,
            assignment.Value.Tree ?? Tree(assignment),
            assignment.Location
        );
    }

    // The member that holds what is assigned: of the row, or the key that a reference of one column holds.
    private PropertyModel? AssignedMember(string name)
    {
        if (root.Model.Properties.FirstOrDefault(x => x.Name == name) is { } property)
        {
            return property;
        }

        var reference = root.Model.References.FirstOrDefault(x =>
            x.Kind == ReferenceKind.Ref && x.Name == name
        );

        if (reference is null || entities.Target(root, reference) is not { } target)
        {
            return null;
        }

        if (reference.HasExplicitKey)
        {
            var own = entities.ColumnsOf(root, reference, convention).Own();

            return own.Count == 1 && own[0].Path.Count == 1
                ? target.Model.Properties.FirstOrDefault(x => x.Name == own[0].Path[0])
                : null;
        }

        return EntityColumns.SingleKey(target.Model);
    }

    private Operand? Converted(Operand? value, Assignment assignment, Target target)
    {
        if (value is null)
        {
            return null;
        }

        // What a call alone converts to is more than what C# converts its result to.
        if (
            LanguageFunctions.IsClock(assignment.Value.Tree)
            && LanguageFunctions.Now.ConvertsWhenAssignedTo(target.Type)
        )
        {
            return value;
        }

        var targetName = new Operand(value.Sql, target.Type) { Input = assignment.Column };

        if (value.Type.MixesInstantWith(target.Type))
        {
            scope.Mixed(value, targetName, assignment.Location);
            return null;
        }

        if (!value.Type.ConvertsTo(target.Type))
        {
            scope.Invalid(
                assignment.Location,
                $"'{assignment.Column}' is a {target.TypeName} and this value is a {value.TypeName}, which C# does not convert without a cast"
            );

            return null;
        }

        return value;
    }

    // A value of C# is refused what the column would round; what is computed is the database's to round.
    private static SqlInput Limited(SqlInput input, DecimalLimit? limit) =>
        input is LimitableInput value && limit is not null ? value with { Limit = limit } : input;

    // Only '+=' and '-=' give a Byte member a number of a wider type, which the column of a database may then hold.
    private static SqlExpr Stored(Operand operand, Target target)
    {
        var value = PredicateTranslator.Output(operand);

        return target.Type == GoodbType.Byte && operand.Type != GoodbType.Byte
            ? new ByteRangeExpr(value)
            : value;
    }

    // The simple values of '+=' and '-=' as the expression they were written as.
    private static Expression Tree(Assignment assignment)
    {
        var value = assignment.Value;
        var location = value.Location ?? assignment.Location;

        return value.Kind switch
        {
            CommandValueKind.Parameter => new ParameterExpression(value.Text, location),
            CommandValueKind.WithRef => new NameExpression(
                new EquatableArray<NameSegment>([new NameSegment(value.Text, location)]),
                location
            ),
            CommandValueKind.StringLiteral => new LiteralExpression(
                LiteralKind.Text,
                value.Text,
                location
            ),
            CommandValueKind.NumberLiteral => new LiteralExpression(
                LiteralKind.Number,
                value.Text,
                location
            ),
            _ => throw new System.NotSupportedException($"'{value.Text}' is not a value to add"),
        };
    }

    /// <summary>The column an assignment writes, and what its values have to be.</summary>
    /// <param name="Column">The database name.</param>
    /// <param name="TypeName">The type as a message names it.</param>
    /// <param name="Stored">What it is kept as.</param>
    /// <param name="CastType">The type a bound parameter is cast to; a reference's key never needs one.</param>
    /// <param name="IsNullable">Whether it takes NULL.</param>
    /// <param name="IsReference">Whether it holds the key of a reference.</param>
    private sealed record Target(
        string Column,
        string TypeName,
        StoredType Stored,
        GoodbType? CastType,
        bool IsNullable,
        bool IsReference
    )
    {
        public GoodbType Type => Stored.Value;

        /// <summary>The digits after the point that its column holds (079).</summary>
        public DecimalLimit? Limit { get; init; }
    }
}
