using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// The checks of the values of a mutation: those of what the caller and the session give, made before the first statement
/// runs, and that of a binding, which C# only holds once its statement ran.
/// </summary>
internal static class ParameterGuards
{
    // A bound date and time of the wrong kind, or a null in a list, is refused when its statement is
    // bound; in a mutation of several statements those before it would already have run, so every one is checked first.
    // The items of collections with a table (048) are read into their locals here for the same reason.
    internal static CollectionItemLocals Emit(SourceWriter w, PlannedMutation mutation)
    {
        var bound = new HashSet<string>(
            mutation
                .Statements.SelectMany(x => x.BindsWithKeptRead)
                .Select(x => ParameterOf(x.Input))
                .OfType<ParameterInput>()
                .Select(x => x.Name),
            System.StringComparer.Ordinal
        );

        EmitRecordNullGuards(w, mutation);
        EmitKeyPartGuards(w, mutation);
        EmitDecimalGuards(w, mutation, static x => x is ParameterInput { Limit: not null });

        var items = new CollectionItemLocals(w);
        items.DeclareOfParameters(mutation);

        foreach (
            var parameter in mutation.Terminal.Command.Parameters.Where(x => bound.Contains(x.Name))
        )
        {
            var name = MethodScope.Identifier(parameter.Name);

            if (parameter.CSharp is { } type)
            {
                if (parameter.IsList)
                {
                    EmitConvertedListGuard(w, parameter, type);
                }
                else
                {
                    EmitConvertedGuard(w, parameter, type);
                }

                continue;
            }

            if (ValueConversion.Guard(parameter.DslType, name) is not { } guard)
            {
                continue;
            }

            if (!parameter.IsList)
            {
                w.Line($"{guard};");
                continue;
            }

            w.Line($"global::System.ArgumentNullException.ThrowIfNull({name});");
            w.Open($"foreach (var __element in {name})");
            w.Line($"{ValueConversion.Guard(parameter.DslType, "__element")};");
            w.Close();
        }

        return items;
    }

    // What C# holds of an earlier statement is looked at before the statements that send it (079). One ran by then, so
    // the transaction of the session is not to be committed (070). No item of a collection takes a binding that has a
    // limit: only a member of a record has a size, and an item of a record is a parameter.
    internal static void EmitDecimalGuardsOfBindings(
        SourceWriter w,
        IEnumerable<PlannedCommand> steps
    )
    {
        var values = steps
            .SelectMany(x => x.BindsWithKeptRead)
            .Where(x => x.Input is BindingInput { Limit: not null })
            .Select(x => BoundExpression.Of(x, UnitWriter.SessionName))
            .Distinct()
            .ToList();

        if (values.Count == 0)
        {
            return;
        }

        w.Open("try");

        foreach (var value in values)
        {
            w.Line($"_ = {value};");
        }

        w.Close();
        w.Open("catch");
        w.Line($"{UnitWriter.SessionName}.ForbidCommit();");
        w.Line("throw;");
        w.Close();
    }

    // A value of the session that a column would round is refused before the first statement too (079). It is read of
    // the locals that the requirements of the unit declare, so it comes after them.
    internal static void EmitDecimalGuardsOfSession(SourceWriter w, PlannedMutation mutation) =>
        EmitDecimalGuards(w, mutation, static x => x is SessionInput { Limit: not null });

    // A value that a column would round is refused when its statement is bound, as a kind is (079).
    private static void EmitDecimalGuards(
        SourceWriter w,
        PlannedMutation mutation,
        System.Func<SqlInput, bool> isHeld
    )
    {
        var limited = mutation
            .Statements.SelectMany(x => x.BindsWithKeptRead)
            .Where(x => isHeld(x.Input))
            .Select(x => BoundExpression.Of(x, UnitWriter.SessionName))
            .Distinct();

        foreach (var value in limited)
        {
            w.Line($"_ = {value};");
        }
    }

    // The parameter that is bound, by itself or as the one value that goes into a collection.
    private static ParameterInput? ParameterOf(SqlInput input) =>
        input switch
        {
            ParameterInput parameter => parameter,
            ElementInput element => ParameterOf(element.Value),
            MapKeyInput key => ParameterOf(key.Value),
            MapValueInput value => ParameterOf(value.Value),
            _ => null,
        };

