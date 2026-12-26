using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing.Functions;

/// <summary>
/// Reads <c>function := 'function' name '(' parameters? ')' ':' type '?'? '=' target (',' target)* ';'</c> (042), and
/// reports what cannot be used of it.
/// </summary>
internal sealed class FunctionSyntax
{
    private readonly TokenStream _tokens;
    private readonly ModuleNames _names;

    private string _function = string.Empty;
    private bool _isBroken;

    private FunctionSyntax(TokenStream tokens, ModuleNames names)
    {
        _tokens = tokens;
        _names = names;
    }

    /// <summary>
    /// Reads the declaration at the word <c>function</c>, or returns null after reporting that it has no name. One that
    /// is refused is still given, marked as broken.
    /// </summary>
    public static DatabaseFunction? Read(TokenStream tokens, ModuleNames names) =>
        new FunctionSyntax(tokens, names).Read();

    private DatabaseFunction? Read()
    {
        _tokens.Advance(); // 'function'

        if (_tokens.Current.Kind != TokenKind.Identifier)
        {
            _tokens.Error("expected a name after 'function'");
            _tokens.SkipUnfinished();

            return null;
        }

        var nameToken = _tokens.Advance();
        _function = nameToken.Text;
        var location = _tokens.LocationOf(nameToken);
        CheckName(location);

        var parameters = new List<FunctionParameter>();
        var targets = new List<FunctionTarget>();
        var result = (DslType: string.Empty, CanBeNull: false);

        if (ReadParameters(parameters) && ReadResult(out result))
        {
            ReadTargets(targets, location);
        }
        else
        {
            _isBroken = true;
            _tokens.SkipUnfinished();
        }

        return new DatabaseFunction(
            _function,
            new EquatableArray<FunctionParameter>([.. parameters]),
            result.DslType,
            result.CanBeNull,
            new EquatableArray<FunctionTarget>([.. targets]),
            location
        )
        {
            IsBroken = _isBroken,
        };
    }

    private void CheckName(LocationInfo location)
    {
        var holder =
            _function == NativeFunction.Now.Library ? "it is the library of the language"
            : ClauseWords.Contains(_function) || _function is "true" or "false" or "null" or "not"
                ? "it is a word of the language"
            : _names.Resolve(_function) is not AliasMeaning.None ? "an 'alias' of the module has it"
            : null;

        if (holder is not null)
        {
            Refuse(DiagnosticDescriptors.FunctionNameTaken, location, _function, holder);
        }
    }

    private bool ReadParameters(List<FunctionParameter> parameters)
    {
        if (!_tokens.Expect(TokenKind.LeftParen, "'(' after the name of the function"))
        {
            return false;
        }

        while (!_tokens.Accept(TokenKind.RightParen))
        {
            if (_tokens.Current.Kind != TokenKind.Identifier)
            {
                _tokens.Error("expected the name of a parameter");
                return false;
            }

            var name = _tokens.Advance();

            if (!_tokens.Expect(TokenKind.Colon, "':' after the name of the parameter"))
            {
                return false;
            }

            if (
                ReadType($"parameter '{name.Text}'", takesCollection: true)
                is not var (type, takesNull)
            )
            {
                return false;
            }

            if (parameters.Any(x => x.Name == name.Text))
            {
                Refuse(_tokens.LocationOf(name), $"parameter '{name.Text}' is declared twice");
            }

            parameters.Add(new FunctionParameter(name.Text, type, takesNull));

            if (!_tokens.Accept(TokenKind.Comma) && _tokens.Current.Kind != TokenKind.RightParen)
            {
                _tokens.Error("expected ',' or ')' after the parameter");
                return false;
            }
        }

        return true;
    }

    private bool ReadResult(out (string DslType, bool CanBeNull) result)
    {
        result = (string.Empty, false);

        if (
            !_tokens.Expect(TokenKind.Colon, "':' and the type of the result")
            || ReadType("the result", takesCollection: false) is not var (type, canBeNull)
        )
        {
            return false;
        }

        result = (type, canBeNull);

        return true;
    }

