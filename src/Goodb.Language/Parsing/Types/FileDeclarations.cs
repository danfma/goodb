using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.Records;
using Goodb.SourceGeneration.Parsing.Sessions;
using Goodb.SourceGeneration.Schema;
using Goodb.SourceGeneration.Schema.Policies;

namespace Goodb.SourceGeneration.Parsing.Types;

/// <summary>What the name of a declaration is the name of.</summary>
internal enum DeclaredName
{
    Entity,
    Scalar,
    Trait,
    Function,
    Record,
}

/// <summary>A name that a file declares.</summary>
internal sealed record NamedDeclaration(DeclaredName Kind, string Name, LocationInfo Location)
{
    /// <summary>
    /// The declaration as its tokens say it, so that two files which declare one name can be told apart or not; null for
    /// what is no declaration of members and no scalar.
    /// </summary>
    public string? Shape { get; init; }

    /// <summary>What a declaration of members extends, as written.</summary>
    public EquatableArray<string> Extends { get; init; } = new([]);
}

/// <summary>An alias as a file declares it.</summary>
/// <param name="Name">The name that is given.</param>
/// <param name="Type">The type that it names, as written, or null for an alias that is not finished.</param>
/// <param name="IsOptional">Whether a <c>?</c> stands in the type.</param>
/// <param name="Location">Where the alias is named.</param>
internal sealed record AliasDeclaration(
    string Name,
    TypeReference? Type,
    bool IsOptional,
    LocationInfo Location
);

/// <summary>A scalar as a file declares it: what the session values (041) and the units (045) of the module need of it.</summary>
/// <param name="Name">The scalar.</param>
/// <param name="Base">The type it extends, as written.</param>
/// <param name="CSharp">What <c>@csharp</c> says, or null without one that the parser takes.</param>
/// <param name="Location">Where the scalar is named.</param>
internal sealed record ScalarDeclaration(
    string Name,
    string Base,
    DeclaredCSharpType? CSharp,
    LocationInfo Location
)
{
    /// <summary>Whether the parser refuses the <c>@csharp</c> of it, so that nothing is known of its C# type.</summary>
    public bool IsCSharpRefused { get; init; }
}

