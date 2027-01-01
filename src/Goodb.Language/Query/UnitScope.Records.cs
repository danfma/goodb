using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Records;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>What a mutation reads of a <c>record</c>: of a parameter, or of the item of a row (055).</summary>
internal sealed partial class UnitScope
{
    // The parameter of each column of the rows, in the order of the columns.
    private readonly List<int> _rowBinds = [];

    /// <summary>The lists that the insert takes its rows from, as far as its values were read; null without any.</summary>
    public InsertedRows? InsertedRows =>
        _rowBinds.Count == 0 ? null : new InsertedRows(new EquatableArray<int>([.. _rowBinds]));

    /// <summary>
    /// In the <c>update</c> of a conflict of an insert from a list, the column that the insert proposes with each member
    /// of the item that it assigns as it is, by the path of the value in C#; null everywhere else.
    /// </summary>
    public IReadOnlyDictionary<string, ColumnExpr>? Proposed { get; set; }

    /// <summary>The path in C# of the value that a column of the rows holds.</summary>
    public string PathOfRowColumn(int column) => PathOf(_rowBinds[column]);

    private string PathOf(int bind) => ((RowColumnInput)_binds[bind - 1].Input).Member;

    /// <summary>
    /// The <paramref name="value"/> that a column of <paramref name="limit"/> is assigned, refusing of every value of C#
    /// that may be the one stored what the column would round (079): a branch of '? :' and a side of '??' too, whichever
    /// the database takes. What is computed of one is the database's to round.
    /// </summary>
    public SqlExpr Limited(SqlExpr value, DecimalLimit? limit)
    {
        if (limit is null)
        {
            return value;
        }

        switch (value)
        {
            case GroupExpr group:
                return group with { Inner = Limited(group.Inner, limit) };
            // A choice in a query is fitted there (112); what is computed in it stays the database's.
            case FitExpr fit:
                return fit with { Operand = Limited(fit.Operand, limit) };
            case CoalesceExpr coalesce:
                return coalesce with
                {
                    Value = Limited(coalesce.Value, limit),
                    Fallback = Limited(coalesce.Fallback, limit),
                };
            case CaseExpr choice:
                return choice with
                {
                    Then = Limited(choice.Then, limit),
                    Otherwise = Limited(choice.Otherwise, limit),
                };
            case ParamExpr parameter:
                return parameter with { Index = LimitedParameter(parameter.Index, limit) };
            case ScalarExpr scalar:
                return scalar with { Block = LimitedItem(scalar.Block, 0, limit) };
            case AggregateExpr { Function: AggregateFunction.Min or AggregateFunction.Max } extreme:
                return extreme with { Value = Limited(extreme.Value!, limit) };
            case GuardedExpr guarded:
                return guarded with { Value = Limited(guarded.Value, limit) };
            case RowValueExpr row:
                LimitRows(row.Column, limit);

                return value;
            case ColumnExpr column when ProposedPath(column) is { } path:
                LimitRows(_rowBinds.FindIndex(x => PathOf(x) == path), limit);

                return value;
            case ColumnExpr column:
                LimitColumn(column, limit);

                return value;
            default:
                return value;
        }
    }

    // One that another column has a limit for is bound again, with that of this one.
    private int LimitedParameter(int index, DecimalLimit limit)
    {
        var bind = _binds[index - 1];

        if (bind is not { IsList: false, Type.Name: "Decimal", Input: LimitableInput value })
        {
            return index;
        }

        var limited = value with { Limit = limit };

        if (value.Limit is not null && value.Limit != limit)
        {
            return Number(limited, bind.Type, isList: false);
        }

        _binds[index - 1] = bind with { Input = limited };

        return index;
    }

    private void LimitRows(int column, DecimalLimit limit)
    {
        var index = _rowBinds[column] - 1;
        var bind = _binds[index];
        var input = (RowColumnInput)bind.Input;

        if (bind.Type.Name == "Decimal" && !input.Limits.Contains(limit))
        {
            _binds[index] = bind with
            {
                Input = input with { Limits = new([.. input.Limits, limit]) },
            };
        }
    }

