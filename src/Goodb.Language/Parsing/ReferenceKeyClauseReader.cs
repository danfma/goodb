using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// Reads the <c>by (…)</c> reference key clause (086) and diagnoses the removed <c>Target(part: member)</c> form
/// (<c>ORM105</c>) with completion expectations at each cursor position inside the clause.
/// </summary>
internal sealed class ReferenceKeyClauseReader(TokenStream tokens)
{
    public (EquatableArray<ReferenceByPart> KeyParts, bool TrailingQuestion) ReadByClause(
        Token name,
        Token type,
        string resolvedTarget,
        string owner,
        bool isNullable
    )
    {
        var byToken = tokens.Advance(); // 'by'
        var byLocation = tokens.LocationOf(byToken);
        var reference = new WrittenMember(owner, name.Text);

        if (tokens.Current.Kind != TokenKind.LeftParen)
        {
            ReportInvalidBy(
                name.Text,
                type.Text,
                byLocation,
                "parentheses are required after 'by', as in 'by (code)'"
            );

            SkipBrokenByWithoutParens();

            return (default, ConsumeTrailingQuestion(name.Text, type));
        }

        tokens.Advance(); // '('
        var opened = tokens.Position;

        if (tokens.IsAtCursor)
        {
            tokens.Asked?.Takes(
                new ExpectedReferenceKeyPart(
                    reference,
                    resolvedTarget,
                    [],
                    ReferenceKeyPartPosition.TargetPart
                )
            );
        }

        if (tokens.Accept(TokenKind.RightParen))
        {
            if (!tokens.HasCursorSince(opened))
            {
                ReportInvalidBy(
                    name.Text,
                    type.Text,
                    byLocation,
                    "no key part stands between the parentheses"
                );
            }

            return (default, ConsumeTrailingQuestion(name.Text, type));
        }

        var (parts, completed) = ReadKeyParts(
            new ByClauseContext(reference, resolvedTarget, owner, isNullable, [])
        );

        FinishByParentheses(name.Text, type.Text, opened, completed);

        return (parts, ConsumeTrailingQuestion(name.Text, type));
    }

    public void RefuseByOnNonReference(
        string member,
        string target,
        string reason = "'by (…)' is only valid on a reference to an entity, not a value type"
    )
    {
        var location = tokens.LocationOf(tokens.Advance()); // 'by'

        if (tokens.Accept(TokenKind.LeftParen))
        {
            tokens.SkipPastClosingParenthesis(tokens.Position);
        }
        else
        {
            SkipBrokenByWithoutParens();
        }

        ReportInvalidBy(member, target, location, reason);
    }

    /// <summary>
    /// Reads removed <c>Target(part: member)[?]</c> syntax and reports <c>ORM105</c>, or defers to
    /// <see cref="SchemaValidator"/> when every name is a collection option so <c>Order(owner: id)</c> keeps
    /// <c>ORM300</c> while <c>Shelf(owner: owner)</c> gets <c>ORM105</c>.
    /// </summary>
    public (
        EquatableArray<SharedPart> AmbiguousCollectionOptions,
        bool TrailingQuestion,
        bool ReportedRemoved
    ) ReadRemovedSharedParts(string memberName, Token type, bool isNullable)
    {
        var openLocation = tokens.LocationOf(tokens.Current);
        var written = CollectionOptionsReader.ReadShared(tokens);
        var trailingQuestion = tokens.Accept(TokenKind.Question);
        var optional = isNullable || trailingQuestion;

        if (written is null)
        {
            return (default, trailingQuestion, ReportedRemoved: true);
        }

        var (pairs, allSimple) = ReadSimplePairs(written);

        if (written.Count > 0 && !optional && written.All(x => CollectionOptions.IsOption(x.Name)))
        {
            if (allSimple)
            {
                return (new EquatableArray<SharedPart>([.. pairs]), trailingQuestion, false);
            }

            tokens.Report(
                DiagnosticDescriptors.InvalidCollectionOption,
                written[0].Location,
                CollectionOptions.RefusalOf(memberName)
            );

            return (default, trailingQuestion, ReportedRemoved: false);
        }

        var (oldForm, newForm) = allSimple
            ? FormatRemovedSharedForm(type.Text, isNullable, trailingQuestion, pairs)
            : FormatRemovedWrittenForm(type.Text, isNullable, trailingQuestion, written);

        tokens.Report(
            DiagnosticDescriptors.RemovedDeclarationSyntax,
            openLocation,
            $"'{oldForm}'",
            $"'{newForm}' (listing every part of the target key; tooling/convert-annotations rewrites it)"
        );

        return (default, trailingQuestion, ReportedRemoved: true);
    }

