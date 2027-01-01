using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Parsing.TypeExtensions;
using Goodb.SourceGeneration.Parsing.Types;

namespace Goodb.SourceGeneration.Parsing.Functions;

/// <summary>
/// Reads <c>body := '{' ('let' name '=' expression)* expression '}'</c> of a function (103), and reports what cannot be
/// used of it. Whatever is wrong inside, what follows the body is read.
/// </summary>
internal sealed class FunctionBodySyntax
{
    private readonly TokenStream _tokens;
    private readonly ModuleNames _module;
    private readonly string _title;
    private readonly ExtendedType? _extends;
    private readonly IReadOnlyList<FunctionParameter> _parameters;
    private readonly HashSet<string> _parameterNames;
    private readonly NamesInScope _names = new();
    private readonly List<FunctionLet> _lets = [];
    private bool _isBroken;

    private FunctionBodySyntax(
        TokenStream tokens,
        ModuleNames module,
        string title,
        IReadOnlyList<FunctionParameter> parameters,
        ExtendedType? extends
    )
    {
        _extends = extends;
        _tokens = tokens;
        _module = module;
        _title = title;
        _parameters = parameters;
        _parameterNames = [.. parameters.Select(x => x.Name)];
        _names.Reserve(module.Functions);

        if (extends is { HasRows: true })
        {
            _names.Introduce(
                new ScopedName(WrittenFunction.This, NameOrigin.Row, Location: null, extends.Name)
            );
        }
    }

    // The title where it starts no sentence.
    private string TitleInside => char.ToLowerInvariant(_title[0]) + _title.Substring(1);

    private string ReadsQuery => $"{_title} reads a query";

    /// <summary>Reads the body at its <c>{</c>, and goes on after its <c>}</c>.</summary>
    /// <param name="tokens">The tokens, at the <c>{</c>.</param>
    /// <param name="module">What the names of the module mean.</param>
    /// <param name="title">What a message calls the function.</param>
    /// <param name="parameters">What the body reads.</param>
    /// <param name="extends">The type that it computes a member of (106), or null for a function.</param>
    public static FunctionBody Read(
        TokenStream tokens,
        ModuleNames module,
        string title,
        IReadOnlyList<FunctionParameter> parameters,
        ExtendedType? extends
    ) => new FunctionBodySyntax(tokens, module, title, parameters, extends).Read();

    /// <summary>Why a parameter or a <c>let</c> of a body cannot have the name, or <see langword="null"/>.</summary>
    public static string? RefusalOfName(string name, ModuleNames module) =>
        name is "true" or "false" or "null" ? "it is a value of the language"
        : name == "not" ? "it is read as an operator before a value"
        : ReservedNames.OfLanguage(name) is { } language ? language
        : name == "let" ? "it starts a 'let'"
        : module.Functions.Contains(name) ? NamesInScope.TakenByFunction
        : null;

    private FunctionBody Read()
    {
        var open = _tokens.Position;
        _tokens.Advance(); // '{'

        if (_tokens.Asked is { } cursor)
        {
            cursor.Scope = () => new CursorScope(_names.Snapshot(), DeclaredParameters(), []);
        }

        var result = ReadLets() ? ReadResult() : null;
        SkipPastBody(open);

        return new FunctionBody(
            new EquatableArray<FunctionLet>([.. _lets]),
            result,
            _isBroken || result is null
        );
    }

    private List<QueryParameter> DeclaredParameters() =>
        [
            .. _parameters.Select(x => new QueryParameter(x.Name, x.DslType, ClrType: string.Empty)
            {
                Scalar = _extends?.Scalar,
            }),
        ];

    private bool ReadLets()
    {
        while (StartsLet())
        {
            if (!ReadLet())
            {
                return false;
            }
        }

        return true;
    }

    private bool StartsLet() => _tokens.IsKeyword("let");

    private bool ReadLet()
    {
        var first = _tokens.Advance(); // 'let'

        if (_tokens.Current.Kind != TokenKind.Identifier)
        {
            _tokens.Error(
                $"expected a name after 'let' but found '{TokenStream.Describe(_tokens.Current)}'"
            );

            return false;
        }

        var name = _tokens.Advance();
        CheckName(name);
        _tokens.Said?.Declare(name, NameKind.Let);

        if (!_tokens.Expect(TokenKind.Equals, "'=' after the name of a 'let'"))
        {
            return false;
        }

        if (ReadValue() is not { } value)
        {
            return false;
        }

        _tokens.Covered(name, first);
        var location = _tokens.LocationOf(name);
        _lets.Add(new FunctionLet(name.Text, value, location));
        _names.Introduce(new ScopedName(name.Text, NameOrigin.Let, location) { Value = value });

        return _tokens.EndsItem(inBlock: true, startsNext: () => true);
    }