    private string? ProposedPath(ColumnExpr column) =>
        Proposed?.FirstOrDefault(x => x.Value == column).Key;

    /// <summary>
    /// The number of the parameter that an expression is, with nothing computed from it: for a member of the item of a
    /// row, that of its list. Null for every other expression.
    /// </summary>
    public int? ParameterOf(SqlExpr expression) =>
        expression switch
        {
            ParamExpr x => x.Index,
            RowValueExpr x => _rowBinds[x.Column],
            _ => null,
        };

    /// <summary>
    /// The number of the parameter that a SQL value binds directly, or null when it is computed or known only by the
    /// database.
    /// </summary>
    public int? ParameterOf(SqlValue value) =>
        value switch
        {
            ParamValue x => x.Index,
            ComputedValue x => ParameterOf(x.Expr),
            _ => null,
        };

    // The record that a name holds: the item of the row, or a parameter. Null for every other name.
    private RecordSource? RecordNamed(string name)
    {
        var isRow = unit.Rows is { } rows && rows.Variable == name;
        var parameter = isRow ? unit.Rows!.Parameter : name;

        var declared = unit.Parameters.FirstOrDefault(x =>
            x.Name == parameter && x.Record is not null
        );

        return
            declared is not null
            && unit.Entities.Record(declared.Record!, unit.Module) is { } record
            ? new RecordSource(name, declared, record.Model, isRow)
            : null;
    }

    // 'row.member' or 'record.member', or null after reporting why it is not read.
    private Operand? MemberOfRecord(RecordSource source, NameExpression name)
    {
        var declared = source.Parameter;

        if (name.Segments.Count == 1)
        {
            return RefuseRecord(
                name.Location,
                $"'{source.Name}' is a record, which is no value; write one of its members"
            );
        }

        if (!unit.TakesRecords)
        {
            return RefuseRecord(
                name.Location,
                $"'{source.Name}' is a record; a query reads no member of one"
            );
        }

        if (!source.IsRow && (declared.IsList || declared.RecordCollection is not null))
        {
            return RefuseRecord(
                name.Location,
                $"'{source.Name}' holds records, not one; write 'from item in {source.Name}' to insert them"
            );
        }

        // The item of a row is there, and so has a record to be that a member is read of.
        if (!source.IsRow && declared.MayBeMissing)
        {
            return RefuseRecord(
                name.Location,
                $"'{source.Name}' may be missing, and no member of it is read; declare it '{source.Record.Name}'"
            );
        }

        // A parameter is told by the parser; the item of a row is declared by the insert.
        if (source.IsRow)
        {
            var row = name.Segments[0];
            unit.Names?.Add(row.Location, row.Text, NameKind.RowAlias, unit.Rows!.VariableLocation);
        }

        var written = name.Segments[1];
        var members = source.Record.InOrder().ToList();

        if (members.FirstOrDefault(x => x.Name == written.Text) is not { } member)
        {
            var suggestion = ClosestName.To(written.Text, members.Select(x => (x.Name, x.Name)))
                is { } closest
                ? $"; did you mean '{closest}'?"
                : string.Empty;

            Report(
                DiagnosticDescriptors.UnknownRecordMember,
                written.Location,
                source.Record.Name,
                written.Text,
                suggestion
            );

            return null;
        }

        unit.Names?.Add(written.Location, written.Text, NameKind.Member, member.Location);

        if (name.Segments.Count > 2)
        {
            return RefuseRecord(
                name.Location,
                $"'{source.Name}.{member.Name}' is read whole; a member of a record has no members here"
            );
        }

        var read = source with { Read = written };

        return member.Value is { } value
            ? ValueOfRecord(read, value)
            : KeyOfRecord(read, member.Reference!);
    }

    private Operand? ValueOfRecord(RecordSource source, PropertyModel member)
    {
        var path = Naming.ToPascalCase(member.Name);

        return RecordValue(
            source,
            path,
            member.Stored,
            ConvertedValue.Of(member.CSharp, member.IsNullable),
            member.IsNullable,
            member
        );
    }