    private (EquatableArray<ReferenceByPart> Parts, bool Completed) ReadKeyParts(
        ByClauseContext context
    )
    {
        do
        {
            if (!TryReadKeyPart(context))
            {
                return (new EquatableArray<ReferenceByPart>([.. context.Parts]), false);
            }
        } while (tokens.Accept(TokenKind.Comma));

        return (new EquatableArray<ReferenceByPart>([.. context.Parts]), true);
    }

    private void FinishByParentheses(string member, string target, int opened, bool completed)
    {
        if (!completed)
        {
            tokens.SkipPastClosingParenthesis(opened);

            return;
        }

        if (!tokens.Accept(TokenKind.RightParen))
        {
            if (!tokens.HasCursorSince(opened))
            {
                ReportInvalidBy(
                    member,
                    target,
                    tokens.LocationOf(tokens.Current),
                    $"expected ')' to close 'by (' but found '{TokenStream.Describe(tokens.Current)}'"
                );
            }

            tokens.SkipPastClosingParenthesis(opened);
        }
    }

    private bool TryReadKeyPart(ByClauseContext context)
    {
        if (tokens.IsAtCursor)
        {
            tokens.Asked?.Takes(
                new ExpectedReferenceKeyPart(
                    context.Reference,
                    context.ResolvedTarget,
                    context.Parts,
                    ReferenceKeyPartPosition.TargetPart
                )
            );

            tokens.Advance();

            return true;
        }

        if (ReadPartName(context) is not var (partText, partLocation))
        {
            return false;
        }

        if (tokens.IsAtCursor)
        {
            tokens.Asked?.Takes(
                new ExpectedReferenceKeyPart(
                    context.Reference,
                    context.ResolvedTarget,
                    context.Parts,
                    ReferenceKeyPartPosition.AfterPart
                )
                {
                    Part = partText,
                    IsOptional = context.IsNullable,
                }
            );

            tokens.Advance();

            return true;
        }

        var shared = ReadSharedModifier(context, partText, partLocation);

        if (!shared.Continue)
        {
            return false;
        }

        if (!shared.IsCursorStop)
        {
            context.Parts.Add(
                new ReferenceByPart(
                    partText,
                    shared.SharedWith,
                    partLocation,
                    shared.SharedLocation
                )
                {
                    RefusedAt = shared.RefusedAt,
                }
            );
        }

        return true;
    }

    // Reads either a bare target member (`code`) or a dotted target reference part (`enrollment.id`).
    private (string Name, LocationInfo Location)? ReadPartName(ByClauseContext context)
    {
        if (tokens.Current.Kind != TokenKind.Identifier)
        {
            ReportInvalidBy(
                context.Reference.Name,
                context.ResolvedTarget,
                tokens.LocationOf(tokens.Current),
                $"expected a member of '{context.ResolvedTarget}' in 'by (…)'"
            );

            return null;
        }

        var partToken = tokens.Advance();
        var partLocation = tokens.LocationOf(partToken);
        tokens.Said?.MemberOf(context.ResolvedTarget, partLocation, partToken.Text);

        if (!tokens.Accept(TokenKind.Dot))
        {
            return (partToken.Text, partLocation);
        }

        if (tokens.IsAtCursor)
        {
            tokens.Asked?.Takes(
                new ExpectedReferenceKeyPart(
                    context.Reference,
                    context.ResolvedTarget,
                    context.Parts,
                    ReferenceKeyPartPosition.DottedPart
                )
                {
                    Part = partToken.Text,
                }
            );
        }

        if (tokens.Current.Kind != TokenKind.Identifier)
        {
            ReportInvalidBy(
                context.Reference.Name,
                context.ResolvedTarget,
                tokens.LocationOf(tokens.Current),
                $"expected a part name after '{partToken.Text}.' in 'by (…)'"
            );

            return null;
        }

        var subToken = tokens.Advance();

        tokens.Said?.ReferencePartOf(
            context.ResolvedTarget,
            partToken.Text,
            tokens.LocationOf(subToken),
            subToken.Text
        );

        return ($"{partToken.Text}.{subToken.Text}", partLocation);
    }

