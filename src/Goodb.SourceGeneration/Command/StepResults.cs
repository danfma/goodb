using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Query;
using Goodb.SourceGeneration.Schema;
using Goodb.SourceGeneration.Units;

namespace Goodb.SourceGeneration.Command;

/// <summary>What a statement gives: its C# type, what reads a row of it, and the record that holds one.</summary>
internal sealed record StepResult(string Clr, string? Materializer, RecordDeclaration? Projection);

/// <summary>What a statement of a mutation gives: its C# type, what reads it and the record that holds it.</summary>
internal static class StepResults
{
    // What a step gives: its shape, or the number of rows without one.
    internal static StepResult Of(PlannedCommand step, string projectionName) =>
        step.Result is { } shape
            ? shape.Kind == ReturningKind.Key
                ? KeyResult(step)
                : OfShape(shape, step.Returned, step.Root, projectionName)
            : new("int", null, null);

    // The primary key (`<Entity>Key`) of the new row, from its columns in the order of the key (086).
    private static StepResult KeyResult(PlannedCommand step)
    {
        var type = step.Root.Qualify(EntityKeyProperties.TypeName(step.Root.Model.Name));

        var parts = step.Key!.Select(
            (x, i) => ColumnRead.FromRow(x.DslType, x.ClrType, i, x.CSharp)
        );

        return new(type, $"static reader => new {type}({string.Join(", ", parts)})", null);
    }

    // Result shape → (CLR type, materializer expression, optional projection record source). Shared by the
    // with-block emitter and by EmitShapedMethod.
    internal static StepResult OfShape(
        ReturningShape shape,
        ReturnedRow? returned,
        CatalogEntity root,
        string projectionName
    )
    {
        var entity = root.Model;
        var clr = UnitSignature.ResultType(shape, returned, root, projectionName);

        if (returned is not null)
        {
            return new(
                clr,
                ShapeWriter.Materializer(returned.Plan),
                ShapeWriter.Records(returned.Plan).Cast<RecordDeclaration?>().SingleOrDefault()
            );
        }

        if (shape.Kind == ReturningKind.Scalar)
        {
            var prop = entity.Properties.First(x => x.Name == shape.Members[0].Name);
            var value = ColumnRead.FromRow(prop.DslType, prop.ClrType, 0, prop.CSharp);
            var isOptional = prop.IsNullable && !shape.Members[0].IsPresent;
            var read = isOptional ? $"reader.IsNull(0) ? null : {value}" : value;
            return new(clr, $"static reader => {read}", null);
        }

        if (shape.Kind == ReturningKind.Projection)
        {
            var members = shape
                .Members.Select(x =>
                {
                    var prop = entity.Properties.First(y => y.Name == x.Name);

                    return (x.Name, Prop: prop, IsOptional: prop.IsNullable && !x.IsPresent);
                })
                .ToArray();

            var fields = members.Select(m =>
            {
                var type = m.IsOptional ? m.Prop.ClrType + "?" : m.Prop.ClrType;

                return $"{type} {Naming.ToPascalCase(m.Name)}";
            });

            var args = members.Select(
                (m, i) =>
                {
                    var prop = m.Prop;
                    var read = ColumnRead.FromRow(prop.DslType, prop.ClrType, i, prop.CSharp);

                    return m.IsOptional ? $"reader.IsNull({i}) ? null : {read}" : read;
                }
            );

            return new(
                clr,
                $"static reader => new {clr}({string.Join(", ", args)})",
                RecordDeclaration.Of(clr, fields)
            );
        }

        return new(clr, $"static reader => new {clr}(reader)", null);
    }
}
