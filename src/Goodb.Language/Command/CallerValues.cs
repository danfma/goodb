using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Query;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// What a <c>with</c> binding holds that the caller had given already (053), as the key of an insert that is a
/// parameter: a later statement binds it from where it came, and does not wait for the database.
/// </summary>
internal sealed class CallerValues
{
    // By the name of the binding, then by the property of its composite key; a binding of one value has no property.
    private readonly Dictionary<(string Binding, string? Part), SqlInput> _given = new();

    /// <summary>Notes what the binding holds that the caller gave to its statement.</summary>
    /// <param name="binding">The name of the binding.</param>
    /// <param name="step">Its statement, with the values it binds already replaced.</param>
    public void Learn(string binding, PlannedCommand step)
    {
        // A key, or a part that is there only with its reference, is made of several columns, and is no one value of the caller.
        if (step.Returned is { Plan.Result: not RowRead })
        {
            return;
        }

        // After those of the result comes the key of the owner of the collections it writes (048), which no binding holds.
        var returned = ReturnedBy(step.Statement).Take(step.ResultColumns).ToList();

        for (var i = 0; i < returned.Count; i++)
        {
            var part = step.Key is { } key ? key[i].Name : null;

            if (returned[i] is ColumnExpr column && GivenTo(step, column) is { } input)
            {
                _given[(binding, part)] = input;
            }
        }
    }

    /// <summary>
    /// The statement, binding from the caller what it would have read from a binding. A comparison of shared parts
    /// (040) that waits for a binding goes on waiting for it, so that what fails first is what failed first before;
    /// only one that the caller's value shows to compare a value with itself is left out.
    /// </summary>
    public PlannedCommand Replace(PlannedCommand step) =>
        step with
        {
            Binds = [.. step.Binds.Select(Replace)],
            Checks = [.. step.Checks.Where(x => !ComparesOneValue(x))],
            Kept = step.Kept is { } kept
                ? kept with
                {
                    Binds = [.. kept.Binds.Select(Replace)],
                }
                : null,
        };

    private bool ComparesOneValue(SharedPartCheck check) =>
        Replace(check.Claimed.Input) == Replace(check.Held.Input);

    private SqlBind Replace(SqlBind bind) => bind with { Input = Replace(bind.Input) };

    private SqlInput Replace(SqlInput input) =>
        input switch
        {
            BindingInput binding when Given(binding) is { } given => given,
            ElementInput element => element with { Value = Replace(element.Value) },
            MapKeyInput key => key with { Value = Replace(key.Value) },
            MapValueInput value => value with { Value = Replace(value.Value) },
            _ => input,
        };

    // The generated code treats the value as the C# type that the binding had, so the given one has to be of it.
    private SqlInput? Given(BindingInput binding) =>
        _given.TryGetValue((binding.Name, binding.Part?.Property), out var given)
        && TypeOfUser(given) == binding.Converted?.Type
            ? given
            : null;

    private static CSharpType? TypeOfUser(SqlInput input) =>
        input is ParameterInput { Part: { } part } ? part.CSharp : input.Converted?.Type;

    private static IReadOnlyList<SqlExpr> ReturnedBy(SqlStatement statement) =>
        statement switch
        {
            // With 'on conflict', the row that was there may be the one returned.
            InsertStatement { OnConflict: null, Returning: { } returning } => returning,
            UpdateStatement { Selection: null, Returning: { } returning } => returning,
            _ => [],
        };

    // The value that the statement gives the column, where it is one that the database gives back as it takes it.
    private static SqlInput? GivenTo(PlannedCommand step, ColumnExpr column)
    {
        if (
            !IsKeptAsGiven(column.Stored) || ValueOf(step.Statement, column.Column) is not { } index
        )
        {
            return null;
        }

        var bind = step.Binds[index - 1];

        var isWhatWasGiven =
            bind.Guards.Count == 0
            && !bind.IsList
            && bind.Type == column.Stored.Value
            && IsOfTheCaller(step, bind);

        return isWhatWasGiven ? bind.Input : null;
    }

    private static bool IsOfTheCaller(PlannedCommand step, SqlBind bind) =>
        bind.Input switch
        {
            ParameterInput { ReadsValue: false, MayBeMissing: false, Part: null } parameter =>
                step.Command.Parameters.Any(x =>
                    x.Name == parameter.Name && x.DslType == bind.Type.Name
                ),
            // A part of a composite key has the type of its column.
            ParameterInput { ReadsValue: false, MayBeMissing: false } => true,
            ConstantInput => true,
            SessionInput => true,
            _ => false,
        };

    // Other types may come back changed: a date and time cut to the microsecond, a number with another scale.
    private static bool IsKeptAsGiven(StoredType stored) =>
        stored.Column is null
        && stored.Value.Name
            is "Bool"
                or "Byte"
                or "Short"
                or "Int"
                or "Long"
                or "String"
                or "Uuid";

    // The number of the parameter that the column is given, or null where its value is not one that is bound.
    private static int? ValueOf(SqlStatement statement, string column)
    {
        var value = statement switch
        {
            InsertStatement insert => insert
                .Columns.Zip(insert.Values, (name, x) => (Column: name, Value: x))
                .FirstOrDefault(x => x.Column == column)
                .Value,
            UpdateStatement update => update
                .Assignments.FirstOrDefault(x => x.Column == column)
                ?.Value,
            _ => null,
        };

        var written = value is SharedPartValue shared ? shared.Value : value;

        return written switch
        {
            ParamValue parameter => parameter.Index,
            // A member of a record of the caller (055) is written as an expression, and is a parameter like any other.
            ComputedValue { Expr: ParamExpr parameter } => parameter.Index,
            _ => null,
        };
    }
}
