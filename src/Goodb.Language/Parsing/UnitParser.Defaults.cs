using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>What follows the type of a parameter: the <c>= value</c> of when the caller leaves it out (100).</summary>
internal sealed partial class UnitParser
{
    private const string OptionalWord = "optional";

    // type ['?'] ['=' default]. The word 'optional' in front of the type was taken away, and is read to show the line.
    private QueryParameter? ParseParameterDeclaration(Token name, bool isOfQuery)
    {
        var removed = IsKeyword(OptionalWord) ? (Token?)Current : null;
        _pos += removed is null ? 0 : 1;
        var typeStart = _pos;

        if (ParseParameterType(name.Text) is not { } typed)
        {
            return null;
        }

        var written = TextBetween(typeStart, _pos - 1);
        var question = _tokens.GetRange(typeStart, _pos - typeStart).LastOrDefault(IsQuestion);
        var isRemoved = removed is not null;

        var parameter = WithDefault(
            name,
            typed with
            {
                MayBeMissing = typed.MayBeMissing || isRemoved,
                Default = isRemoved && isOfQuery ? ParameterDefault.Null : null,
            },
            written,
            isOfQuery
        );

        if (
            parameter.MayBeMissing
            && IsCollection(parameter)
            && !MayBeLeftOut(parameter, isOfQuery)
        )
        {
            return WithoutMissingCollection(name, parameter, removed ?? question);
        }

        if (removed is { } word)
        {
            RefuseOptionalWord(name, word, written, isOfQuery);
        }

        return parameter;
    }

    private QueryParameter WithDefault(
        Token name,
        QueryParameter parameter,
        string written,
        bool isOfQuery
    )
    {
        if (isOfQuery && parameter.MayBeMissing)
        {
            ExpectAtCursor("= " + ParameterDefault.NullWord);
        }

        return Current.Kind == TokenKind.Equals
            ? ParseDefault(name, parameter, written, isOfQuery)
            : parameter;
    }

    private static bool IsQuestion(Token token) => token.Kind == TokenKind.Question;

    private void RefuseOptionalWord(Token name, Token word, string written, bool isOfQuery)
    {
        var line = $"{name.Text}: {AsMissingType(written)}";

        _diagnostics.Add(
            Located(
                DiagnosticDescriptors.SyntaxError,
                word,
                $"'{OptionalWord}' is not written before a type; write '{(isOfQuery ? $"{line} = {ParameterDefault.NullWord}" : line)}'"
            )
        );
    }

    // The type as it is written, with the '?' that stands before the 'by' of a key.
    private static string AsMissingType(string written)
    {
        var type = written.Replace("?", string.Empty);
        var key = type.IndexOf(" by ", System.StringComparison.Ordinal);

        return key < 0 ? type + "?" : type.Insert(key, "?");
    }

    private static bool IsCollection(QueryParameter parameter) =>
        parameter.IsList
        || parameter.RecordCollection is not null
        || ValueCollectionType.Of(parameter.DslType) is not null;

    // Only the list that a filter of a query looks in, which is then left out with its filter (037, 100).
    private static bool MayBeLeftOut(QueryParameter parameter, bool isOfQuery) =>
        isOfQuery && IsListOfValues(parameter) && parameter.Default is { Literal: null };

    private static bool IsListOfValues(QueryParameter parameter) =>
        parameter is { IsList: true, Record: null };

    private QueryParameter WithoutMissingCollection(
        Token name,
        QueryParameter parameter,
        Token place
    )
    {
        // One without a C# type was refused where its type was read, but for a collection of a 'record' (048).
        if (parameter.ClrType.Length > 0 || parameter.Record is not null)
        {
            Report(LocationOf(place), DiagnosticDescriptors.MissingValueCollection, name.Text);
        }

        return parameter with
        {
            MayBeMissing = false,
            Default = null,
        };
    }

    // The current token is the '='.
    private QueryParameter ParseDefault(
        Token name,
        QueryParameter parameter,
        string written,
        bool isOfQuery
    )
    {
        _pos++;

        if (!isOfQuery)
        {
            // An argument that is forgotten would write a value, or take a filter away, and nobody would see it.
            _diagnostics.Add(Located(DiagnosticDescriptors.DefaultInMutation, name, name.Text));
            SkipDefault();

            return parameter;
        }

        if (IsAtCursor)
        {
            _cursor?.Takes(new ExpectedWords(DefaultWords(parameter)));
            _pos++;

            return parameter with
            {
                Default = parameter.MayBeMissing ? ParameterDefault.Null : ParameterDefault.Refused,
            };
        }

        var start = Current;
        var value = ReadDefault();

        if (value is null)
        {
            SkipDefault();

            return parameter with
            {
                Default = ParameterDefault.Refused,
            };
        }

        if (RefusalOf(value, name.Text, parameter, written) is { } refusal)
        {
            Report(
                value.Literal?.Location ?? LocationOf(start),
                DiagnosticDescriptors.SyntaxError,
                refusal
            );

            return parameter with
            {
                Default = ParameterDefault.Refused,
            };
        }

        return parameter with
        {
            Default = value,
        };
    }

