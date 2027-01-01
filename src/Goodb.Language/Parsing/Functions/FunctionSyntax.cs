using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Parsing.TypeExtensions;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing.Functions;

/// <summary>
/// Reads <c>function := 'function' name '(' parameters? ')' ':' type '?'? columnType? '=' target (',' target)* ';'</c>
/// (042), where a parameter is <c>name ':' type '?'? columnType?</c> and <c>columnType</c> is
/// <c>@postgres::column_type("…")</c> (062), or the same with a body in place of the targets (103), whose result may have
/// no type; and reports what cannot be used of it. Without a type before <c>'='</c> the function gives nothing (110).
/// </summary>
internal sealed class FunctionSyntax
{
    private readonly TokenStream _tokens;
    private readonly ModuleNames _names;
    private readonly bool _inBlock;
    private readonly bool _isMigration;

    // What a function of the database takes and one that is written here does not, which is known only at the body.
    private readonly List<(LocationInfo At, string Problem)> _ofTheDatabaseAlone = [];

    private string _function = string.Empty;
    private bool _isBroken;

    private FunctionSyntax(TokenStream tokens, ModuleNames names, bool inBlock, bool isMigration)
    {
        _tokens = tokens;
        _names = names;
        _inBlock = inBlock;
        _isMigration = isMigration;
    }

    private string? BodyRefusal { get; init; }

    private Token? Start { get; init; }

    // The type that what is read is a member of, if it is one (106).
    private ExtendedType? Extends { get; init; }

    private string Title => WrittenFunction.TitleOf(_function, Extends);

    /// <summary>
    /// Reads the declaration at the word <c>function</c>, or returns null after reporting that it has no name. One that
    /// is refused is still given, marked as broken.
    /// </summary>
    /// <param name="tokens">The tokens, at the word.</param>
    /// <param name="names">What the names of the module mean.</param>
    /// <param name="inBlock">Whether it is read inside a block.</param>
    /// <param name="isMigration">
    /// Whether a migration says it. One that was applied is not written again, so it may keep a name that a schema is refused (#338).
    /// </param>
    /// <param name="bodyRefusal">Why a body is not written here, or null where it is.</param>
    /// <param name="start">Where its declaration starts, if an annotation stands before the word (111).</param>
    public static FunctionDeclaration? Read(
        TokenStream tokens,
        ModuleNames names,
        bool inBlock = false,
        bool isMigration = false,
        string? bodyRefusal = null,
        Token? start = null
    ) =>
        new FunctionSyntax(tokens, names, inBlock, isMigration)
        {
            BodyRefusal = bodyRefusal,
            Start = start,
        }.Read();

    /// <summary>
    /// Reads <c>name (':' type '?'?)? body</c> of an <c>extension</c> (106), which is a function of <c>this</c>, or
    /// returns null after reporting that it has no body.
    /// </summary>
    public static WrittenFunction? ReadMember(
        TokenStream tokens,
        ModuleNames names,
        ExtendedType type
    ) =>
        new FunctionSyntax(tokens, names, inBlock: true, isMigration: false)
        {
            Extends = type,
        }.ReadMember(type);

    private WrittenFunction? ReadMember(ExtendedType type)
    {
        var name = _tokens.Advance();
        var location = _tokens.LocationOf(name);
        _function = type.Name + "." + name.Text;
        _tokens.Said?.Declare(name, NameKind.ComputedMember);

        if (_tokens.Current.Kind == TokenKind.LeftParen)
        {
            Refuse(location, "a computed member takes no parameters; write a function");
            SkipParameters();
        }

        var result =
            _tokens.Current.Kind == TokenKind.Colon && !_tokens.StartsNewLine
                ? ReadResultType()
                : null;

        var kept = ReadKept(name.Text, type);

        if (_tokens.Current.Kind == TokenKind.Equals)
        {
            Refuse(
                location,
                "a computed member has a body, in which a function of the database is called, as in '{ name(this) }'"
            );

            _tokens.SkipRestOfLine();

            return null;
        }

        if (!StartsBody())
        {
            _tokens.Error($"expected '{{' and the body of the member '{name.Text}'");
            _tokens.SkipRestOfLine();

            return null;
        }

        // A row is no value, so it is no parameter either.
        var member = ReadWritten(
            type.HasRows
                ? []
                :
                [
                    new FunctionParameter(
                        WrittenFunction.This,
                        type.Base,
                        TakesNull: false,
                        ColumnType: null
                    ),
                ],
            result,
            location
        );

        _tokens.Covered(name, name);
        _tokens.Said?.EndUnit();

        return member with
        {
            Kept = kept,
        };
    }

