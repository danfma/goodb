using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>A value that a query without <c>from</c> gives.</summary>
/// <param name="Name">The member of the record that holds it.</param>
/// <param name="DslType">Its value type.</param>
/// <param name="CanBeNull">Whether the function may give none.</param>
internal sealed record CalledValue(string Name, string DslType, bool CanBeNull)
{
    /// <summary>The C# type of the value, which it has also when the function gives none.</summary>
    public string ValueClrType =>
        TypeMap.TryMap(DslType, out var clrType)
            ? clrType
            : throw new System.InvalidOperationException($"No CLR type for '{DslType}'.");

    /// <summary>The C# type that holds the value, or its absence.</summary>
    public string ClrType => CanBeNull ? ValueClrType + "?" : ValueClrType;
}

/// <summary>What the generated method of a query without <c>from</c> runs and reads (042).</summary>
/// <param name="Statement">The SELECT.</param>
/// <param name="Binds">The values it binds, in the order of its parameter numbers.</param>
/// <param name="Values">What its one row holds.</param>
/// <param name="Unavailable">The databases that have no name for a function it calls.</param>
internal sealed record PlannedCallQuery(
    SqlStatement Statement,
    IReadOnlyList<SqlBind> Binds,
    IReadOnlyList<CalledValue> Values,
    IReadOnlyList<UnavailableOn> Unavailable
);

/// <summary>Holds a query without <c>from</c> to its rules, and builds its SELECT.</summary>
internal sealed class CallQueryPlanner(
    QueryModel query,
    string module,
    EntityCatalog entities,
    NamingConvention convention,
    List<DiagnosticInfo> diagnostics
)
{
    /// <summary>Returns the plan, or <see langword="null"/> after reporting why the query cannot be generated.</summary>
    public PlannedCallQuery? Plan()
    {
        var errorsBefore = diagnostics.Count;
        var members = query.Composition!.Members;
        CheckParameters();
        CheckMemberNames(members);

        if (members.Count == 0)
        {
            Refuse(query.NameLocation!, "it selects no call");
        }

        var called = new CalledFunctions();
        var scope = Scope(called);
        var translator = new PredicateTranslator(scope);
        var values = new List<CalledValue>();
        var selected = new List<SqlExpr>();

        foreach (var member in members)
        {
            if (member.Value.Unwrapped is not FunctionExpression { IsOfTheDatabase: true })
            {
                Refuse(
                    member.Location,
                    query.SelectsOneValue
                        ? "what it selects is no call of one"
                        : $"'{member.Name}' is no call of one"
                );
            }
            else if (translator.Read(member.Value) is { } operand)
            {
                selected.Add(PredicateTranslator.Output(operand));
                values.Add(new CalledValue(member.Name, operand.Type.Name, operand.CanBeNull));
            }
        }

        return diagnostics.Count > errorsBefore || called.AnyWasRefused
            ? null
            : new PlannedCallQuery(
                new RowlessSelectStatement(selected),
                scope.Binds,
                values,
                called.Unavailable
            );
    }

    // There is no row, which the scope is told by an entity without a name and without members.
    private UnitScope Scope(CalledFunctions called)
    {
        var nothing = new EntityModel(
            string.Empty,
            new EquatableArray<PropertyModel>([]),
            new EquatableArray<ReferenceModel>([]),
            NameOverride: null
        );

        var context = new UnitContext(
            query.Name,
            string.Empty,
            new CatalogEntity(nothing, module, string.Empty, string.Empty),
            query.Parameters,
            entities,
            convention,
            module,
            called
        )
        {
            ReadsRow = false,
            NoCollections = new CollectionRefusal(
                DiagnosticDescriptors.SelectWithoutFrom,
                [query.Name, "it reads no collection"]
            ),
        };

        return new UnitScope(context, diagnostics);
    }

    // An optional parameter is only read under a 'when', which a query without 'from' has not.
    private void CheckParameters()
    {
        foreach (var parameter in query.DeclaredParameters.Where(x => x.IsOptional))
        {
            Refuse(
                query.NameLocation!,
                $"it takes no optional parameter, such as '{parameter.Name}'"
            );
        }
    }

    private void CheckMemberNames(IEnumerable<CompositionMember> members)
    {
        if (query.SelectsOneValue)
        {
            return;
        }

        var type = new GeneratedType(
            GroupName.ResultTypeName(query.Group, Naming.ToPascalCase(query.Name)),
            $"a result member of query '{query.Name}'"
        );

        diagnostics.AddRange(
            GeneratedName.Check(
                type,
                members.Select(x => new DeclaredMember(
                    x.Name,
                    Naming.ToPascalCase(x.Name),
                    x.Location,
                    "write another name before '='"
                ))
            )
        );
    }

    private void Refuse(LocationInfo location, string problem) =>
        diagnostics.Add(
            new DiagnosticInfo(
                DiagnosticDescriptors.SelectWithoutFrom,
                location,
                new EquatableArray<string>([query.Name, problem])
            )
        );
}
