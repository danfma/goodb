using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>The <c>name: Type[?][ by (…)]</c> of a member, before what ends it.</summary>
/// <param name="Name">The token that names the member.</param>
/// <param name="Type">The token of its type.</param>
/// <param name="IsNullable">Whether <c>?</c> follows the type.</param>
/// <param name="Scalar">The custom scalar the type names, or <see langword="null"/>.</param>
/// <param name="Alias">The alias the type is written with, or <see langword="null"/> (035).</param>
internal sealed record MemberSignature(
    Token Name,
    Token Type,
    bool IsNullable,
    ScalarTypeModel? Scalar,
    AliasMeaning.OfType? Alias = null
)
{
    /// <summary>The size that the member, its alias or its scalar says of the column (079).</summary>
    public TypeSize? Size { get; init; }

    /// <summary>The parts of the target key named in <c>by (…)</c> (086).</summary>
    public EquatableArray<ReferenceByPart> KeyParts { get; init; }

    /// <summary>Where <c>by</c> was written, or null when no <c>by (…)</c> clause is present (086).</summary>
    public LocationInfo? ByLocation { get; init; }

    /// <summary>Removed <c>(option: value)</c> pairs whose names are all collection options, resolved later.</summary>
    public EquatableArray<SharedPart> AmbiguousCollectionOptions { get; init; }

    /// <summary>Whether removed <c>Target(a: b)</c> syntax was already reported as <c>ORM105</c>.</summary>
    public bool HasRemovedSharedForm { get; init; }

    /// <summary>The type the member has, whatever it is written with.</summary>
    public string ResolvedType => Alias?.Type ?? Type.Text;

    public string ValueType => Scalar?.BaseDslType ?? ResolvedType;

    public bool IsReference => Refers(ResolvedType, Scalar);

    /// <summary>Whether a type of this name, through its scalar if it is one, is that of a reference.</summary>
    public static bool Refers(string resolvedType, ScalarTypeModel? scalar) =>
        !TypeMap.TryMap(scalar?.BaseDslType ?? resolvedType, out _)
        && !QualifiedTypeName.LooksLikeValueType(resolvedType);
}

/// <summary>The member a signature and its annotations declare.</summary>
internal abstract record ParsedMember
{
    public abstract string Name { get; }

    /// <summary>The indexes that its annotations declare (063), which are of its entity.</summary>
    public IReadOnlyList<IndexModel> Indexes { get; init; } = [];

    /// <summary>Entity-level constraints declared on a reference member, such as <c>@unique</c> (085).</summary>
    public IReadOnlyList<ConstraintModel> Constraints { get; init; } = [];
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

/// <summary>A collection with a table of its own, which has no column in its entity (048).</summary>
internal sealed record TableCollectionMember(TableCollectionModel Collection) : ParsedMember
{
    public override string Name => Collection.Name;
}

/// <summary>
/// Reads a member of an entity, its type and its annotations, for a schema and for a migration (031). What ends a member,
/// and what a collection is, is for each of them to say.
/// </summary>
internal sealed class MemberParser
{
    private readonly TokenStream _tokens;
    private readonly IReadOnlyDictionary<string, ScalarTypeModel> _scalars;

    private readonly ModuleNames _names;
    private readonly bool _judgesSizes;
    private readonly bool _refusesOneLength;

    /// <param name="tokens">The tokens of the file.</param>
    /// <param name="scalars">The scalars a type can name.</param>
    /// <param name="names">The aliases a type can name; none for a migration, which has no such thing.</param>
    /// <param name="judgesSizes">Whether rules are held to the sizes, which a migration, being history, is not.</param>
    /// <param name="refusesOneLength">Whether <c>@length(n)</c> is refused, as in a migration that is new (079).</param>
    public MemberParser(
        TokenStream tokens,
        IReadOnlyDictionary<string, ScalarTypeModel> scalars,
        ModuleNames? names = null,
        bool judgesSizes = false,
        bool refusesOneLength = false
    )
    {
        _tokens = tokens;
        _scalars = scalars;
        _names = names ?? ModuleNames.None;
        _judgesSizes = judgesSizes;
        _refusesOneLength = refusesOneLength;
    }