    // What '@stored' and the '@column' beside it say (116), after the name of a member or after its type.
    private KeptMember? ReadKept(string member, ExtendedType type)
    {
        var target = new AnnotationTarget(DeclarationKind.ComputedMember, member);
        var annotations = AnnotationReader.ReadForMember(_tokens);
        var declared = DeclarationAnnotations.Read(_tokens, annotations, target);

        if (declared.ColumnType is { } columnType)
        {
            Refuse(columnType.Location, ColumnTypeOfABody("a computed member"));
        }

        if (declared.Stored is { } stored)
        {
            if (!type.HasRows)
            {
                RefuseKept(
                    stored.Location,
                    "it is of a value and not of a row, so no table has it"
                );

                return null;
            }

            return new KeptMember(declared.Column, stored.Location);
        }

        var named = annotations.FirstOrDefault(x => x.Name == AnnotationCatalog.Column);

        if (declared.Column is not null && named is not null)
        {
            RefuseKept(
                named.Location,
                "'@column' names the column of a member that the database keeps; write '@stored' beside it"
            );
        }

        return null;
    }

    private void RefuseKept(LocationInfo location, string problem) =>
        Refuse(DiagnosticDescriptors.InvalidStoredMember, location, _function, problem);

    private void SkipParameters()
    {
        var open = _tokens.Position + 1;
        _tokens.Advance();
        _tokens.SkipPastClosingParenthesis(open);
    }

    private FunctionDeclaration? Read()
    {
        var first = _tokens.Advance(); // 'function'

        if (
            _tokens.Current.Kind != TokenKind.Identifier
            || (_tokens.StartsNewLine && _tokens.StartsStatement())
        )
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
        var hasParameters = ReadParameters(parameters);
        var givesNothing = hasParameters && _tokens.Current.Kind == TokenKind.Equals;
        var result = hasParameters && !givesNothing && !StartsBody() ? ReadResult() : null;

        if (givesNothing && _isMigration)
        {
            Refuse(
                location,
                "it is declared without a type, so it gives nothing, and no line of a migration calls it; call it in a 'sql' block, which needs no declaration"
            );
        }

        var declaration =
            hasParameters && StartsBody()
                ? FunctionDeclaration.For(ReadWritten(parameters, result, location))
                : FunctionDeclaration.For(
                    ReadOfTheDatabase(parameters, result, givesNothing, location)
                );

        _tokens.Said?.Declare(
            nameToken,
            declaration.Written is null ? NameKind.DatabaseFunction : NameKind.WrittenFunction
        );

        _tokens.Covered(nameToken, Start ?? first);
        _tokens.Said?.EndUnit();

        return declaration;
    }

    private bool StartsBody() => _tokens.Current.Kind == TokenKind.LeftBrace;

    private DatabaseFunction ReadOfTheDatabase(
        List<FunctionParameter> parameters,
        FunctionResult? result,
        bool givesNothing,
        LocationInfo location
    )
    {
        var targets = new List<FunctionTarget>();

        if (result is null && !givesNothing)
        {
            _isBroken = true;
            SkipUnfinished();
        }
        else
        {
            ReadTargets(targets, location);
        }

        return new DatabaseFunction(
            _function,
            new EquatableArray<FunctionParameter>([.. parameters]),
            result?.DslType ?? string.Empty,
            result?.CanBeNull ?? false,
            new EquatableArray<FunctionTarget>([.. targets]),
            location
        )
        {
            IsBroken = _isBroken,
            ResultColumnType = result?.ColumnType,
        };
    }

