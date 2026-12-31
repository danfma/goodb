using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing.Annotations;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// What an <c>external view</c> does not take of what an entity does (099, <c>ORM688</c>): a schema and a migration read
/// its body as that of an entity, and ask this of it.
/// </summary>
internal static class ExternalViewRules
{
    private const string Rules = "rules";

    private static readonly string Primary = AnnotationCatalog.NameOf(ConstraintKind.Primary);

    public static void RefuseBases(TokenStream tokens, Token view, IReadOnlyList<string> bases)
    {
        if (bases.Count > 0)
        {
            Refuse(
                tokens,
                view,
                $"'{view.Text}' is an external view, which extends nothing; write the members of "
                    + $"{string.Join(" and ", bases.Select(x => $"'{x}'"))} in it"
            );
        }
    }

    /// <summary>Refuses what stands in the body and is no column: a key, a rule, and a collection of other rows.</summary>
    /// <param name="tokens">The tokens, which stand after the body.</param>
    /// <param name="view">The name of the view.</param>
    /// <param name="from">Where the body starts.</param>
    /// <param name="references">The members that name entities.</param>
    public static void RefuseBody(
        TokenStream tokens,
        string view,
        int from,
        IEnumerable<ReferenceModel> references
    )
    {
        foreach (var reference in references.Where(x => x.Kind != ReferenceKind.Ref))
        {
            tokens.Report(
                DiagnosticDescriptors.InvalidView,
                reference.NameLocation ?? reference.TargetLocation,
                $"'{view}' is an external view, whose members are columns, and '{reference.Name}' has none; "
                    + $"read '{reference.TargetAsWritten}' in a query"
            );
        }

        // A body that is still being written is told as such, and not as one that is empty.
        if (from == tokens.Position - 1 && tokens.Tokens[from].Kind == TokenKind.RightBrace)
        {
            tokens.Report(
                DiagnosticDescriptors.InvalidView,
                tokens.LocationOf(tokens.Tokens[from]),
                $"'{view}' is an external view without a member; declare the columns that are read of it"
            );
        }

        RefuseWords(tokens, view, from);
    }

    private static void RefuseWords(TokenStream tokens, string view, int from)
    {
        for (var at = from; at < tokens.Position; at++)
        {
            var token = tokens.Tokens[at];

            if (
                token is { Kind: TokenKind.Identifier, Text: Rules }
                && tokens.Tokens[at + 1].Kind == TokenKind.LeftBrace
            )
            {
                Refuse(tokens, token, WithoutRules(view, Rules, KeyOf(tokens, at)));

                return;
            }

            if (token.Kind == TokenKind.Parameter && !IsTaken(token, tokens.Tokens, at))
            {
                Refuse(tokens, token, Refused(view, token.Text, MemberBefore(tokens, from, at)));
            }
        }
    }

    // The member that an annotation stands on: the last name before it with a ':'.
    private static string? MemberBefore(TokenStream tokens, int from, int annotation)
    {
        for (var at = annotation - 1; at >= from; at--)
        {
            if (
                tokens.Tokens[at].Kind == TokenKind.Identifier
                && tokens.Tokens[at + 1].Kind == TokenKind.Colon
            )
            {
                return tokens.Tokens[at].Text;
            }
        }

        return null;
    }

    private static bool IsTaken(Token annotation, IReadOnlyList<Token> tokens, int at) =>
        NameOf(annotation.Text) == AnnotationCatalog.Column
        || (
            tokens[at + 1].Kind == TokenKind.DoubleColon
            && tokens[System.Math.Min(at + 2, tokens.Count - 1)].Text
                == AnnotationCatalog.ColumnType
        );

    private static string Refused(string view, string annotation, string? member)
    {
        var name = NameOf(annotation);

        if (name == Primary)
        {
            return WithoutRules(view, $"@{name}", member);
        }

        return
            AnnotationCatalog.Find(name)?.Constraint is not null || name == AnnotationCatalog.Index
            ? WithoutRules(view, $"@{name}", key: null)
            : $"'{view}' is an external view, whose members take '@column' and '@postgres::column_type' alone; "
                + $"remove '@{name}'";
    }

    private static string WithoutRules(string view, string refused, string? key) =>
        $"'{view}' is an external view, which has no key and no rules; remove '{refused}'"
        + (key is null ? string.Empty : $", and read by '{key}' with a query that compares it");

    // The first member of the 'primary' of a 'rules' block, or null without one.
    private static string? KeyOf(TokenStream tokens, int rules)
    {
        for (var at = rules; at + 2 < tokens.Position; at++)
        {
            if (
                tokens.Tokens[at].Kind == TokenKind.Identifier
                && tokens.Tokens[at].Text == Primary
                && tokens.Tokens[at + 1].Kind == TokenKind.LeftParen
                && tokens.Tokens[at + 2].Kind == TokenKind.Identifier
            )
            {
                return tokens.Tokens[at + 2].Text;
            }
        }

        return null;
    }

    private static string NameOf(string annotation) => annotation.TrimStart('@');

    private static void Refuse(TokenStream tokens, Token at, string message) =>
        tokens.Report(DiagnosticDescriptors.InvalidView, tokens.LocationOf(at), message);
}