    private void CheckName(Token name)
    {
        var refusal =
            RefusalOfName(name.Text, _module)
            ?? (
                _parameterNames.Contains(name.Text) ? "a parameter of the function has it"
                : _names.TakenBecause(name.Text) is null ? null
                : "another 'let' of the function has it"
            );

        if (refusal is not null)
        {
            Refuse(_tokens.LocationOf(name), $"no 'let' is named '{name.Text}': {refusal}");
        }
    }

    private Expression? ReadResult()
    {
        if (_tokens.Current.Kind == TokenKind.RightBrace)
        {
            _tokens.Error(
                "expected the value of the function, an expression without a name, before '}'"
            );

            return null;
        }

        if (_tokens.IsAtCursor)
        {
            _tokens.Asked?.Expects(new ExpectedWords(["let"]));
        }

        if (_tokens.IsKeyword("return") && !IsOneWord())
        {
            Refuse(
                _tokens.LocationOf(_tokens.Current),
                "a body has no 'return'; its last expression is the result"
            );

            return null;
        }

        if (ReadValue() is not { } result)
        {
            return null;
        }

        if (!_tokens.EndsItem(inBlock: true, startsNext: () => false))
        {
            return null;
        }

        if (_tokens.Current.Kind != TokenKind.RightBrace)
        {
            _tokens.Error(
                "expected '}': one expression, the result, ends the body, and what is before it has a name, as in 'let name = …'"
            );

            return null;
        }

        return result;
    }

    private bool IsOneWord() =>
        _tokens.Peek.Kind
            is not (
                TokenKind.Identifier
                or TokenKind.LeftParen
                or TokenKind.Number
                or TokenKind.String
            )
        || ItemEnd.IsNewLine(_tokens.Current, _tokens.Peek);

    private Expression? ReadValue()
    {
        if (StartsQuery())
        {
            _tokens.Report(
                DiagnosticDescriptors.FunctionBodyOnlyComputes,
                _tokens.LocationOf(_tokens.Current),
                ReadsQuery
            );

            return null;
        }

        var first = _tokens.Position;

        var value = _tokens.ReadComputation(
            _parameterNames,
            _names,
            _module,
            new NestedQueryRefusal(
                DiagnosticDescriptors.FunctionBodyOnlyComputes,
                ReadsQuery,
                $"{_title} aggregates the rows of a query"
            ),
            () => _isBroken = true
        );

        RefusePrefixedNames(first);
        SayNames(value);

        return value;
    }

    // '@name', as a parameter was once written.
    private void RefusePrefixedNames(int first)
    {
        for (var i = first; i < _tokens.Position; i++)
        {
            if (_tokens.Tokens[i] is not { Kind: TokenKind.Parameter } prefixed)
            {
                continue;
            }

            _isBroken = true;

            _tokens.Report(
                DiagnosticDescriptors.PrefixedName,
                _tokens.LocationOf(prefixed),
                prefixed.Text
            );
        }
    }

    private bool StartsQuery() =>
        _tokens.IsKeyword("from")
        && _tokens.Peek.Kind == TokenKind.Identifier
        && _tokens.PeekAt(2) is { Kind: TokenKind.Identifier, Text: "in" };

    // Those of a unit are said by its planner, which a body has none of.
    private void SayNames(Expression? value)
    {
        if (_tokens.Said is not { } said || value is null)
        {
            return;
        }

        foreach (var name in value.DescendantsAndSelf().OfType<NameExpression>())
        {
            said.Use(name.Segments[0].Text, name.Segments[0].Location, _names);
        }
    }

    // Past the '}' that closes the body, or before the declaration that follows one that was not closed.
    private void SkipPastBody(int open)
    {
        var depth = Depth(open);

        while (!_tokens.IsAtEnd && depth > 0)
        {
            if (_tokens.StartsNewLine && _tokens.StartsStatement())
            {
                _isBroken = true;
                _tokens.Error($"expected '}}' to close the body of {TitleInside}");

                return;
            }

            depth += Step(_tokens.Advance());
        }

        if (depth > 0)
        {
            _isBroken = true;
            _tokens.Error($"expected '}}' to close the body of {TitleInside}");
        }
    }

    // How many '{' are open where the reading stopped.
    private int Depth(int open)
    {
        var depth = 0;

        for (var i = open; i < _tokens.Position; i++)
        {
            depth += Step(_tokens.Tokens[i]);
        }

        return depth;
    }

    private static int Step(Token token) =>
        token.Kind switch
        {
            TokenKind.LeftBrace => 1,
            TokenKind.RightBrace => -1,
            _ => 0,
        };

    private void Refuse(LocationInfo location, string problem)
    {
        _isBroken = true;

        _tokens.Report(DiagnosticDescriptors.InvalidFunctionDeclaration, location, _title, problem);
    }
}

/// <summary>What was read of a body.</summary>
/// <param name="Lets">Its names, in order.</param>
/// <param name="Result">Its result, or null when it was not read.</param>
/// <param name="IsBroken">Whether something of it was refused.</param>
internal readonly record struct FunctionBody(
    EquatableArray<FunctionLet> Lets,
    Expression? Result,
    bool IsBroken
);
