using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>What a part of a pattern of <c>like</c> matches.</summary>
internal enum LikePieceKind
{
    /// <summary>One character, itself.</summary>
    Character,

    /// <summary>Any one character.</summary>
    AnyCharacter,

    /// <summary>Any run of characters.</summary>
    AnyRun,
}

internal readonly record struct LikePiece(LikePieceKind Kind, char Character = default);

/// <summary>
/// A pattern of <c>like</c> (025 FR-010): <c>%</c> is any run, <c>_</c> one character, and a backslash makes one of
/// these, or a backslash, stand for itself. Each dialect writes the pieces in its own notation.
/// </summary>
internal readonly record struct LikePattern
{
    private LikePattern(EquatableArray<LikePiece> pieces) => Pieces = pieces;

    public EquatableArray<LikePiece> Pieces { get; }

    /// <summary>Reads a pattern, or says why it is none.</summary>
    public static bool TryParse(string text, out LikePattern pattern, out string problem)
    {
        pattern = default;
        problem = string.Empty;

        if (text.Any(char.IsControl))
        {
            problem = "a pattern of 'like' holds no control character; use 'contains(…)'";
            return false;
        }

        var pieces = new List<LikePiece>();

        for (var i = 0; i < text.Length; i++)
        {
            var written = text[i];

            if (written is '%' or '_')
            {
                var wildcard = written == '%' ? LikePieceKind.AnyRun : LikePieceKind.AnyCharacter;
                pieces.Add(new LikePiece(wildcard));
                continue;
            }

            if (written == '\\')
            {
                if (i + 1 == text.Length || text[i + 1] is not ('%' or '_' or '\\'))
                {
                    problem = @"in a pattern of 'like', '\' is followed by '%', '_' or '\'";
                    return false;
                }

                written = text[++i];
            }

            pieces.Add(new LikePiece(LikePieceKind.Character, written));
        }

        pattern = new LikePattern(new EquatableArray<LikePiece>([.. pieces]));

        return true;
    }
}