    // The kind is that of what the converter makes of the value, which is what is bound (045).
    private static void EmitConvertedGuard(
        SourceWriter w,
        QueryParameter parameter,
        CSharpType type
    )
    {
        var present = "__guard_" + parameter.Name;

        if (ConvertedGuard(parameter, type, present) is not { } guard)
        {
            return;
        }

        w.Open($"if ({MethodScope.Identifier(parameter.Name)} is {{ }} {present})");
        w.Line($"{guard};");
        w.Close();
    }

    // A list of any type is looked at: its statement would refuse a null only after those before it ran. An element that
    // is there goes on, since C# compares no struct with null.
    private static void EmitConvertedListGuard(
        SourceWriter w,
        QueryParameter parameter,
        CSharpType type
    )
    {
        const string element = "__element";
        var name = MethodScope.Identifier(parameter.Name);
        var guard = ConvertedGuard(parameter, type, element);

        w.Line($"global::System.ArgumentNullException.ThrowIfNull({name});");
        w.Open($"foreach (var __value in {name})");

        if (guard is null)
        {
            w.Open("if (__value is { })");
        }
        else
        {
            w.Open($"if (__value is {{ }} {element})");
            w.Line($"{guard};");
        }

        w.Line("continue;");
        w.Close();
        w.Line($"{ValueConversion.RefusedNull};");
        w.Close();
    }

    private static string? ConvertedGuard(
        QueryParameter parameter,
        CSharpType type,
        string value
    ) => ValueConversion.Guard(parameter.DslType, ValueConversion.ToDatabase(type, value));

    // The values of a key are bound one by one, each with the type of its column.
    private static void EmitKeyPartGuards(SourceWriter w, PlannedMutation mutation)
    {
        var records = new HashSet<string>(
            mutation
                .Terminal.Command.Parameters.Where(x => x.Record is not null)
                .Select(x => x.Name),
            System.StringComparer.Ordinal
        );

        var parts = mutation
            .Statements.SelectMany(x => x.BindsWithKeptRead)
            .Where(x => x.Input is ParameterInput { Part: not null })
            .Select(x => (x.Type, Parameter: (ParameterInput)x.Input))
            .Distinct();

        foreach (var part in parts)
        {
            if (!records.Contains(part.Parameter.Name))
            {
                EmitKeyPartGuard(w, part.Type.Name, part.Parameter);

                continue;
            }

            var guard = ListInsertEmitter.GuardOfMember(
                part.Type,
                BoundExpression.Parameter(part.Parameter),
                part.Parameter.Converted
            );

            if (guard is not null)
            {
                w.Line(guard);
            }
        }
    }

    // A record is there, so that what is read of it is.
    internal static void EmitRecordNullGuards(SourceWriter w, PlannedMutation mutation)
    {
        foreach (var parameter in mutation.Terminal.Command.Parameters)
        {
            // One that may be missing is read by nothing, and 'null' is taken for it.
            if (parameter is { Record: not null, IsList: false, MayBeMissing: false })
            {
                w.Line(
                    $"global::System.ArgumentNullException.ThrowIfNull({MethodScope.Identifier(parameter.Name)});"
                );
            }
        }
    }

    private static void EmitKeyPartGuard(SourceWriter w, string dslType, ParameterInput parameter)
    {
        var value = BoundExpression.Parameter(parameter);

        if (parameter.Converted is not { } converted)
        {
            if (ValueConversion.Guard(dslType, value) is { } guard)
            {
                w.Line($"{guard};");
            }

            return;
        }

        // The converter is not given the part of a key that is missing (052).
        var present = converted.MayBeNull ? w.Local("__part") : value;

        if (
            ValueConversion.Guard(dslType, ValueConversion.ToDatabase(converted.Type, present))
            is not { } convertedGuard
        )
        {
            return;
        }

        if (!converted.MayBeNull)
        {
            w.Line($"{convertedGuard};");

            return;
        }

        w.Open($"if ({value} is {{ }} {present})");
        w.Line($"{convertedGuard};");
        w.Close();
    }
}