    // Null when the text cannot be read further; a type that cannot be used is refused and read past.
    private (string DslType, bool CanBeNull)? ReadType(string what, bool takesCollection)
    {
        var first = _tokens.Current;

        if (first.Kind != TokenKind.Identifier)
        {
            _tokens.Error($"expected the type of {what}");
            return null;
        }

        TypeReference written;

        if (CollectionSyntax.StartsAt(_tokens))
        {
            if (CollectionSyntax.Read(_tokens, readsOptional: true) is not { } collection)
            {
                return null;
            }

            written = collection.ToTypeReference();
        }
        else
        {
            _tokens.Advance();

            switch (_names.Resolve(first.Text))
            {
                case AliasMeaning.OfType alias:
                    written = new TypeReference(alias.Type);
                    break;
                case AliasMeaning.OfCollection alias:
                    written = alias.Collection;
                    break;
                case AliasMeaning.Broken:
                    _isBroken = true;
                    written = new TypeReference(first.Text);
                    break;
                default:
                    written = new TypeReference(first.Text);
                    break;
            }
        }

        var isOptional = _tokens.Accept(TokenKind.Question);
        var location = _tokens.LocationOf(first);

        if (!written.IsCollection)
        {
            if (!_isBroken && !TypeMap.TryMap(written.Name, out _))
            {
                Refuse(location, $"{what} is not of a value type such as 'String' or 'Int'");
            }

            return (written.Name, isOptional);
        }

        var values = ValueCollectionType.Of(
            written.KeyType is null
                ? $"{written.Kind}<{written.Name}>"
                : $"{written.Kind}<{written.KeyType}, {written.Name}>"
        );

        if (!takesCollection)
        {
            Refuse(location, $"{what} is one value, not a collection");
        }
        else if (values is null)
        {
            Refuse(location, $"{what} is no collection of values");
        }
        else if (isOptional)
        {
            Refuse(location, $"{what} is a collection, which takes no '?'");
        }

        return (values?.Name ?? written.Name, isOptional);
    }

    private void ReadTargets(List<FunctionTarget> targets, LocationInfo location)
    {
        if (!_tokens.Expect(TokenKind.Equals, "'=' and the name in the database"))
        {
            _isBroken = true;
            _tokens.SkipUnfinished();

            return;
        }

        do
        {
            if (!ReadTarget(targets))
            {
                _isBroken = true;
                _tokens.SkipUnfinished();

                return;
            }
        } while (_tokens.Accept(TokenKind.Comma));

        _tokens.Expect(TokenKind.Semicolon, "';' after the function");

        if (targets.Count > 1 && targets.Any(x => x.Database is null))
        {
            Refuse(
                location,
                "give one name for every database, or each name with its database, as 'postgres::\"…\"'"
            );
        }
        else if (targets.GroupBy(x => x.Database).Any(x => x.Count() > 1))
        {
            Refuse(location, "a database is named twice");
        }
    }

    private bool ReadTarget(List<FunctionTarget> targets)
    {
        string? database = null;

        if (
            _tokens.Current.Kind == TokenKind.Identifier
            && _tokens.Peek.Kind == TokenKind.DoubleColon
        )
        {
            var written = _tokens.Advance();
            _tokens.Advance(); // '::'
            database = written.Text;

            if (!DatabaseNames.Has(database))
            {
                Refuse(
                    _tokens.LocationOf(written),
                    $"'{database}' is no database; write '{DatabaseNames.PostgreSql}' or '{DatabaseNames.Sqlite}'"
                );
            }
        }

        if (_tokens.Current.Kind != TokenKind.String)
        {
            _tokens.Error("expected the name of the function in the database, between quotes");
            return false;
        }

        var text = _tokens.Advance();

        if (
            !DatabaseFunctionName.TryFrom(
                TextLiteral.DecodeSchema(text.Text),
                out var name,
                out var problem
            )
        )
        {
            Refuse(_tokens.LocationOf(text), problem);
        }
        else if (database == DatabaseNames.Sqlite && name.Schema is not null)
        {
            Refuse(_tokens.LocationOf(text), "SQLite has no schemas; write the name alone");
        }
        else
        {
            targets.Add(new FunctionTarget(database, name));
        }

        return true;
    }

    private void Refuse(LocationInfo location, string problem) =>
        Refuse(DiagnosticDescriptors.InvalidFunctionDeclaration, location, _function, problem);

    private void Refuse(
        DiagnosticDescriptor descriptor,
        LocationInfo location,
        params string[] arguments
    )
    {
        _isBroken = true;
        _tokens.Report(descriptor, location, arguments);
    }
}