    private static string[] DefaultWords(QueryParameter parameter) =>
        [
            .. parameter.MayBeMissing ? [ParameterDefault.NullWord] : System.Array.Empty<string>(),
            .. parameter is { DslType: "Bool", IsList: false, CSharp: null }
                ? ["true", "false"]
                : System.Array.Empty<string>(),
        ];

    // Null after reporting why there is none.
    private ParameterDefault? ReadDefault()
    {
        var first = Current;

        if (IsKeyword(ParameterDefault.NullWord))
        {
            _pos++;

            return ParameterDefault.Null;
        }

        if (first.Kind == TokenKind.String)
        {
            var text = DecodeText(first.Text);
            _pos++;

            return Of(LiteralKind.Text, text, first, first);
        }

        if (first is { Kind: TokenKind.Identifier, Text: "true" or "false" })
        {
            _pos++;

            return Of(LiteralKind.Boolean, first.Text, first, first);
        }

        var number = first.Kind == TokenKind.Minus ? Peek() : first;

        if (number.Kind == TokenKind.MalformedNumber)
        {
            Error(number.NotANumber);

            return null;
        }

        if (!number.IsNumber)
        {
            Error(
                "the default of a parameter is a number, a text, 'true', 'false' or 'null', "
                    + $"but found '{Describe(first)}'"
            );

            return null;
        }

        _pos += first.Kind == TokenKind.Minus ? 2 : 1;
        var sign = first.Kind == TokenKind.Minus ? "-" : string.Empty;

        return Of(LiteralKind.Number, sign + number.Text, first, number);
    }

    private ParameterDefault Of(LiteralKind kind, string text, Token first, Token last) =>
        new(
            new LiteralExpression(kind, text, TokenLocation.Between(_filePath, first, last)),
            _source.Substring(first.Start, last.Start + last.Length - first.Start)
        );

    // To the ',' or the ')' that ends the parameter.
    private void SkipDefault()
    {
        var depth = 0;

        while (Current.Kind is not (TokenKind.EndOfFile or TokenKind.LeftBrace))
        {
            if (depth == 0 && Current.Kind is TokenKind.Comma or TokenKind.RightParen)
            {
                return;
            }

            depth += Current.Kind switch
            {
                TokenKind.LeftParen => 1,
                TokenKind.RightParen => -1,
                _ => 0,
            };

            _pos++;
        }
    }

    // Why the value is no default of the parameter, or null where it is one.
    private static string? RefusalOf(
        ParameterDefault value,
        string name,
        QueryParameter parameter,
        string written
    )
    {
        // It takes neither a default nor the '?', and one with the '?' is told so (ORM333).
        if (IsCollection(parameter) && !IsListOfValues(parameter))
        {
            return parameter.MayBeMissing
                ? null
                : $"a parameter of type '{written}' takes no default; leave out '= {value.Written}'";
        }

        if (value.Literal is not { } literal)
        {
            return parameter.MayBeMissing
                ? null
                : $"'null' needs a type that may be missing; write '{name}: {AsMissingType(written)} = null'";
        }

        // One of a type that is none was reported.
        if (parameter.ClrType.Length == 0 && parameter.EntityTypeLocation is null)
        {
            return null;
        }

        var type = GoodbType.From(parameter.DslType);

        var takesLiteral =
            !IsCollection(parameter)
            && parameter is { EntityTypeLocation: null, CSharp: null }
            && (type.IsNumeric || type.IsText || type == GoodbType.Bool);

        if (!takesLiteral)
        {
            return parameter.MayBeMissing
                ? $"a parameter of type '{written}' takes only 'null' as its default"
                : $"a parameter of type '{written}' takes no default; one of '{AsMissingType(written)}' takes 'null'";
        }

        return IsConstantOf(literal, type)
            ? null
            : $"{value.Written} is not a value of type '{type.Name}'";
    }

    // Whether C# holds the literal as a constant of the type. It rounds a Decimal without a word, so that is asked here.
    private static bool IsConstantOf(LiteralExpression literal, GoodbType type) =>
        literal.Kind switch
        {
            LiteralKind.Boolean => type == GoodbType.Bool,
            LiteralKind.Text => type.IsText && LiteralTypes.IsValueOf(literal.Text, true, type),
            _ => type.IsNumeric
                && LiteralTypes.Fits(literal.Text, type)
                && (type != GoodbType.Decimal || DecimalLiteral.IsExact(literal.Text)),
        };
}
