using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// What is around the body of a computed member of an entity while it is judged by itself (106): a row that is there, of
/// which the body reads what the row itself holds.
/// </summary>
internal sealed class JudgedRowScope(
    WrittenFunction member,
    UnitScope row,
    TargetDatabase database,
    List<DiagnosticInfo> diagnostics
) : JudgedBodyScope(member.Name, database, diagnostics)
{
    private readonly Dictionary<LocationInfo, Absence> _absences = [];

    /// <summary>
    /// Whether what is read of the row may have no value, by the place of its last name: a body means the same wherever it is
    /// read, also of a row that may be missing.
    /// </summary>
    public IReadOnlyDictionary<LocationInfo, Absence> Absences => _absences;

    public override Operand? Name(NameExpression name)
    {
        if (name.Segments.Count == 1)
        {
            return Refuse(
                name,
                "reads 'this' alone, which is a row and no value; name a member of it"
            );
        }

        if (row.IsCollection(name) || row.IsValueCollection(name) || row.IsReadValues(name))
        {
            return Refuse(name, $"reads '{name.Path}', which is a collection");
        }

        var joins = new List<SqlJoin>();
        row.Joins = joins;

        if (row.Name(name) is not { } value)
        {
            return null;
        }

        if (joins.Count > 0)
        {
            var reference = name.UpTo(2).Path;

            return Refuse(
                name,
                $"reads '{name.Path}' through the reference '{reference}', a join that the unit would not show"
            );
        }

        _absences[name.Segments[name.Segments.Count - 1].Location] = value.Absence;

        return value;
    }

    public override bool EndsInValueMember(NameExpression name) => row.EndsInValueMember(name);

    public override bool IsKey(Expression expression) => row.IsKey(expression);

    public override GoodbType? JsonTypeOf(Expression receiver) => row.JsonTypeOf(receiver);

    private Operand? Refuse(NameExpression name, string problem)
    {
        Report(
            DiagnosticDescriptors.FunctionBodyOnlyComputes,
            name.Location,
            $"{member.Title} {problem}"
        );

        return null;
    }
}
