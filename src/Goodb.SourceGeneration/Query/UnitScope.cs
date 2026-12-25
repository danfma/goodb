using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;
using Microsoft.CodeAnalysis.CSharp;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// The names of a query or a mutation: its alias, parameters and <c>with</c> bindings. It collects the joins that the
/// expressions need and the C# expression of every value they bind, in the order of the SQL parameter numbers.
/// </summary>
internal sealed class UnitScope(UnitContext unit, List<DiagnosticInfo> diagnostics)
    : PredicateScope(diagnostics)
{
    private readonly List<SqlBind> _binds = [];

    public IReadOnlyList<SqlBind> Binds => _binds;

    public UnitContext Unit => unit;

    public int Errors =>
        Diagnostics.Count(x => x.Descriptor.DefaultSeverity == DiagnosticSeverity.Error);

    /// <summary>The <c>when</c> parameters of the clause being translated.</summary>
    public IReadOnlyList<string> Guards { get; set; } = [];

    public List<SqlJoin> Joins { get; set; } = [];

    /// <summary>Whether columns of the row are written with its alias.</summary>
    public bool QualifiesRoot { get; set; } = unit.QualifiesRoot;

    /// <summary>Whether there is a row whose members can be read, as the update of an upsert has one.</summary>
    public bool ReadsRow { get; set; } = unit.ReadsRow;

    protected override string Subject => unit.Name;

    public override Operand? Name(NameExpression name)
    {
        var first = name.Segments[0];

        if (name.Segments.Count == 1)
        {
            return Bare(first);
        }

        if (first.Text != unit.Alias)
        {
            Report(DiagnosticDescriptors.UndeclaredAlias, first.Location, first.Text, string.Empty);

            return null;
        }

        var path = NavigationPath.Resolve(
            unit.Root,
            [.. name.Segments.Skip(1).Select(x => x.Text)],
            unit.Entities,
            out var failure
        );

        if (path is null)
        {
            ReportPath(name, failure!, unit.Name);
            return null;
        }

        var alias = JoinPath.Add(path, unit.Alias, Joins, unit.Convention);

        var column = EntityColumns.ValueColumn(path.Member, unit.Convention);

        var type = GoodbType.From(path.Member.DslType);

        return new Operand(
            new ColumnExpr(QualifiesRoot || path.Hops.Count > 0 ? alias : null, column, type),
            type,
            path.Member
        )
        {
            CanBeNull = path.Member.IsNullable || path.MayBeAbsent,
        };
    }

    public override (Operand Left, Operand Right)? BoundAsText(Operand left, Operand right)
    {
        if (AsTextOf(left, right) is { } rightText)
        {
            return (left, rightText);
        }

        return AsTextOf(right, left) is { } leftText ? (leftText, right) : null;
    }

    // ORM058 names the member and the parameter; other pairs are said by their types.
    public override void Incomparable(
        Operand left,
        Operand right,
        LocationInfo location,
        string problem
    )
    {
        var (member, value) = left.Member is null ? (right, left) : (left, right);

        if (member.Member is null || !IsParameter(value))
        {
            Invalid(location, problem);
            return;
        }

        Report(
            DiagnosticDescriptors.ComparedParameterOfAnotherType,
            location,
            unit.Name,
            member.Member.Name,
            member.TypeName,
            value.Type,
            value.Input!
        );
    }

    // A parameter that is compared with a member of a text or a document type is bound as that type.
    private Operand? AsTextOf(Operand member, Operand value) =>
        member.Member is not null
        && IsParameter(value)
        && BoundAs(value.Sql, member.Type) is { } bound
        && IsBoundAsOneAnother(member.Type, value.Type)
            ? value with
            {
                Sql = bound,
                Type = member.Type,
            }
            : null;

    // The author's parentheses stay around the parameter.
    private static SqlExpr? BoundAs(SqlExpr value, GoodbType type) =>
        value switch
        {
            ParamExpr bind => bind with { Type = type },
            GroupExpr group => BoundAs(group.Inner, type) is { } inner
                ? new GroupExpr(inner)
                : null,
            _ => null,
        };

    private bool IsParameter(Operand value) =>
        value.Input is { } name && unit.Parameters.Any(x => x.Name == name);

    // A character is no document, so it is never bound as one.
    private static bool IsBoundAsOneAnother(GoodbType member, GoodbType value) =>
        IsTextOrDocument(member)
        && IsTextOrDocument(value)
        && !(member.IsJson && value == GoodbType.Char);

    private static bool IsTextOrDocument(GoodbType type) => type.IsText || type.IsJson;

    public override bool EndsInLength(NameExpression name)
    {
        var segments = name.Segments;

        if (segments.Count < 2 || segments[segments.Count - 1].Text != "Length")
        {
            return false;
        }

        // 'alias.Length' is a member of the row or nothing; after a binding, it is the length of its text.
        if (segments[0].Text != unit.Alias)
        {
            return segments.Count == 2 && unit.Bindings.ContainsKey(segments[0].Text);
        }

        return segments.Count > 2
            && NavigationPath.Resolve(
                unit.Root,
                [.. segments.Skip(1).Select(x => x.Text)],
                unit.Entities,
                out _
            )
                is null;
    }

    /// <summary>Whether an expression reads a member of another entity through a reference of the row.</summary>
    public bool Navigates(Expression expression) =>
        expression
            .DescendantsAndSelf()
            .OfType<NameExpression>()
            .Any(x =>
                x.Segments.Count > 2
                && unit.Root.Model.References.Any(r => r.Name == x.Segments[1].Text)
            );

    public override Operand? Parameter(ParameterExpression parameter) =>
        Declared(parameter) switch
        {
            null => null,
            { IsList: true } => Refuse(
                parameter,
                $"'{parameter.Name}' is a list; it is only written after 'in' and 'not in'"
            ),
            var declared => Bound(declared),
        };

    public override Operand? ListParameter(ParameterExpression parameter) =>
        Declared(parameter) switch
        {
            null => null,
            { IsList: false } declared => Refuse(
                parameter,
                $"'{parameter.Name}' is not a list; declare it as 'List<{declared.DslType}>'"
            ),
            var declared => Bound(declared),
        };

    private QueryParameter? Declared(ParameterExpression parameter)
    {
        var declared = unit.Parameters.FirstOrDefault(x => x.Name == parameter.Name);

        if (declared is not null)
        {
            return declared;
        }

        if (unit.Bindings.ContainsKey(parameter.Name))
        {
            Invalid(
                parameter.Location,
                $"'{parameter.Name}' is a 'with' binding; 'in' takes a list in brackets or a list parameter"
            );
        }
        else
        {
            ReportUnknown(parameter.Name, parameter.Location);
        }

        return null;
    }

    /// <summary>Reports a name that is no parameter and no binding, with what was most likely meant.</summary>
    public void ReportUnknown(string name, LocationInfo location)
    {
        if (name == unit.Alias)
        {
            Invalid(location, $"'{name}' is a row; compare one of its members");
        }
        else if (ReadsRow && unit.HasMember(name))
        {
            Report(DiagnosticDescriptors.UnqualifiedMember, location, name, unit.Alias);
        }
        else
        {
            var suggestion = ClosestName.To(name, NamesInScope()) is { } closest
                ? $"; did you mean '{closest}'?"
                : string.Empty;

            Report(DiagnosticDescriptors.UnknownName, location, unit.Name, name, suggestion);
        }
    }

    // What a name alone can stand for, then the members of the row, each spelled as it is written.
    private IEnumerable<(string Name, string Spelled)> NamesInScope()
    {
        var names = unit.Parameters.Select(x => x.Name).Concat(unit.Bindings.Keys);

        var members = ReadsRow
            ? unit.Root.Model.Properties.Select(x => (x.Name, $"{unit.Alias}.{x.Name}"))
            : [];

        return names.Select(x => (x, x)).Concat(members);
    }

    public override bool ReportsSelfComparison(
        Expression left,
        Expression right,
        string comparison,
        LocationInfo location
    )
    {
        if (!left.IsSameAs(right))
        {
            return false;
        }

        var name = left.Unwrapped switch
        {
            ParameterExpression x => x.Name,
            NameExpression x => x.Path,
            _ => null,
        };

        Report(
            DiagnosticDescriptors.ComparedWithItself,
            location,
            name is null ? "An expression" : $"'{name}'",
            MemberHint(name, comparison)
        );

        return true;
    }

    // The comparison with the alias, when the name is also that of a member of the row.
    private string MemberHint(string? name, string comparison)
    {
        if (name is null || !ReadsRow || !unit.HasMember(name))
        {
            return string.Empty;
        }

        var member = $"{unit.Alias}.{name}";

        var meant = comparison.StartsWith(".", System.StringComparison.Ordinal)
            ? $"{member}{comparison}({name})"
            : $"{member} {comparison} {name}";

        return $"; a member is read through its alias, as in '{meant}'";
    }

    private Operand? Refuse(ParameterExpression parameter, string message)
    {
        Invalid(parameter.Location, message);
        return null;
    }

    private Operand Bound(QueryParameter declared)
    {
        // An optional value type is only read under its 'when', where it has a value.
        var isNullableValue =
            declared.IsOptional
            && !declared.IsList
            && declared.ClrType is not ("string" or "byte[]");

        var name = MethodScope.Identifier(declared.Name);

        return Bind(
            isNullableValue ? name + ".Value" : name,
            GoodbType.From(declared.DslType),
            declared.IsList
        ) with
        {
            Input = declared.Name,
        };
    }

    public override Operand Literal(LiteralExpression literal, GoodbType type) =>
        Bind(CSharpLiteral(literal.Text, type), type);

    // A text that is no Uuid, date, time or document is told the form of one.
    public override void Refused(
        LiteralExpression literal,
        GoodbType? expected,
        PropertyModel? member
    )
    {
        if (literal.Kind == LiteralKind.Text && expected is { IsJson: true } json)
        {
            Report(
                DiagnosticDescriptors.JsonLiteralForm,
                literal.Location,
                literal.Text,
                JsonDocumentText.HowToWrite(json.Name)
            );

            return;
        }

        if (literal.Kind == LiteralKind.Text && FormRefusal(expected) is { } descriptor)
        {
            Report(descriptor, literal.Location, literal.Text);
            return;
        }

        base.Refused(literal, expected, member);
    }

    public override void Unsupported(
        PropertyModel? member,
        GoodbType type,
        ComparisonOperator comparison,
        LocationInfo location
    ) =>
        Diagnostics.Add(
            ValueComparison.Unsupported(unit.Name, location, member?.Name, type, comparison)
        );

    private Operand? Bare(NameSegment segment)
    {
        if (unit.Bindings.TryGetValue(segment.Text, out var binding))
        {
            if (binding is { } held)
            {
                return Bind(MethodScope.Identifier(segment.Text), held.Type) with
                {
                    Input = segment.Text,
                    CanBeNull = held.IsNullable,
                };
            }

            Invalid(segment.Location, $"the result of '{segment.Text}' is not a single value");
        }
        else
        {
            ReportUnknown(segment.Text, segment.Location);
        }

        return null;
    }

    /// <summary>Binds a C# expression as it is written and returns its parameter number.</summary>
    public int Add(string value)
    {
        _binds.Add(new SqlBind(value, Guards));

        return _binds.Count;
    }

    private Operand Bind(string value, GoodbType type, bool isList = false)
    {
        _binds.Add(new SqlBind(ValueConversion.Bind(type, value), Guards, isList));

        return new Operand(new ParamExpr(_binds.Count, type), type);
    }

    private static DiagnosticDescriptor? FormRefusal(GoodbType? expected) =>
        expected?.Name switch
        {
            "Uuid" => DiagnosticDescriptors.UuidLiteralForm,
            "DateTime" => DiagnosticDescriptors.DateTimeLiteralForm,
            "LocalDateTime" => DiagnosticDescriptors.LocalDateTimeLiteralForm,
            "Date" => DiagnosticDescriptors.DateLiteralForm,
            "Time" => DiagnosticDescriptors.TimeLiteralForm,
            _ => null,
        };

    private static string CSharpLiteral(string text, GoodbType type) =>
        type.Name switch
        {
            "Byte" => "(byte)" + text,
            "Short" => "(short)" + text,
            "Long" => text + "L",
            "Float" => text + "f",
            "Double" => text + "d",
            "Decimal" => text + "m",
            "Int" or "Bool" => text,
            "Char" => SymbolDisplay.FormatLiteral(text[0], quote: true),
            // The translator has refused a text that is not of its type.
            "Uuid" or "DateTime" or "LocalDateTime" or "Date" or "Time" => LiteralValue.OfText(
                type.Name,
                text
            ),
            _ => SymbolDisplay.FormatLiteral(text, quote: true),
        };
}