    // Reads optional `shared [with ownerMember]` after a target key part in `by (…)`.
    private SharedModifierResult ReadSharedModifier(
        ByClauseContext context,
        string partText,
        LocationInfo partLocation
    )
    {
        if (tokens.IsKeyword("shared"))
        {
            return ReadAfterSharedKeyword(context, partText, partLocation);
        }

        if (tokens.IsKeyword("with"))
        {
            ReportInvalidBy(
                context.Reference.Name,
                context.ResolvedTarget,
                tokens.LocationOf(tokens.Current),
                $"expected 'shared' before 'with', as in '{partText} shared with member'"
            );

            return SharedModifierResult.Failed;
        }

        if (tokens.Current.Kind is not (TokenKind.Comma or TokenKind.RightParen))
        {
            ReportInvalidBy(
                context.Reference.Name,
                context.ResolvedTarget,
                tokens.LocationOf(tokens.Current),
                $"unexpected '{TokenStream.Describe(tokens.Current)}' after '{partText}' in 'by (…)'"
            );

            return SharedModifierResult.Failed;
        }

        return SharedModifierResult.Own;
    }

    private SharedModifierResult ReadAfterSharedKeyword(
        ByClauseContext context,
        string partText,
        LocationInfo partLocation
    )
    {
        var sharedLocation = tokens.LocationOf(tokens.Advance());

        if (tokens.IsAtCursor)
        {
            tokens.Asked?.Takes(
                new ExpectedReferenceKeyPart(
                    context.Reference,
                    context.ResolvedTarget,
                    context.Parts,
                    ReferenceKeyPartPosition.AfterShared
                )
                {
                    Part = partText,
                }
            );

            tokens.Advance();

            return SharedModifierResult.CursorStop;
        }

        if (tokens.IsKeyword("with"))
        {
            return ReadWithOwnerMember(context, partText);
        }

        if (PartName.PartOf(partText) is not null)
        {
            ReportInvalidBy(
                context.Reference.Name,
                context.ResolvedTarget,
                sharedLocation,
                $"'{partText}' is a part of a reference and needs 'with', as in '{partText} shared with member'"
            );

            return EndsPart()
                ? SharedModifierResult.Refused(sharedLocation)
                : SharedModifierResult.Failed;
        }

        // The word is the part of the target, said where it was read, and the member of the owner of that name.
        tokens.Said?.SecondMemberOf(context.Owner, partLocation, partText);

        return SharedModifierResult.Shared(partText, sharedLocation);
    }

    private SharedModifierResult ReadWithOwnerMember(ByClauseContext context, string partText)
    {
        tokens.Advance(); // 'with'

        if (tokens.IsAtCursor)
        {
            tokens.Asked?.Takes(
                new ExpectedReferenceKeyPart(
                    context.Reference,
                    context.ResolvedTarget,
                    context.Parts,
                    ReferenceKeyPartPosition.OwnerMember
                )
                {
                    Part = partText,
                    IsOptional = context.IsNullable,
                }
            );

            tokens.Advance();

            return SharedModifierResult.CursorStop;
        }

        if (tokens.Current.Kind != TokenKind.Identifier)
        {
            ReportInvalidBy(
                context.Reference.Name,
                context.ResolvedTarget,
                tokens.LocationOf(tokens.Current),
                $"expected a member of '{context.Owner}' after 'with', as in '{partText} shared with member'"
            );

            return SharedModifierResult.Failed;
        }

        var holderToken = tokens.Advance();
        var holderLocation = tokens.LocationOf(holderToken);
        tokens.Said?.MemberOf(context.Owner, holderLocation, holderToken.Text);

        if (tokens.Current.Kind == TokenKind.Dot)
        {
            return ReadDottedHolder(context, holderToken, holderLocation);
        }

        return SharedModifierResult.Shared(holderToken.Text, holderLocation);
    }

    // 'with' takes one member: a dotted name is refused, and the parts that follow it are still read.
    private SharedModifierResult ReadDottedHolder(
        ByClauseContext context,
        Token holder,
        LocationInfo holderLocation
    )
    {
        tokens.Advance(); // '.'

        if (tokens.IsAtCursor)
        {
            tokens.Advance();

            return SharedModifierResult.CursorStop;
        }

        var written =
            tokens.Current.Kind == TokenKind.Identifier
                ? $"{holder.Text}.{tokens.Advance().Text}"
                : $"{holder.Text}.";

        ReportInvalidBy(
            context.Reference.Name,
            context.ResolvedTarget,
            holderLocation,
            $"'with' takes a member of '{context.Owner}', and '{written}' is no name of one"
        );

        return EndsPart()
            ? SharedModifierResult.Refused(holderLocation)
            : SharedModifierResult.Failed;
    }

    private bool EndsPart() => tokens.Current.Kind is TokenKind.Comma or TokenKind.RightParen;

    private bool ConsumeTrailingQuestion(string memberName, Token typeToken)
    {
        if (tokens.Current.Kind != TokenKind.Question)
        {
            return false;
        }

        var questionLoc = tokens.LocationOf(tokens.Advance());

        ReportInvalidBy(
            memberName,
            typeToken.Text,
            questionLoc,
            $"'?' stands on the type before 'by', as in '{typeToken.Text}? by (…)'"
        );

        return true;
    }

