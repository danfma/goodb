using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Command;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Emit;

/// <summary>What a bound value is in C#, where that is a type of the user (045).</summary>
/// <param name="Type">The type.</param>
/// <param name="MayBeNull">Whether the expression may hold no value, which the converter is not given.</param>
internal sealed record ConvertedValue(CSharpType Type, bool MayBeNull);

/// <summary>
/// Which of the values that a unit binds are of a type of the user: its parameters, the parts of the keys they hold, the
/// results of its <c>with</c> bindings, and the values of the session.
/// </summary>
internal sealed class ConvertedValues
{
    private readonly Dictionary<string, ConvertedValue> _parameters;
    private readonly Dictionary<string, ConvertedValue> _bindings;

    private ConvertedValues(
        Dictionary<string, ConvertedValue> parameters,
        Dictionary<string, ConvertedValue> bindings
    )
    {
        _parameters = parameters;
        _bindings = bindings;
    }

    public static ConvertedValues OfParameters(IEnumerable<QueryParameter> parameters) =>
        new(ParametersOf(parameters), []);

    public static ConvertedValues OfMutation(PlannedMutation mutation)
    {
        var bindings = new Dictionary<string, ConvertedValue>();

        foreach (var (name, step) in mutation.Bindings)
        {
            if (ResultOf(step) is { } converted)
            {
                bindings[name] = converted;
            }
        }

        return new ConvertedValues(ParametersOf(mutation.Terminal.Command.Parameters), bindings);
    }

    /// <summary>Null for a value that is bound as it is: a constant, or one of a type of the language.</summary>
    public ConvertedValue? Of(SqlInput input) =>
        input switch
        {
            ParameterInput { Part: { } part } => OfPart(part),
            BindingInput { Part: { } part } => OfPart(part),
            SessionInput { CSharp: { } type } => new ConvertedValue(type, MayBeNull: false),
            ParameterInput x => Named(_parameters, x.Name),
            BindingInput x => Named(_bindings, x.Name),
            _ => null,
        };

    private static ConvertedValue? OfPart(ReferenceKeyPart part) =>
        part.CSharp is { } type ? new ConvertedValue(type, MayBeNull: false) : null;

    private static ConvertedValue? Named(Dictionary<string, ConvertedValue> values, string name) =>
        values.TryGetValue(name, out var converted) ? converted : null;

    private static Dictionary<string, ConvertedValue> ParametersOf(
        IEnumerable<QueryParameter> parameters
    )
    {
        var converted = new Dictionary<string, ConvertedValue>();

        foreach (var parameter in parameters.Where(x => x.CSharp is not null))
        {
            converted[parameter.Name] = new ConvertedValue(
                parameter.CSharp!,
                parameter.IsOptional && !parameter.IsList
            );
        }

        return converted;
    }

    // A binding of one member holds its value; a whole entity or a projection is bound by no statement.
    private static ConvertedValue? ResultOf(PlannedCommand step)
    {
        if (step.Result is not { Kind: ReturningKind.Scalar } shape)
        {
            return null;
        }

        var property = step.Root.Model.Properties.First(x => x.Name == shape.Members[0].Name);

        return property.CSharp is { } type
            ? new ConvertedValue(type, property.IsNullable || step.Command.MayReturnNoRow)
            : null;
    }
}