    // With the body that follows on the line, whose lines would be read as declarations.
    private void SkipUnfinished()
    {
        if (HasBodyOnTheLine())
        {
            _tokens.SkipRestOfLine();
        }
        else
        {
            _tokens.SkipUnfinished();
        }
    }

    private bool HasBodyOnTheLine()
    {
        var line = _tokens.Previous.EndLine;

        for (var i = 0; _tokens.PeekAt(i) is { Kind: not TokenKind.EndOfFile } token; i++)
        {
            if (ItemEnd.IsBelow(token, line) || _tokens.StartsItemAtOffset(i))
            {
                return false;
            }

            if (token.Kind == TokenKind.LeftBrace)
            {
                return true;
            }
        }

        return false;
    }

    private WrittenFunction ReadWritten(
        List<FunctionParameter> parameters,
        FunctionResult? result,
        LocationInfo location
    )
    {
        if (BodyRefusal is { } refusal)
        {
            Refuse(location, refusal);
        }

        foreach (var (at, problem) in _ofTheDatabaseAlone)
        {
            Refuse(at, problem);
        }

        var body = FunctionBodySyntax.Read(_tokens, _names, Title, parameters, Extends);

        return new WrittenFunction(
            _function,
            new EquatableArray<FunctionParameter>([.. parameters]),
            result is null ? null : new DeclaredResult(result.DslType, result.CanBeNull),
            body.Lets,
            body.Result,
            location
        )
        {
            IsBroken = _isBroken || body.IsBroken,
            Extends = Extends,
        };
    }

    private void CheckName(LocationInfo location)
    {
        if (AggregateFunctions.IsName(_function))
        {
            Refuse(DiagnosticDescriptors.FunctionNamedAsAggregate, location, _function);

            return;
        }

        var holder =
            _function == LanguageFunctions.Library ? "it is the library of the language"
            : ClauseWords.Contains(_function) || _function is "true" or "false" or "null" or "not"
                ? "it is a word of the language"
            : _names.Resolve(_function) is not AliasMeaning.None ? "an 'alias' of the module has it"
            : null;

        if (holder is not null)
        {
            Refuse(
                DiagnosticDescriptors.FunctionNameTaken,
                location,
                _function,
                "a function",
                holder
            );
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
            if (
                _tokens.Current.Kind != TokenKind.Identifier
                || (
                    _tokens.StartsNewLine
                    && _tokens.StartsStatement()
                    && _tokens.Peek.Kind != TokenKind.Colon
                )
            )
            {
                _tokens.Error("expected the name of a parameter");
                return false;
            }

            var name = _tokens.Advance();
            _tokens.Said?.Introduce(name, NameKind.Parameter);

            if (FunctionBodySyntax.RefusalOfName(name.Text, _names) is { } refusal)
            {
                _ofTheDatabaseAlone.Add(
                    (_tokens.LocationOf(name), $"no parameter is named '{name.Text}': {refusal}")
                );
            }

            if (!_tokens.Expect(TokenKind.Colon, "':' after the name of the parameter"))
            {
                return false;
            }

            var typeAt = _tokens.LocationOf(_tokens.Current);

            if (
                ReadType($"parameter '{name.Text}'", takesCollection: true)
                is not var (type, takesNull)
            )
            {
                return false;
            }

            var columnType = ReadColumnType(
                name.Text,
                type,
                $"Parameter '{name.Text}' of function '{_function}'",
                inParentheses: true
            );

            if (columnType is not null)
            {
                _ofTheDatabaseAlone.Add((typeAt, ColumnTypeOfABody($"parameter '{name.Text}'")));
            }

            if (ValueCollectionType.Of(type) is not null)
            {
                _ofTheDatabaseAlone.Add(
                    (
                        typeAt,
                        $"parameter '{name.Text}' is a collection, which only a function of the database takes"
                    )
                );
            }

            _tokens.Covered(name, name);
            _tokens.Said?.Describe(name, takesNull ? type + "?" : type);

            if (parameters.Any(x => x.Name == name.Text))
            {
                Refuse(_tokens.LocationOf(name), $"parameter '{name.Text}' is declared twice");
            }

            parameters.Add(new FunctionParameter(name.Text, type, takesNull, columnType));

            if (!_tokens.Accept(TokenKind.Comma) && _tokens.Current.Kind != TokenKind.RightParen)
            {
                _tokens.Error("expected ',' or ')' after the parameter");
                return false;
            }
        }

        return true;
    }