/// <summary>The one value a <c>with</c> binding holds, as an expression reads it.</summary>
internal sealed record BindingValue(GoodbType Type, bool IsNullable);

/// <summary>What a unit declares, for the expressions written in it.</summary>
/// <param name="Name">The unit, as diagnostics name it.</param>
/// <param name="Alias">The alias of the row.</param>
/// <param name="Root">The entity of the row.</param>
/// <param name="Parameters">The declared parameters.</param>
/// <param name="Entities">The entities of every module.</param>
/// <param name="Convention">The naming convention.</param>
internal sealed record UnitContext(
    string Name,
    string Alias,
    CatalogEntity Root,
    EquatableArray<QueryParameter> Parameters,
    EntityCatalog Entities,
    NamingConvention Convention
)
{
    /// <summary>The <c>with</c> bindings in scope; null when the result is not a single value.</summary>
    public IReadOnlyDictionary<string, BindingValue?> Bindings { get; init; } =
        new Dictionary<string, BindingValue?>();

    /// <summary>Whether the statement reads its row under the alias, as a statement with joins does.</summary>
    public bool QualifiesRoot { get; init; }

    /// <summary>Whether there is a row whose members can be read; an insert has none.</summary>
    public bool ReadsRow { get; init; } = true;

    /// <summary>Whether a name is that of a member or of a reference of the row.</summary>
    public bool HasMember(string name) =>
        Root.Model.Properties.Any(x => x.Name == name)
        || Root.Model.References.Any(x => x.Name == name);
}
