using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing.Annotations;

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
    public static FileDeclarations Read(string filePath, string text)
    {
        var tokens = new TokenStream(filePath, text, []);
        var moduleName = ReadModule(tokens);
        var aliases = new List<AliasDeclaration>();
        var named = new List<NamedDeclaration>();
        var depth = 0;

        while (!tokens.IsAtEnd)
        {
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
                    ReadName(tokens, DeclaredName.Scalar, named);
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
        );
    }

    // As the parsers do, only the declaration that a file begins with names its module.
    private static string ReadModule(TokenStream tokens)
    {
        AnnotationReader.Read(tokens);

        if (!tokens.IsKeyword("module") || tokens.Peek.Kind != TokenKind.Identifier)
        {
            return ModuleNames.UnnamedModule;
        }

        tokens.Advance();

        return tokens.Advance().Text;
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
