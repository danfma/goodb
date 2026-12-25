using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Annotations;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>The <c>name: Type[?]</c> of a member, before what ends it.</summary>
/// <param name="Name">The token that names the member.</param>
/// <param name="Type">The token of its type.</param>
/// <param name="IsNullable">Whether <c>?</c> follows the type.</param>
/// <param name="Scalar">The custom scalar the type names, or <see langword="null"/>.</param>
internal sealed record MemberSignature(
    Token Name,
    Token Type,
    bool IsNullable,
    ScalarTypeModel? Scalar
)
{
    public string ValueType => Scalar?.BaseDslType ?? Type.Text;

    public bool IsReference => !TypeMap.TryMap(ValueType, out _) && !char.IsLower(Type.Text[0]);
}

/// <summary>The member a signature and its annotations declare.</summary>
internal abstract record ParsedMember
{
    public abstract string Name { get; }
}

/// <summary>A member that holds a value.</summary>
internal sealed record ValueMember(PropertyModel Property) : ParsedMember
{
    public override string Name => Property.Name;
}

/// <summary>A member that refers to an entity.</summary>
internal sealed record ReferenceMember(ReferenceModel Reference) : ParsedMember
{
    public override string Name => Reference.Name;
}

/// <summary>
/// Reads a member of an entity, its type and its annotations, for a schema and for a migration (031). What ends a member,
/// and what a collection is, is for each of them to say.
/// </summary>
internal sealed class MemberParser
{
    private readonly TokenStream _tokens;
    private readonly IReadOnlyDictionary<string, ScalarTypeModel> _scalars;

    public MemberParser(TokenStream tokens, IReadOnlyDictionary<string, ScalarTypeModel> scalars)
    {
        _tokens = tokens;
        _scalars = scalars;
    }

    /// <summary>Whether a collection type, such as <c>Set&lt;Tag&gt;</c>, starts here.</summary>
    public bool StartsCollection(out ReferenceKind kind)
    {
        kind = ReferenceKind.Ref;

        return _tokens.Current.Kind == TokenKind.Identifier
            && TryCollectionKind(_tokens.Current.Text, out kind)
            && _tokens.Peek.Kind == TokenKind.LeftAngle;
    }

    /// <summary>
    /// The name of the member and the <c>:</c> after it, or <see langword="null"/> once the want of the <c>:</c> is
    /// reported. The caller skips what is left.
    /// </summary>
    public Token? ReadName()
    {
        var name = _tokens.Advance();

        return _tokens.Expect(TokenKind.Colon, "':' between the member name and its type")
            ? name
            : null;
    }

    /// <summary>
    /// The type that follows the name, or <see langword="null"/> once the want of one is reported. The caller skips what
    /// is left.
    /// </summary>
    public MemberSignature? ReadType(Token name)
    {
        if (_tokens.Current.Kind != TokenKind.Identifier)
        {
            _tokens.Error("expected a type or target entity");

            return null;
        }

        var type = _tokens.Advance();
        var isNullable = _tokens.Accept(TokenKind.Question);
        var scalar = _scalars.TryGetValue(type.Text, out var found) ? found : null;

        return new MemberSignature(name, type, isNullable, scalar);
    }

    /// <summary>
    /// Known value type → property; lowercase unknown → likely a mistyped value type (ORM003, and no member);
    /// PascalCase → single reference (validated against the entity set → ORM002 if undefined).
    /// </summary>
    /// <param name="signature">The name and the type.</param>
    /// <param name="annotations">The annotations in front of the member.</param>
    /// <param name="block">What the block or the modifiers of before annotations said.</param>
    /// <param name="target">The member as its annotations see it; its kind is set here.</param>
    public ParsedMember? Declare(
        MemberSignature signature,
        IReadOnlyList<Annotation> annotations,
        RemovedBlock block,
        AnnotationTarget target
    )
    {
        var name = signature.Name.Text;
        var typeName = signature.Type.Text;

        if (TypeMap.TryMap(signature.ValueType, out var clrType))
        {
            var declared = DeclarationAnnotations.Read(_tokens, annotations, target);

            // A member of a custom scalar inherits its constraints, ahead of its own.
            ConstraintModel[] constraints =
            [
                .. (IEnumerable<ConstraintModel>?)signature.Scalar?.Constraints ?? [],
                .. declared.Constraints,
                .. block.OfTheMember().Constraints(),
            ];

            var property = new PropertyModel(
                name,
                signature.ValueType,
                clrType,
                signature.IsNullable,
                constraints.Any(x => x.Kind == ConstraintKind.Primary),
                constraints.Any(x => x.Kind == ConstraintKind.Concurrency),
                declared.Column ?? block.Column,
                new EquatableArray<ConstraintModel>(constraints),
                _tokens.LocationOf(signature.Name)
            )
            {
                IsGenerated = declared.IsGenerated,
                Default = declared.Default,
            };

            return new ValueMember(property);
        }

        if (typeName.Length > 0 && char.IsLower(typeName[0]))
        {
            _tokens.Report(
                DiagnosticDescriptors.UnknownPropertyType,
                _tokens.LocationOf(signature.Type),
                name,
                typeName
            );

            return null;
        }

        var onReference = DeclarationAnnotations.Read(
            _tokens,
            annotations,
            target with
            {
                Kind = DeclarationKind.Reference,
            }
        );

        var reference = new ReferenceModel(
            name,
            typeName,
            ReferenceKind.Ref,
            KeyType: null,
            IsRequired: !signature.IsNullable,
            _tokens.LocationOf(signature.Type),
            onReference.Column ?? block.Column,
            _tokens.LocationOf(signature.Name)
        );

        return new ReferenceMember(reference);
    }

    private static bool TryCollectionKind(string text, out ReferenceKind kind)
    {
        switch (text)
        {
            case "Set":
                kind = ReferenceKind.Set;
                return true;
            case "List":
                kind = ReferenceKind.List;
                return true;
            case "Bag":
                kind = ReferenceKind.Bag;
                return true;
            case "Map":
                kind = ReferenceKind.Map;
                return true;
            default:
                kind = ReferenceKind.Ref;
                return false;
        }
    }
}
