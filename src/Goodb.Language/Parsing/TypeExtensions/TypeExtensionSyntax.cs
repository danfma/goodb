using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.DatabaseExtensions;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing.TypeExtensions;

/// <summary>
/// Reads <c>extension := 'extension' type '{' (name (':' type '?'?)? body)* '}'</c> (106), where a body is that of a
/// function (103), and reports what cannot be used of it.
/// </summary>
internal sealed class TypeExtensionSyntax
{
    private readonly TokenStream _tokens;
    private readonly ModuleNames _names;

    private TypeExtensionSyntax(TokenStream tokens, ModuleNames names)
    {
        _tokens = tokens;
        _names = names;
    }

    /// <summary>
    /// Whether the members of a type are declared here: an extension of the database (043) has no <c>{</c>, and its name
    /// no module.
    /// </summary>
    public static bool StartsAt(TokenStream tokens) =>
        Starts(tokens.Current, tokens.Peek, tokens.PeekAt(2));

    /// <summary>The same, of a word and the two tokens that follow it.</summary>
    public static bool Starts(Token first, Token second, Token third) =>
        first is { Kind: TokenKind.Identifier, Text: ExtensionWord.Keyword }
        && (
            second.Kind == TokenKind.Cursor
            || second.Kind == TokenKind.Identifier
                && third.Kind is TokenKind.LeftBrace or TokenKind.Dot or TokenKind.LeftAngle
        );

    /// <summary>
    /// Reads the declaration where <see cref="StartsAt"/> holds, or returns null after reporting that it has no members
    /// to read.
    /// </summary>
    public static TypeExtension? Read(TokenStream tokens, ModuleNames names) =>
        new TypeExtensionSyntax(tokens, names).Read();

    private TypeExtension? Read()
    {
        _tokens.Advance(); // 'extension'

        if (_tokens.IsAtCursor)
        {
            _tokens.Asked?.Takes(new ExpectedType(TypePlace.Extension, []));
        }

        if (_tokens.Current.Kind != TokenKind.Identifier)
        {
            _tokens.Error("expected the type that is extended");
            _tokens.SkipUnfinished();

            return null;
        }

        var type = ReadType();

        if (!_tokens.Expect(TokenKind.LeftBrace, "'{' and the members of the extension"))
        {
            _tokens.SkipUnfinished();

            return null;
        }

        var members = ReadMembers(type);

        return type.IsUsable
            ? new TypeExtension(type.Extended, new EquatableArray<WrittenFunction>([.. members]))
            : null;
    }

    private (ExtendedType Extended, bool IsUsable) ReadType()
    {
        if (CollectionSyntax.StartsAt(_tokens))
        {
            var at = _tokens.LocationOf(_tokens.Current);
            var name = _tokens.Current.Text;

            CollectionSyntax.Read(_tokens, readsOptional: true, TypePlace.Extension);
            Refuse(at, name, "a collection has no members of its own; write a function");

            return (new ExtendedType(name, name, IsScalar: false, at), false);
        }

        var written = _tokens.AdvanceTypeName();
        var location = _tokens.LocationOf(written);
        _tokens.Said?.Type(written);

        var meant = _names.Resolve(written.Text) is AliasMeaning.OfType alias
            ? alias.Type
            : written.Text;

        var own = QualifiedTypeName.Parse(meant).Name;

        if (ValueCollectionType.Of(meant) is null && TypeMap.TryMap(meant, out _))
        {
            return (new ExtendedType(own, meant, IsScalar: false, location), true);
        }

        if (_names.ScalarNamed(meant) is { } scalar)
        {
            return (new ExtendedType(own, scalar.Base, IsScalar: true, location), true);
        }

        RefuseType(written.Text, meant, location);

        return (new ExtendedType(own, meant, IsScalar: false, location), false);
    }

    private void RefuseType(string written, string meant, LocationInfo location)
    {
        var isToldElsewhere =
            _names.RefusedScalars.Contains(meant) || _names.Resolve(written) is AliasMeaning.Broken;

        if (isToldElsewhere)
        {
            return;
        }

        if (_names.AmbiguousTypes.FirstOrDefault(x => x.Written == written) is { } ambiguous)
        {
            _tokens.Report(
                AmbiguousName.ToldOfType(location, written, ambiguous.Written, ambiguous.Modules)
            );

            return;
        }

        if (_names.Resolve(written) is AliasMeaning.OfCollection)
        {
            Refuse(location, written, "a collection has no members of its own; write a function");

            return;
        }

        if (HasRows(meant))
        {
            _tokens.Report(
                DiagnosticDescriptors.UnsupportedForm,
                location,
                $"'{written}' has rows, and an extension is of a value type or of a scalar for now; write a function of its members"
            );

            return;
        }

        Refuse(
            location,
            written,
            _names.Records.Contains(meant)
                ? "a 'record' has no computed members; write a function"
                : $"an extension is of a scalar or of a value type, which are {TypeMap.ValueTypes}"
        );
    }

    private bool HasRows(string type) =>
        _names.Entities.Contains(type)
        || _names.Entities.Contains(QualifiedTypeName.Parse(type).Name)
        || _names.Traits.Contains(type);

    private List<WrittenFunction> ReadMembers((ExtendedType Extended, bool IsUsable) type)
    {
        var members = new List<WrittenFunction>();

        while (!_tokens.Accept(TokenKind.RightBrace))
        {
            if (_tokens.IsAtEnd || _tokens.StartsNewLine && _tokens.StartsStatement())
            {
                _tokens.Error($"expected '}}' to close the extension of '{type.Extended.Name}'");

                break;
            }

            if (_tokens.Accept(TokenKind.Semicolon))
            {
                continue;
            }

            if (_tokens.Current.Kind != TokenKind.Identifier)
            {
                _tokens.Error(
                    $"expected the name of a member but found '{TokenStream.Describe(_tokens.Current)}'"
                );

                _tokens.SkipRestOfLine();

                continue;
            }

            if (FunctionSyntax.ReadMember(_tokens, _names, type.Extended) is { } member)
            {
                members.Add(member);
            }
        }

        return members;
    }

    private void Refuse(LocationInfo location, string type, string problem) =>
        _tokens.Report(
            DiagnosticDescriptors.InvalidFunctionDeclaration,
            location,
            $"Extension of '{type}'",
            problem
        );
}