    private void ReportInvalidBy(string member, string target, LocationInfo at, string why) =>
        tokens.Report(DiagnosticDescriptors.InvalidReferenceKeyClause, at, member, target, why);

    private void SkipBrokenByWithoutParens()
    {
        while (
            tokens.Current.Kind
                is not (
                    TokenKind.Semicolon
                    or TokenKind.RightBrace
                    or TokenKind.Parameter
                    or TokenKind.Equals
                    or TokenKind.Question
                    or TokenKind.EndOfFile
                )
            && !AnnotationReader.StartsAnnotation(tokens.Current)
        )
        {
            tokens.Advance();
        }
    }

    /// <summary>
    /// Formats the removed <c>Target(a: b)</c> form and its suggested <c>Target by (…)</c> replacement for
    /// <c>ORM105</c>.
    /// </summary>
    public static (string OldForm, string NewForm) FormatRemovedSharedForm(
        string targetType,
        bool leadingQuestion,
        bool trailingQuestion,
        IReadOnlyList<SharedPart> pairs
    )
    {
        var optional = leadingQuestion || trailingQuestion;
        var oldArgs = string.Join(", ", pairs.Select(x => $"{x.Part}: {x.Member}"));

        var oldForm =
            $"{targetType}{(leadingQuestion ? "?" : string.Empty)}({oldArgs}){(trailingQuestion ? "?" : string.Empty)}";

        var newParts =
            pairs.Count == 0
                ? "…"
                : string.Join(
                    ", ",
                    pairs
                        .Select(x =>
                            x.Part == x.Member
                                ? $"{x.Part} shared"
                                : $"{x.Part} shared with {x.Member}"
                        )
                        .Append("…")
                );

        var newForm = $"{targetType}{(optional ? "?" : string.Empty)} by ({newParts})";

        return (oldForm, newForm);
    }

    private static (string OldForm, string NewForm) FormatRemovedWrittenForm(
        string targetType,
        bool leadingQuestion,
        bool trailingQuestion,
        IReadOnlyList<WrittenOption> written
    )
    {
        var optional = leadingQuestion || trailingQuestion;

        var oldArgs = string.Join(", ", written.Select(x => $"{x.Name}: {FormatWrittenValue(x)}"));

        var oldForm =
            $"{targetType}{(leadingQuestion ? "?" : string.Empty)}({oldArgs}){(trailingQuestion ? "?" : string.Empty)}";

        var newParts =
            written.Count == 0
                ? "…"
                : string.Join(", ", written.Select(x => $"{x.Name} shared with …").Append("…"));

        var newForm = $"{targetType}{(optional ? "?" : string.Empty)} by ({newParts})";

        return (oldForm, newForm);
    }

    private static string FormatWrittenValue(WrittenOption option)
    {
        var values = string.Join(
            ", ",
            option.Values.Select(v => v.IsDescending ? $"{v.Text} desc" : v.Text)
        );

        return option.IsBracketed ? $"[{values}]" : values;
    }

    private static (List<SharedPart> Pairs, bool AllSimple) ReadSimplePairs(
        IReadOnlyList<WrittenOption> written
    )
    {
        var pairs = new List<SharedPart>(written.Count);

        if (written.Count == 0)
        {
            return (pairs, false);
        }

        foreach (var pair in written)
        {
            if (
                pair.IsBracketed
                || pair.Values is not [{ Kind: TokenKind.Identifier, IsDescending: false } member]
            )
            {
                return (pairs, false);
            }

            pairs.Add(new SharedPart(pair.Name, member.Text, pair.Location));
        }

        return (pairs, true);
    }

    private readonly record struct ByClauseContext(
        WrittenMember Reference,
        string ResolvedTarget,
        string Owner,
        bool IsNullable,
        List<ReferenceByPart> Parts
    );

    private readonly record struct SharedModifierResult(
        bool Continue,
        bool IsCursorStop,
        string? SharedWith,
        LocationInfo? SharedLocation,
        LocationInfo? RefusedAt = null
    )
    {
        public static SharedModifierResult Own => new(true, false, null, null);

        public static SharedModifierResult Failed => new(false, false, null, null);

        public static SharedModifierResult CursorStop => new(true, true, null, null);

        public static SharedModifierResult Refused(LocationInfo at) =>
            new(true, false, null, null, at);

        public static SharedModifierResult Shared(string holder, LocationInfo location) =>
            new(true, false, holder, location);
    }
}