    // Nothing is sent to a function that is written here, so nothing of it has a type of PostgreSQL.
    private static string ColumnTypeOfABody(string what) =>
        $"{what} has '@postgres::column_type', which is of a function of the database alone";

    private FunctionResult? ReadResultType()
    {
        if (!_tokens.Expect(TokenKind.Colon, "':' and the type of the result"))
        {
            return null;
        }

        return ReadType("the result", takesCollection: false) is var (type, canBeNull)
            ? new FunctionResult(type, canBeNull, ColumnType: null)
            : null;
    }

    private FunctionResult? ReadResult()
    {
        var typeAt = _tokens.LocationOf(_tokens.Peek);

        if (ReadResultType() is not { } result)
        {
            return null;
        }

        var columnType = ReadColumnType(
            _function,
            result.DslType,
            $"The result of function '{_function}'",
            inParentheses: false
        );

        if (columnType is not null)
        {
            _ofTheDatabaseAlone.Add((typeAt, ColumnTypeOfABody("the result")));
        }

        return result with
        {
            ColumnType = columnType,
        };
    }

    // The '@postgres::column_type' after the type of a parameter or of the result, with the rules of a member (044).
    // Inside '( … )', a new line never ends anything (Rule 4); on the result, annotations stand on its line (Rule 7).
    private DatabaseColumnType? ReadColumnType(
        string declaration,
        string dslType,
        string holder,
        bool inParentheses
    )
    {
        var annotations = inParentheses
            ? AnnotationReader.ReadForMember(_tokens)
            : AnnotationReader.ReadOnSameLine(_tokens);

        if (annotations.Count == 0)
        {
            return null;
        }

        var target = new AnnotationTarget(DeclarationKind.FunctionValue, declaration);
        var declared = DeclarationAnnotations.Read(_tokens, annotations, target);

        // A type that is no type has been refused, and says nothing of the column.
        return TypeMap.TryMap(dslType, out _) || ValueCollectionType.Of(dslType) is not null
            ? ColumnTypes.Held(_tokens, declared.ColumnType, dslType, size: null, holder)
            : null;
    }

    // Null when the text cannot be read further; a type that cannot be used is refused and read past.
    private (string DslType, bool CanBeNull)? ReadType(string what, bool takesCollection)
    {
        var first = _tokens.Current;

        if (_tokens.IsAtCursor)
        {
            var place = takesCollection ? TypePlace.FunctionParameter : TypePlace.FunctionResult;
            _tokens.Asked?.Takes(new ExpectedType(place, []));
        }

        if (
            first.Kind != TokenKind.Identifier
            || (_tokens.StartsNewLine && _tokens.StartsStatement())
        )
        {
            _tokens.Error($"expected the type of {what}");
            return null;
        }

        var location = _tokens.LocationOf(first);

        if (ReadWrittenType(first, what, location, takesCollection) is not { } written)
        {
            return null;
        }

        var isOptional = _tokens.Accept(TokenKind.Question);

        var name = CheckedType(written, what, takesCollection, isOptional, location);

        return (name, isOptional);
    }