    /// <summary>Whether a collection type, such as <c>Set&lt;Tag&gt;</c>, starts here.</summary>
    public bool StartsCollection(out ReferenceKind kind)
    {
        var starts = CollectionSyntax.StartsAt(_tokens);
        kind = starts ? CollectionSyntax.KindOf(_tokens.Current.Text)!.Value : ReferenceKind.Ref;

        return starts;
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
    /// <param name="name">The name of the member.</param>
    /// <param name="owner">The entity that has it.</param>
    public MemberSignature? ReadType(Token name, string owner)
    {
        if (
            _tokens.Current.Kind != TokenKind.Identifier
            || (
                _tokens.StartsNewLine
                && (
                    _tokens.Peek.Kind == TokenKind.Colon
                    || EntityRulePlacement.StartsRulesBlock(_tokens)
                    || _tokens.StartsStatement()
                )
            )
        )
        {
            _tokens.Error("expected a type or target entity");

            return null;
        }

        var type = _tokens.AdvanceTypeName();
        var isNullable = _tokens.Accept(TokenKind.Question);

        // A broken alias and one of a collection are for who calls to tell apart, before the type is read.
        var alias = _names.Resolve(type.Text) as AliasMeaning.OfType;
        var resolved = alias?.Type ?? type.Text;
        var scalar = _scalars.TryGetValue(resolved, out var found) ? found : null;
        var isReference = MemberSignature.Refers(resolved, scalar);

        var size = ReadSize(name, type, isNullable, alias, scalar, resolved);
        var isMarked = isNullable || (size.IsRead && _tokens.Accept(TokenKind.Question));
        var resolvedSize = size.Value ?? alias?.Size ?? scalar?.Size;

        if (
            _tokens.IsAtCursor
            && !AnnotationReader.StartsAnnotation(_tokens.Current)
            && isReference
        )
        {
            _tokens.Asked?.Takes(new ExpectedWords(["by"]));
        }

        if (
            _tokens.IsKeyword("by")
            && _tokens.Peek.Kind != TokenKind.Colon
            && (!_tokens.StartsNewLine || _tokens.Peek.Kind == TokenKind.LeftParen)
        )
        {
            var byLocation = _tokens.LocationOf(_tokens.Current);
            var clause = new ReferenceKeyClauseReader(_tokens);

            if (!isReference)
            {
                clause.RefuseByOnNonReference(name.Text, type.Text);

                return new MemberSignature(name, type, isMarked, scalar, alias)
                {
                    Size = resolvedSize,
                };
            }

            var (keyParts, trailingQuestion) = clause.ReadByClause(
                name,
                type,
                resolved,
                owner,
                isMarked
            );

            return new MemberSignature(name, type, isMarked || trailingQuestion, scalar, alias)
            {
                Size = resolvedSize,
                KeyParts = keyParts,
                ByLocation = byLocation,
            };
        }

        // Old shared-part syntax `Target(a: b)[?]` is removed (ORM105), except collection options on a non-collection
        // whose target has no member of that name (ORM300).
        if (_tokens.Current.Kind == TokenKind.LeftParen && isReference)
        {
            var (ambiguous, trailingQuestion, reportedRemoved) = new ReferenceKeyClauseReader(
                _tokens
            ).ReadRemovedSharedParts(name.Text, type, isMarked);

            return new MemberSignature(name, type, isMarked || trailingQuestion, scalar, alias)
            {
                Size = resolvedSize,
                AmbiguousCollectionOptions = ambiguous,
                HasRemovedSharedForm = reportedRemoved,
            };
        }

        return new MemberSignature(name, type, isMarked, scalar, alias) { Size = resolvedSize };
    }

    // The size written after the type of a member (079). The '?' of such a member follows its parentheses.
    private (bool IsRead, TypeSize? Value) ReadSize(
        Token name,
        Token type,
        bool isNullable,
        AliasMeaning.OfType? alias,
        ScalarTypeModel? scalar,
        string resolved
    )
    {
        var valueType = scalar?.BaseDslType ?? resolved;

        if (
            !TypeSizeSyntax.StartsAt(_tokens)
            || (
                MemberSignature.Refers(resolved, scalar)
                && _tokens.PeekAt(1).Kind != TokenKind.Number
            )
        )
        {
            return (false, null);
        }

        var holder = $"Member '{name.Text}'";

        if (alias is not null || scalar is not null)
        {
            TypeSizeSyntax.Refuse(
                _tokens,
                holder,
                $"the size of '{type.Text}' is written where it is declared"
            );

            return (true, null);
        }

        if (isNullable)
        {
            _tokens.Report(
                DiagnosticDescriptors.InvalidTypeSize,
                _tokens.LocationOf(_tokens.Current),
                holder,
                "'?' follows the parentheses"
            );
        }

        return (true, TypeSizeSyntax.Read(_tokens, valueType, holder));
    }

    /// <summary>
    /// Known value type → property; lowercase unknown → likely a mistyped value type (ORM003, and no member);
    /// PascalCase → single reference (validated against the entity set → ORM002 if undefined).
    /// </summary>
    /// <param name="signature">The name and the type.</param>
    /// <param name="annotations">The annotations of the member.</param>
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
        var typeName = signature.ResolvedType;

        if (TypeMap.TryMap(signature.ValueType, out var clrType))
        {
            var declared = DeclarationAnnotations.Read(_tokens, annotations, target);

            ConstraintModel[] own = [.. declared.Constraints, .. block.OfTheMember().Constraints()];

            // A member of a custom scalar inherits its constraints, ahead of its own.
            ConstraintModel[] constraints =
            [
                .. signature.Scalar?.Constraints.Select(x =>
                    x with
                    {
                        Scalar = signature.Scalar.Name,
                    }
                ) ?? [],
                .. own,
            ];

            var ownType = ColumnTypes.Held(
                _tokens,
                declared.ColumnType,
                signature.ValueType,
                signature.Size,
                $"Member '{name}'"
            );

            var columnType =
                ColumnTypes.Of(_tokens, name, signature.Scalar, ownType, declared)
                ?? signature.Size?.ColumnType;

            var converted = signature.Scalar?.CSharp;

            var property = new PropertyModel(
                name,
                signature.ValueType,
                converted?.TypeName ?? clrType,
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
                ColumnType = columnType,
                Size = signature.Size,
                Alias = signature.Alias?.Alias,
                CSharp = converted,
                Scalar = signature.Scalar?.Name,
                Kept = declared.Stored?.Expression is { } computed
                    ? IndexComputation.Of(computed)
                    : null,
            };

            if (_judgesSizes)
            {
                var inheritedForOwnColumn = ownType is not null
                    ? signature.Scalar?.Constraints
                    : null;

                TypeSizeRules.Report(
                    _tokens,
                    property,
                    own,
                    inheritedForOwnColumn,
                    declared.ColumnType?.Location
                );
            }

            if (_judgesSizes || _refusesOneLength)
            {
                TypeSizeRules.ReportOneLength(_tokens, property.DslType, own);
            }

            return new ValueMember(property) { Indexes = declared.Indexes };
        }

        if (QualifiedTypeName.LooksLikeValueType(typeName))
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
                ReferenceType = typeName,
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
        )
        {
            Alias = signature.Alias?.Alias,
            KeyParts = signature.KeyParts,
            ByLocation = signature.ByLocation,
            AmbiguousCollectionOptions = signature.AmbiguousCollectionOptions,
            HasRemovedSharedForm = signature.HasRemovedSharedForm,
            DeleteRule = onReference.DeleteRule?.Rule ?? ForeignKeyDeleteRule.None,
            DeleteRuleLocation = onReference.DeleteRule?.Location,
            CheckTime = onReference.CheckedAtCommitLocation is null
                ? ForeignKeyCheckTime.Statement
                : ForeignKeyCheckTime.Commit,
            CheckTimeLocation = onReference.CheckedAtCommitLocation,
            ForeignKeyName = onReference.ForeignKeyName,
        };

        return new ReferenceMember(reference)
        {
            Indexes = onReference.Indexes,
            Constraints = onReference.Constraints,
        };
    }
}
