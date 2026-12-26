using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing.Annotations;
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
}

/// <summary>A name that a file declares.</summary>
internal sealed record NamedDeclaration(DeclaredName Kind, string Name, LocationInfo Location);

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
                case "entity":
                    ReadName(tokens, DeclaredName.Entity, named);
                    break;
                case "scalar":
                    inFront = ReadScalar(tokens, annotations, named, scalars);
                    break;
                case "session":
                    ReadSession(tokens, sessions);
                    break;
                case "trait":
                    ReadName(tokens, DeclaredName.Trait, named);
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
        };
    }

    // As the parsers do, only the declaration that a file begins with names its module; without one, the annotations at
    // the top are of the first declaration.
    private static (string Name, List<Annotation> InFront) ReadModule(TokenStream tokens)
    {
        var annotations = AnnotationReader.Read(tokens);

        if (!tokens.IsKeyword("module") || tokens.Peek.Kind != TokenKind.Identifier)
        {
            return (ModuleNames.UnnamedModule, annotations);
        }

        tokens.Advance();

        return (tokens.Advance().Text, []);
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

    // 'scalar Name extending Base …', with its annotations wherever the parser takes them. What is wrong with how it is
    // written is the parsers' to say. Returns those of the declaration after it, where the ';' between them is missing.
    private static List<Annotation> ReadScalar(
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
            return [];
        }

        tokens.Advance();
        var baseType = tokens.Advance().Text;
        var (after, next) = LineAnnotations.ReadFollowing(tokens);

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

        return next;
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

    private static void ReadName(
        TokenStream tokens,
        DeclaredName kind,
        List<NamedDeclaration> named
    )
    {
        tokens.Advance(); // the word
        var name = tokens.Advance();
        named.Add(new NamedDeclaration(kind, name.Text, tokens.LocationOf(name)));
    }
}