    // The type as written, or what an 'alias' of the module stands for.
    private TypeReference? ReadWrittenType(
        Token first,
        string what,
        LocationInfo location,
        bool takesCollection
    )
    {
        if (CollectionSyntax.StartsAt(_tokens))
        {
            var collection = CollectionSyntax.Read(
                _tokens,
                readsOptional: true,
                takesCollection ? TypePlace.FunctionElement : TypePlace.FunctionResult
            );

            if (collection is { IsOptional: true })
            {
                Refuse(location, $"{what} is a collection, whose values take no '?'");
            }

            if (collection is null)
            {
                return null;
            }

            ReportAmbiguousType(collection.Element);

            if (collection.Key is { } key)
            {
                ReportAmbiguousType(key);
            }

            return Resolved(collection.ToTypeReference());
        }

        // With the module in front of it, where one is written (049).
        var written = _tokens.AdvanceTypeName();
        _tokens.Said?.Type(written);
        ReportAmbiguousType(written);

        TypeSizeSyntax.Refuse(
            _tokens,
            $"'{written.Text}' of a function",
            "the size is of a column, and a parameter or a result has none"
        );

        var meaning = _names.Resolve(written.Text);
        _isBroken |= meaning is AliasMeaning.Broken;

        return meaning switch
        {
            AliasMeaning.OfType alias => new TypeReference(alias.Type),
            AliasMeaning.OfCollection alias => alias.Collection,
            _ => new TypeReference(written.Text),
        };
    }

    // A type that several other modules declare under one name (049).
    private void ReportAmbiguousType(Token written)
    {
        var ambiguous = _names.AmbiguousTypes.FirstOrDefault(x => x.Written == written.Text);

        if (ambiguous is null)
        {
            return;
        }

        _isBroken = true;
        _tokens.Report(
            AmbiguousName.ToldOfType(
                _tokens.LocationOf(written),
                _function,
                ambiguous.Written,
                ambiguous.Modules
            )
        );
    }

    private TypeReference Resolved(TypeReference collection) =>
        collection with
        {
            Name = TypeInside(collection.Name),
            KeyType = collection.KeyType is { } key ? TypeInside(key) : null,
        };

    // An alias of a collection stays as written: a collection takes none, and is refused by that name.
    private string TypeInside(string written)
    {
        var meaning = _names.Resolve(written);
        _isBroken |= meaning is AliasMeaning.Broken;

        return meaning is AliasMeaning.OfType alias ? alias.Type : written;
    }

    // What a broken 'alias' stands for is reported where it is declared, and an ambiguous name where it is read.
    private bool IsReportedElsewhere(TypeReference written) =>
        IsAmbiguous(written.Name)
        || _names.Resolve(written.Name) is AliasMeaning.Broken
        || (
            written.KeyType is { } key
            && (IsAmbiguous(key) || _names.Resolve(key) is AliasMeaning.Broken)
        );

    private bool IsAmbiguous(string written) =>
        _names.AmbiguousTypes.Any(x => x.Written == written);

    // The name of the type, after refusing one that a function cannot take or give.
    private string CheckedType(
        TypeReference written,
        string what,
        bool takesCollection,
        bool isOptional,
        LocationInfo location
    )
    {
        if (!written.IsCollection)
        {
            if (!IsReportedElsewhere(written) && !TypeMap.TryMap(written.Name, out _))
            {
                Refuse(
                    location,
                    _names.ScalarNamed(written.Name) is { } scalar
                        ? $"{what} is of the scalar '{scalar.Name}', and a function takes and gives value types alone; write '{scalar.Base}', which '{scalar.Name}' extends: a value of the scalar is one, and needs no 'as'"
                        : $"{what} is not of a value type; the value types are {TypeMap.ValueTypes}"
                );
            }

            return written.Name;
        }

        var values = ValueCollectionType.Of(written);

        var problem =
            !takesCollection ? $"{what} is one value, not a collection"
            : values is null && !IsReportedElsewhere(written) ? $"{what} is no collection of values"
            : isOptional ? $"{what} is a collection, which takes no '?'"
            : null;

        if (problem is not null)
        {
            Refuse(location, problem);
        }

        return values?.Name ?? written.Name;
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
        } while (AcceptNextTarget());