    // The parts of the key that the member holds, each bound by itself.
    private Operand? KeyOfRecord(RecordSource source, ReferenceModel reference)
    {
        // The module that the reference was linked to, or that of the record when nothing linked it.
        var module = reference.TargetModule ?? source.Record.Module;

        if (unit.Entities.Find(reference.TargetEntity, module) is not { } target)
        {
            return null;
        }

        var keyType = unit.Entities.KeyTypeOf(target, reference.KeyParts, unit.Convention, out _);

        if (keyType is null || keyType.Parts.Count == 0)
        {
            return null;
        }

        var held = Naming.ToPascalCase(reference.Name) + (reference.IsRequired ? "." : "?.");
        var parts = new List<Operand>(keyType.Parts.Count);

        foreach (var part in keyType.Parts)
        {
            var operand = RecordValue(
                source,
                held + part.Name,
                part.Stored,
                ConvertedValue.Of(part.CSharp, !reference.IsRequired),
                !reference.IsRequired,
                member: null
            );

            if (operand is null)
            {
                return null;
            }

            parts.Add(operand);
        }

        return new Operand(parts[0].Sql, GoodbType.From(target.Model.Name))
        {
            Absence = AbsenceOfMember(source, !reference.IsRequired),
            Key = new CompositeValue(
                target,
                keyType,
                parts,
                [.. keyType.Parts.Select(x => x.Column)]
            ),
        };
    }

    private Operand? RecordValue(
        RecordSource source,
        string path,
        StoredType stored,
        ConvertedValue? converted,
        bool mayBeNull,
        PropertyModel? member
    )
    {
        var type = stored.Value;

        if (!source.IsRow)
        {
            var input = new ParameterInput(
                source.Parameter.Name,
                ReadsValue: false,
                converted,
                new ReferenceKeyPart(path) { CSharp = converted?.Type }
            );

            return Bind(input, type) with
            {
                Scalar = member?.Scalar,
                Absence = AbsenceOfMember(source, mayBeNull),
            };
        }

        var column = ProposedOrColumn(source, path, stored, converted);

        return column is null
            ? null
            : new Operand(column, type, member)
            {
                Converted = converted?.Type,
                Absence = Absence.If(mayBeNull),
            };
    }

    private SqlExpr? ProposedOrColumn(
        RecordSource source,
        string path,
        StoredType stored,
        ConvertedValue? converted
    )
    {
        if (Proposed is { } proposed)
        {
            if (proposed.TryGetValue(path, out var excluded))
            {
                return excluded;
            }

            Report(
                DiagnosticDescriptors.UnreadRowMember,
                source.Read!.Location,
                source.Name,
                source.Read.Text
            );

            return null;
        }

        var input = new RowColumnInput(source.Parameter.Name, path, converted);
        var bind = Number(input, stored.Value, isList: true);
        var column = _rowBinds.IndexOf(bind);

        if (column < 0)
        {
            column = _rowBinds.Count;
            _rowBinds.Add(bind);
        }

        return new RowValueExpr(column, stored);
    }

    // What a record of the caller leaves out is missing as a 'Type?' parameter is (052), so it is told by its name. The
    // item of a row is only written.
    private static Absence AbsenceOfMember(RecordSource source, bool mayBeNull) =>
        !mayBeNull ? Absence.None
        : source.IsRow ? Absence.Possible
        : Absence.Of($"{source.Name}.{source.Read!.Text}");

    private Operand? RefuseRecord(LocationInfo location, string message)
    {
        Report(DiagnosticDescriptors.MisplacedRecord, location, message);

        return null;
    }

    private sealed record RecordSource(
        string Name,
        QueryParameter Parameter,
        RecordModel Record,
        bool IsRow
    )
    {
        /// <summary>The member that is read, as it is written.</summary>
        public NameSegment? Read { get; init; }
    }
}