/// <summary>
/// The names that one file declares, read before any file of the module is: an alias may be declared after its use, and
/// in another file. What is wrong with how they are written is the parsers' to say.
/// </summary>
internal sealed record FileDeclarations(
    string FilePath,
    string ModuleName,
    EquatableArray<AliasDeclaration> Aliases,
    EquatableArray<NamedDeclaration> Named
)
{
    /// <summary>The session values that the file declares (041).</summary>
    public EquatableArray<SessionDeclaration> Sessions { get; init; } = new([]);

    /// <summary>The scalars of the file, which a session value and a parameter may be typed by (041, 045).</summary>
    public EquatableArray<ScalarDeclaration> Scalars { get; init; } = new([]);

    /// <summary>
    /// Every name that the file writes, with the module in front of it where one stands: what of other files may have to
    /// be read with this one (049). In the order of the names.
    /// </summary>
    public EquatableArray<string> Mentions { get; init; } = new([]);

    public static FileDeclarations Read(string filePath, string text)
    {
        var tokens = new TokenStream(filePath, text, []);
        var (moduleName, first) = ReadModule(tokens);
        var aliases = new List<AliasDeclaration>();
        var named = new List<NamedDeclaration>();
        var sessions = new List<SessionDeclaration>();
        var scalars = new List<ScalarDeclaration>();
        var depth = 0;

        // Those in front of the declaration that comes, which only a scalar is asked for.
        IReadOnlyList<Annotation> inFront = first;

        while (!tokens.IsAtEnd)
        {
            if (depth == 0 && AnnotationReader.StartsAnnotation(tokens.Current))
            {
                inFront = AnnotationReader.Read(tokens);
                continue;
            }

            var annotations = inFront;
            inFront = [];
            var kind = tokens.Current.Kind;

            if (kind is TokenKind.LeftBrace or TokenKind.LeftParen)
            {
                depth++;
            }
            else if (kind is TokenKind.RightBrace or TokenKind.RightParen)
            {
                depth = System.Math.Max(depth - 1, 0);
            }

            if (
                depth > 0
                || kind != TokenKind.Identifier
                || tokens.Peek.Kind != TokenKind.Identifier
            )
            {
                tokens.Advance();
                continue;
            }

            switch (tokens.Current.Text)
            {
                case "alias":
                    ReadAlias(tokens, aliases);
                    break;
                // A view is named and read as an entity is (099).
                case "entity" or "view":
                    ReadName(tokens, DeclaredName.Entity, named);
                    break;
                // What follows the word on the next line may be a declaration, and then the scalar has no name.
                case "scalar" when DeclarationStartsBelow(tokens):
                    tokens.Advance();
                    break;
                case "scalar":
                    ReadScalar(tokens, annotations, named, scalars);
                    break;
                case "session":
                    ReadSession(tokens, sessions);
                    break;
                case "trait":
                    ReadName(tokens, DeclaredName.Trait, named);
                    break;
                case var word when RecordWord.Is(word):
                    ReadName(tokens, DeclaredName.Record, named);
                    break;
                case "function":
                    ReadName(tokens, DeclaredName.Function, named);
                    break;
                default:
                    tokens.Advance();
                    break;
            }
        }

        return new FileDeclarations(
            filePath,
            moduleName,
            new EquatableArray<AliasDeclaration>([.. aliases]),
            new EquatableArray<NamedDeclaration>([.. named])
        )
        {
            Sessions = new EquatableArray<SessionDeclaration>([.. sessions]),
            Scalars = new EquatableArray<ScalarDeclaration>([.. scalars]),
            Mentions = MentionedIn(tokens.Tokens),
        };
    }

    private static EquatableArray<string> MentionedIn(IReadOnlyList<Token> tokens)
    {
        var mentions = new SortedSet<string>(System.StringComparer.Ordinal);

        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Kind != TokenKind.Identifier)
            {
                continue;
            }

            mentions.Add(tokens[i].Text);

            if (
                i + 2 < tokens.Count
                && tokens[i + 1].Kind == TokenKind.Dot
                && tokens[i + 2].Kind == TokenKind.Identifier
            )
            {
                mentions.Add(QualifiedTypeName.Join(tokens[i].Text, tokens[i + 2].Text));
            }
        }

        return new EquatableArray<string>([.. mentions]);
    }

    // As the parsers do, only the declaration that a file begins with names its module; without one, the annotations at
    // the top are of the first declaration.
    private static (string Name, List<Annotation> InFront) ReadModule(TokenStream tokens)
    {
        var annotations = AnnotationReader.Read(tokens);

        if (!tokens.IsKeyword("module"))
        {
            return (ModuleNames.UnnamedModule, annotations);
        }

        tokens.Advance();

        if (!SchemaStatementBoundary.StartsModuleName(tokens.Tokens, tokens.Position))
        {
            return (ModuleNames.UnnamedModule, []);
        }

        var name = tokens.Advance().Text;
        AnnotationReader.ReadOnSameLine(tokens);
        tokens.Accept(TokenKind.Semicolon);

        return (name, []);
    }

    private static void ReadAlias(TokenStream tokens, List<AliasDeclaration> aliases)
    {
        if (AliasSyntax.Read(tokens) is { } alias)
        {
            aliases.Add(
                new AliasDeclaration(
                    alias.Name.Text,
                    alias.Type,
                    alias.IsOptional,
                    tokens.LocationOf(alias.Name)
                )
            );
        }
    }

    private static bool DeclarationStartsBelow(TokenStream tokens) =>
        ItemEnd.IsNewLine(tokens.Current, tokens.Peek)
        && SchemaStatementBoundary.Instance.StartsStatement(
            tokens.Tokens,
            tokens.Position + 1,
            out _
        );

    // 'scalar Name extending Base …', with its annotations wherever the parser takes them. What is wrong with how it is
    // written is the parsers' to say.
    private static void ReadScalar(
        TokenStream tokens,
        IReadOnlyList<Annotation> inFront,
        List<NamedDeclaration> named,
        List<ScalarDeclaration> scalars
    )
    {
        ReadName(tokens, DeclaredName.Scalar, named);
        var scalar = named[named.Count - 1];
        var beforeBase = AnnotationReader.Read(tokens);

        if (!tokens.IsKeyword("extending") || tokens.Peek.Kind != TokenKind.Identifier)
        {
            return;
        }

        tokens.Advance();
        var baseType = tokens.AdvanceTypeName().Text;

        if (tokens.Current.Kind == TokenKind.LeftParen)
        {
            var open = tokens.Position + 1;
            tokens.Advance();
            tokens.SkipPastClosingParenthesis(open);
        }

        var after = AnnotationReader.ReadOnSameLine(tokens);

        var written = new LineAnnotations(inFront, [.. beforeBase, .. after])
            .All.Where(x => x.Name == AnnotationCatalog.CSharp)
            .ToList();

        // Judged as the parser does, which says what is wrong; what is said to these tokens is read by nobody.
        var csharp = DeclarationAnnotations
            .Read(tokens, written, new AnnotationTarget(DeclarationKind.Scalar, scalar.Name))
            .CSharp;

        scalars.Add(
            new ScalarDeclaration(scalar.Name, baseType, csharp, scalar.Location)
            {
                IsCSharpRefused = written.Count > 0 && csharp is null,
            }
        );
    }

    private static void ReadSession(TokenStream tokens, List<SessionDeclaration> sessions)
    {
        if (
            SessionSyntax.Read(tokens) is { } session
            && SessionDeclaration.Of(session, tokens) is { } declared
        )
        {
            sessions.Add(declared);
        }
    }

    // The tokens from what stands in front of the word at 'word' to the end of the body or of the statement.
    private static string ShapeOf(IReadOnlyList<Token> tokens, int word, DeclaredName kind)
    {
        var first = StartOfDeclaration(tokens, word);
        var braceDepth = 0;
        var parenDepth = 0;
        var shape = new System.Text.StringBuilder();

        for (var i = first; i < tokens.Count && tokens[i].Kind != TokenKind.EndOfFile; i++)
        {
            var token = tokens[i];
            var tokenKind = token.Kind;

            if (
                kind == DeclaredName.Scalar
                && i > word
                && braceDepth == 0
                && parenDepth == 0
                && ItemEnd.IsNewLine(tokens[i - 1], token)
                && !ContinuesScalarLine(tokens[i - 1], token)
            )
            {
                break;
            }

            if (tokenKind != TokenKind.Semicolon)
            {
                shape.Append(token.Text).Append('\u0001');
            }

            if (tokenKind == TokenKind.LeftBrace)
            {
                braceDepth++;
            }
            else if (tokenKind == TokenKind.RightBrace)
            {
                braceDepth--;
            }
            else if (tokenKind == TokenKind.LeftParen)
            {
                parenDepth++;
            }
            else if (tokenKind == TokenKind.RightParen && parenDepth > 0)
            {
                parenDepth--;
            }

            if (
                braceDepth == 0
                && parenDepth == 0
                && (
                    tokenKind == TokenKind.RightBrace
                    || (kind == DeclaredName.Scalar && tokenKind == TokenKind.Semicolon)
                )
            )
            {
                break;
            }
        }

        return shape.ToString();
    }

    // Walks back over 'abstract'/'external' and any preceding '@annotation(…)' chain that starts a leading line (or
    // follows ';' / '}'), without stealing trailing annotations from an earlier declaration line (090 Rule 7).
    private static int StartOfDeclaration(IReadOnlyList<Token> tokens, int word)
    {
        var at = word;

        if (
            at > 0
            && tokens[at - 1] is { Kind: TokenKind.Identifier, Text: "abstract" or "external" }
        )
        {
            at--;
        }

        while (at > 0)
        {
            var chainStart = StartOfAnnotationBefore(tokens, at);

            if (chainStart < 0)
            {
                break;
            }

            // Include any earlier annotations on the same line (e.g. '@a @b entity E').
            while (
                chainStart > 0
                && !ItemEnd.IsNewLine(tokens[chainStart - 1], tokens[chainStart])
                && StartOfAnnotationBefore(tokens, chainStart) is var earlier
                && earlier >= 0
            )
            {
                chainStart = earlier;
            }

            if (!StartsLeadingAnnotationLine(tokens, chainStart))
            {
                break;
            }

            at = chainStart;
        }

        return at;
    }

    private static int StartOfAnnotationBefore(IReadOnlyList<Token> tokens, int index)
    {
        var previous = index - 1;

        if (previous >= 0 && tokens[previous].Kind == TokenKind.RightParen)
        {
            var depth = 1;
            previous--;

            while (previous >= 0 && depth > 0)
            {
                if (tokens[previous].Kind == TokenKind.RightParen)
                {
                    depth++;
                }
                else if (tokens[previous].Kind == TokenKind.LeftParen)
                {
                    depth--;
                }

                previous--;
            }
        }

        if (
            previous >= 2
            && tokens[previous].Kind == TokenKind.Identifier
            && tokens[previous - 1].Kind == TokenKind.DoubleColon
            && tokens[previous - 2].Kind == TokenKind.Parameter
        )
        {
            return previous - 2;
        }

        if (previous >= 0 && tokens[previous].Kind == TokenKind.Parameter)
        {
            return previous;
        }

        return -1;
    }

    private static bool StartsLeadingAnnotationLine(IReadOnlyList<Token> tokens, int annotation) =>
        annotation == 0
        || tokens[annotation - 1].Kind is TokenKind.Semicolon or TokenKind.RightBrace
        || ItemEnd.IsNewLine(tokens[annotation - 1], tokens[annotation]);

    private static bool ContinuesScalarLine(Token previous, Token current) =>
        previous is { Kind: TokenKind.Identifier, Text: "extending" }
        || previous.Kind == TokenKind.Dot
        || current.Kind is TokenKind.LeftBrace or TokenKind.LeftParen or TokenKind.Dot
        || current is { Kind: TokenKind.Identifier, Text: "extending" };

    private static void ReadName(
        TokenStream tokens,
        DeclaredName kind,
        List<NamedDeclaration> named
    )
    {
        var word = tokens.Position;
        tokens.Advance(); // the word
        var name = tokens.Advance();

        named.Add(
            new NamedDeclaration(kind, name.Text, tokens.LocationOf(name))
            {
                Shape = kind == DeclaredName.Function ? null : ShapeOf(tokens.Tokens, word, kind),
                Extends = kind is DeclaredName.Entity or DeclaredName.Trait
                    ? ExtendedAfter(tokens)
                    : new EquatableArray<string>([]),
            }
        );
    }

    // The names after 'extending', which stands before the body; nothing is consumed.
    private static EquatableArray<string> ExtendedAfter(TokenStream tokens)
    {
        var all = tokens.Tokens;
        var at = tokens.Position;
        var depth = 0;

        for (; at < all.Count && all[at].Kind != TokenKind.EndOfFile; at++)
        {
            var kind = all[at].Kind;

            if (kind == TokenKind.LeftParen)
            {
                depth++;
            }
            else if (kind == TokenKind.RightParen)
            {
                depth--;
            }
            else if (depth == 0 && kind is TokenKind.LeftBrace or TokenKind.Semicolon)
            {
                return new EquatableArray<string>([]);
            }
            else if (depth == 0 && all[at].Text == "extending")
            {
                break;
            }
        }

        var extends = new List<string>();

        for (var i = at + 1; i < all.Count && all[i].Kind == TokenKind.Identifier; i++)
        {
            var written = all[i].Text;

            if (
                i + 2 < all.Count
                && all[i + 1].Kind == TokenKind.Dot
                && all[i + 2].Kind == TokenKind.Identifier
            )
            {
                i += 2;
                written = QualifiedTypeName.Join(written, all[i].Text);
            }

            extends.Add(written);

            if (i + 1 >= all.Count || all[i + 1].Kind != TokenKind.Comma)
            {
                break;
            }

            i++;
        }

        return new EquatableArray<string>([.. extends]);
    }
}