        _tokens.EndsItem(inBlock: _inBlock, startsNext: _tokens.StartsItem);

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

    private bool AcceptNextTarget()
    {
        if (_tokens.Current.Kind != TokenKind.Comma)
        {
            return false;
        }

        if (_inBlock && !StartsTargetAfterComma())
        {
            return false;
        }

        _tokens.Advance();

        return true;
    }

    private bool StartsTargetAfterComma() =>
        _tokens.Peek.Kind is TokenKind.String or TokenKind.Cursor
        || (
            _tokens.Peek.Kind == TokenKind.Identifier
            && _tokens.PeekAt(2).Kind == TokenKind.DoubleColon
            && !_tokens.StartsItemAtOffset(1)
        );

    private bool ReadTarget(List<FunctionTarget> targets)
    {
        var prefix = ReadPrefix();
        var database = prefix is { } written ? DatabaseName.Named(written.Text) : null;

        if (prefix is { } unknown && database is null)
        {
            Refuse(
                DiagnosticDescriptors.UnknownDatabase,
                _tokens.LocationOf(unknown),
                unknown.Text,
                DatabaseName.Listed()
            );
        }

        if (prefix is { } known && database is not null)
        {
            _tokens.Said?.Word(known, NameKind.Database);
        }

        if (_tokens.Current.Kind != TokenKind.String)
        {
            _tokens.Error("expected the name of the function in the database, between quotes");
            return false;
        }

        var text = _tokens.Advance();

        var read = DatabaseFunctionName.Read(TextLiteral.DecodeSchema(text.Text), out var problem);

        if (read is not { } name)
        {
            Refuse(_tokens.LocationOf(text), problem!);
        }
        else if (database is { HasSchemas: false } schemaless && name.Schema is not null)
        {
            Refuse(
                _tokens.LocationOf(text),
                $"'{schemaless.Value}' has no schemas; write the name alone"
            );
        }
        // The name of an unknown database is of no database, and ORM380 has said so.
        else if (prefix is null || database is not null)
        {
            var target = new FunctionTarget(database, name);
            targets.Add(target);

            if ((name.LimitOfPostgreSql ?? SyntaxFormProblem(target)) is { } refusal)
            {
                _tokens.ReportLimitOfPostgreSql(
                    DiagnosticDescriptors.InvalidFunctionDeclaration,
                    _tokens.LocationOf(text),
                    Title,
                    refusal
                );
            }
        }

        return true;
    }

    private string? SyntaxFormProblem(FunctionTarget target) =>
        _isMigration ? null : PostgreSqlSyntaxForms.ProblemOf(target);

    // The word of 'database::', if one is written.
    private Token? ReadPrefix()
    {
        if (_tokens.IsAtCursor)
        {
            _tokens.Asked?.Takes(
                new ExpectedWords([.. DatabaseName.All.Select(x => x.Value + "::")])
            );
        }

        if (
            _tokens.Current.Kind != TokenKind.Identifier
            || _tokens.Peek.Kind != TokenKind.DoubleColon
            || _tokens.StartsItem()
        )
        {
            return null;
        }

        var written = _tokens.Advance();
        _tokens.Advance(); // '::'

        return written;
    }

    private void Refuse(LocationInfo location, string problem) =>
        Refuse(DiagnosticDescriptors.InvalidFunctionDeclaration, location, Title, problem);

    private void Refuse(
        DiagnosticDescriptor descriptor,
        LocationInfo location,
        params string[] arguments
    )
    {
        _isBroken = true;
        _tokens.Report(descriptor, location, arguments);
    }

    private sealed record FunctionResult(
        string DslType,
        bool CanBeNull,
        DatabaseColumnType? ColumnType
    );
}
