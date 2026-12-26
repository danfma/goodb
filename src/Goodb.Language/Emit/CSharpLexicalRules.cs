using System;
using System.Collections.Generic;
using System.Globalization;

namespace Goodb.SourceGeneration.Emit;

/// <summary>
/// What C# takes as a name and as the end of a line, as Roslyn's <c>SyntaxFacts</c> says it. A test of the generator
/// holds the two together over every character and keyword.
/// </summary>
internal static class CSharpLexicalRules
{
    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "__arglist",
        "__makeref",
        "__reftype",
        "__refvalue",
        "abstract",
        "as",
        "base",
        "bool",
        "break",
        "byte",
        "case",
        "catch",
        "char",
        "checked",
        "class",
        "const",
        "continue",
        "decimal",
        "default",
        "delegate",
        "do",
        "double",
        "else",
        "enum",
        "event",
        "explicit",
        "extern",
        "false",
        "finally",
        "fixed",
        "float",
        "for",
        "foreach",
        "goto",
        "if",
        "implicit",
        "in",
        "int",
        "interface",
        "internal",
        "is",
        "lock",
        "long",
        "namespace",
        "new",
        "null",
        "object",
        "operator",
        "out",
        "override",
        "params",
        "private",
        "protected",
        "public",
        "readonly",
        "ref",
        "return",
        "sbyte",
        "sealed",
        "short",
        "sizeof",
        "stackalloc",
        "static",
        "string",
        "struct",
        "switch",
        "this",
        "throw",
        "true",
        "try",
        "typeof",
        "uint",
        "ulong",
        "unchecked",
        "unsafe",
        "ushort",
        "using",
        "virtual",
        "void",
        "volatile",
        "while",
    };

    private static readonly HashSet<string> Contextual = new(StringComparer.Ordinal)
    {
        "yield",
        "partial",
        "alias",
        "global",
        "assembly",
        "module",
        "type",
        "field",
        "method",
        "param",
        "property",
        "typevar",
        "get",
        "set",
        "add",
        "remove",
        "where",
        "from",
        "group",
        "join",
        "into",
        "let",
        "by",
        "select",
        "orderby",
        "on",
        "equals",
        "ascending",
        "descending",
        "nameof",
        "async",
        "await",
        "when",
        "or",
        "and",
        "not",
        "with",
        "init",
        "record",
        "managed",
        "unmanaged",
        "required",
        "scoped",
        "file",
        "allows",
        "extension",
    };

    public static IReadOnlyCollection<string> ReservedKeywords => Keywords;

    public static IReadOnlyCollection<string> ContextualKeywords => Contextual;

    public static bool IsReservedKeyword(string name) => Keywords.Contains(name);

    public static bool IsNewLine(char c) => c is '\r' or '\n' or '\u0085' or '\u2028' or '\u2029';

    public static bool IsIdentifierStartCharacter(char c) => c == '_' || IsLetter(c);

    public static bool IsIdentifierPartCharacter(char c) =>
        IsIdentifierStartCharacter(c)
        || CharUnicodeInfo.GetUnicodeCategory(c)
            is UnicodeCategory.DecimalDigitNumber
                or UnicodeCategory.ConnectorPunctuation
                or UnicodeCategory.NonSpacingMark
                or UnicodeCategory.SpacingCombiningMark
                or UnicodeCategory.Format;

    public static bool IsIdentifier(string name)
    {
        if (name.Length == 0 || !IsIdentifierStartCharacter(name[0]))
        {
            return false;
        }

        foreach (var c in name)
        {
            if (!IsIdentifierPartCharacter(c))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsLetter(char c) =>
        CharUnicodeInfo.GetUnicodeCategory(c)
            is UnicodeCategory.UppercaseLetter
                or UnicodeCategory.LowercaseLetter
                or UnicodeCategory.TitlecaseLetter
                or UnicodeCategory.ModifierLetter
                or UnicodeCategory.OtherLetter
                or UnicodeCategory.LetterNumber;
}
