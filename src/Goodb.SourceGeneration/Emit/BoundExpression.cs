using System;
using Goodb.SourceGeneration.Ir;

namespace Goodb.SourceGeneration.Emit;

/// <summary>Writes what a statement binds as the C# expression of the generated method.</summary>
internal static class BoundExpression
{
    public static string Of(SqlBind bind) =>
        ValueConversion.Bind(bind.Type, Value(bind.Input, bind));

    private static string Value(SqlInput input, SqlBind bind) =>
        input switch
        {
            ParameterInput x => MethodScope.Identifier(x.Name) + (x.ReadsValue ? ".Value" : ""),
            // A 'with' binding is a local of the method with exactly that name.
            BindingInput x => MethodScope.Identifier(x.Name),
            ConstantInput x => LiteralValue.Of(x, bind.Type),
            _ => throw new NotSupportedException($"Unknown value: {input}"),
        };
}
