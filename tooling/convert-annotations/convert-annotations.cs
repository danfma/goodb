// Rewrites the schema forms that annotations replaced (GoodbQL 028): `{ constraint …; annotation …; }`, `db(…)` and
// `constraint … on (…)` of an entity, `primary` and the like after a type (012); `@order_by` and `@key`, which the
// options of a collection replaced (034); moves the annotations of a member, a scalar and a module after its type
// or name (038), in schemas and migrations; writes the database of a `sql` block before it (`postgres::sql {`);
// rewrites `on conflict` to `matched by … else` (083); moves multi-member rules into `rules { … }` (085); rewrites
// shared-part references `Target(a: b)` to `Target by (a shared, …)` (086); and rewrites removed aggregate methods
// to aggregate functions (087); writes `name: optional Type` of a query as `name: Type? = null` (100); and writes the
// methods of a text, `std::` and `session::` as functions of the language and `session.` (105); and writes `nulls: same` of
// a `unique` as `distinct_nulls: false` (101); writes the row lock `for update of a, b` as `lock a to delete` and
// `lock b to delete`, the same lock in SQL (121); and moves the parentheses of `(…) also (…)` around the list (128), in a
// migration only where a page shows one, since a file still reads the old form. The body of a `sql` block is never touched.
// Comments, blank lines and everything outside those declarations are kept, and a converted file is left as it is.
//
//   dotnet run --file tooling/convert-annotations/convert-annotations.cs -- <file or directory> …
//   dotnet run --file tooling/convert-annotations/convert-annotations.cs -- --explicit-streams <file or directory> …
//   dotnet run --file tooling/convert-annotations/convert-annotations.cs -- --one-row <file or directory> …
//   dotnet run --file tooling/convert-annotations/convert-annotations.cs -- --join-paths <file or directory> …
//
// Takes `.goql` and `.goml` files, the GoodbQL inside C# string literals, and that of a Markdown page or an `llms.txt`:
// its code blocks, and the code between backticks of its tables. The methods of a text, `std::` and `session::` (105), and
// `nulls: same` (101) are written anew between backticks everywhere else too, as in a paragraph, a list or a heading, and
// in the `<!-- example:… -->` comments of the guides. With `--explicit-streams` (081), adds `stream` before each query
// with `from` and `returning <alias>` on each plain `insert` that ends a mutation without one. With `--one-row` (114),
// adds `one` to the `returning` of each `update` and `delete` that gave one row; run it once, before you write a
// `returning` that gives every row. Plain SQL in a C# string or a page is left as it is (#471). With `--join-paths` (120), writes the path of a reference or of a collection for each
// `join` whose `on` says it again, as the entities of the project declare it; migrations keep theirs. What cannot be converted
// without changing the generated code is left as it is and listed, and the exit code is then 1.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

var mode = args is [var option, ..]
    ? option switch
    {
        "--explicit-streams" => ConversionMode.ExplicitStreams,
        "--one-row" => OneRowFile.Mode,
        JoinPathsFile.Option => JoinPathsFile.Mode([]),
        _ => ConversionMode.Annotations,
    }
    : ConversionMode.Annotations;

var targets = ReferenceEquals(mode, ConversionMode.Annotations) ? args : args[1..];

if (targets.Length == 0)
{
    Console.Error.WriteLine(
        "usage: convert-annotations [--explicit-streams | --one-row | --join-paths] <file or directory> …"
    );

    return 2;
}

var convertsJoins = args[0] == JoinPathsFile.Option;
var left = 0;
var goqlCatalogCache = new Dictionary<string, EntityKeyCatalog>(StringComparer.Ordinal);

foreach (var path in targets.SelectMany(x => FilesOf(x, mode)))
{
    var bytes = File.ReadAllBytes(path);
    var hasMark = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);

    var text = Utf8TextOf(bytes.AsSpan(hasMark ? 3 : 0));

    if (text is null)
    {
        // Decoding with replacements would write them back over what the file says.
        Console.WriteLine($"{path}:1: not UTF-8, left as it is");
        left++;

        continue;
    }

    var notes = new List<Note>();
    var extension = Path.GetExtension(path).ToLowerInvariant();
    var naming = ProjectNaming.Of(path, extension);

    var fileMode = convertsJoins
        ? JoinPathsFile.Mode(JoinPathsFile.TextsAround(path, extension, text))
        : mode;

    var converted = extension switch
    {
        ".cs" => fileMode.ConvertCSharp(text, notes, naming),
        ".md" or ".txt" => MarkdownFile.Convert(text, notes, fileMode),
        // A recorded migration keeps what it says, which still replays (079).
        ".goml" => fileMode.ConvertGoml(
            text,
            notes,
            naming,
            fileMode.IncludesMigrations ? MigrationCatalogBefore(path) : null
        ),
        _ => fileMode.ConvertGoql(
            text,
            notes,
            naming,
            fileMode.IncludesMigrations ? SchemaDirectoryCatalog(path, goqlCatalogCache) : null
        ),
    };

    if (fileMode.IncludesMigrations)
    {
        converted = OneSyntaxFile.Convert(path, extension, converted, notes);
        converted = DistinctNullsFile.Convert(extension, converted, notes);
        converted = RowLocksFile.Convert(extension, converted, notes);
        converted = ListOfQueriesFile.Convert(extension, converted, notes);
    }

    // An applied migration is known by its hash, and one with its ';' still reads.
    if (converted != text && !(extension == ".goml" && OnlyDropsEndSemicolons(text, converted)))
    {
        File.WriteAllText(path, converted, new UTF8Encoding(hasMark));
        Console.WriteLine($"converted {path}");

        if (extension == ".goml")
        {
            Console.WriteLine($"{path}: the hash changed: run 'goodb migration lock'");
        }
    }

    foreach (var note in notes.Distinct())
    {
        Console.WriteLine($"{path}:{note.Line}: {note.Message}");
        left++;
    }
}

return left == 0 ? 0 : 1;

// Whether all that differs is ';' taken away at the end of a line or before '}'.
static bool OnlyDropsEndSemicolons(string before, string after)
{
    var code = GoqlTokens
        .Of(SqlBlocks.Blanked(before))
        .Where(x => x.Kind != Lexeme.Comment)
        .ToList();

    var endSemicolons = code.Select((token, i) => (token, i))
        .Where(x =>
            x.token.Is(";")
            && (
                x.i + 1 == code.Count
                || code[x.i + 1].Is("}")
                || before[x.token.End..code[x.i + 1].Start].Any(GoqlTokens.IsLineEnd)
            )
        )
        .Select(x => x.token.Start)
        .ToHashSet();

    var kept = 0;

    for (var i = 0; i < before.Length; i++)
    {
        if (kept < after.Length && before[i] == after[kept])
        {
            kept++;
        }
        else if (!endSemicolons.Contains(i))
        {
            return false;
        }
    }

    return kept == after.Length;
}

static string? Utf8TextOf(ReadOnlySpan<byte> bytes)
{
    var strict = new UTF8Encoding(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true
    );

    try
    {
        return strict.GetString(bytes);
    }
    catch (DecoderFallbackException)
    {
        return null;
    }
}

static EntityKeyCatalog? MigrationCatalogBefore(string path)
{
    var fullPath = Path.GetFullPath(path);
    var dir = Path.GetDirectoryName(fullPath);

    if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
    {
        return null;
    }

    var catalog = new EntityKeyCatalog();

    foreach (
        var sibling in Directory
            .EnumerateFiles(dir, "*.goml", SearchOption.TopDirectoryOnly)
            .Order(StringComparer.Ordinal)
    )
    {
        if (string.Equals(Path.GetFullPath(sibling), fullPath, StringComparison.Ordinal))
        {
            break;
        }

        if (TryReadUtf8(sibling) is { } siblingText)
        {
            catalog.AddFrom(SqlBlocks.Blanked(siblingText));
        }
    }

    return catalog;
}

static EntityKeyCatalog? SchemaDirectoryCatalog(
    string path,
    Dictionary<string, EntityKeyCatalog> cache
)
{
    var extension = Path.GetExtension(path).ToLowerInvariant();

    if (extension is not (".goql" or ".dql" or ".dqls"))
    {
        return null;
    }

    var dir = Path.GetDirectoryName(Path.GetFullPath(path));

    if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
    {
        return null;
    }

    if (cache.TryGetValue(dir, out var cached))
    {
        return cached;
    }

    var dirCatalog = new EntityKeyCatalog();

    foreach (
        var sibling in Directory
            .EnumerateFiles(dir, "*", SearchOption.TopDirectoryOnly)
            .Where(x => Path.GetExtension(x).ToLowerInvariant() is ".goql" or ".dql" or ".dqls")
            .Order(StringComparer.Ordinal)
    )
    {
        if (TryReadUtf8(sibling) is { } siblingText)
        {
            dirCatalog.AddFrom(SqlBlocks.Blanked(siblingText));
        }
    }

    cache[dir] = dirCatalog;

    return dirCatalog;
}

static string? TryReadUtf8(string path)
{
    try
    {
        var bytes = File.ReadAllBytes(path);
        var hasMark = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);

        return Utf8TextOf(bytes.AsSpan(hasMark ? 3 : 0));
    }
    catch (Exception ex)
        when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
    {
        return null;
    }
}

static IEnumerable<string> FilesOf(string path, ConversionMode mode) =>
    Directory.Exists(path)
        ? Directory
            .EnumerateFiles(path, "*", SearchOption.AllDirectories)
            .Where(x =>
                mode.AcceptsExtension(Path.GetExtension(x))
                || (
                    mode.IncludesMigrations
                    && Path.GetFileName(x).Equals("llms.txt", StringComparison.OrdinalIgnoreCase)
                )
            )
            .Where(x =>
                !x.Split(Path.DirectorySeparatorChar)
                    .Any(d => d is "bin" or "obj" or "node_modules")
            )
            .Order(StringComparer.Ordinal)
        : [path];

internal sealed record ConversionMode(
    bool IncludesMigrations,
    Func<string, List<Note>, NamingMode, EntityKeyCatalog?, string> ConvertGoql,
    Func<string, List<Note>, NamingMode, EntityKeyCatalog?, string> ConvertGoml,
    Func<string, List<Note>, string> ConvertUncertainGoql,
    Func<string, List<Note>, string> ConvertFragment,
    Func<string, List<Note>, NamingMode, string> ConvertCSharp
)
{
    /// <summary>Whether what is between the blocks of a Markdown page is converted too: its code spans and its comments.</summary>
    public bool ReadsProse { get; init; }

    public static ConversionMode Annotations { get; } =
        new(
            IncludesMigrations: true,
            (text, notes, naming, external) =>
                GoqlFile.Convert(text, notes, naming: naming, external: external),
            (text, notes, naming, external) =>
                GoqlFile.Convert(
                    text,
                    notes,
                    rewritesLengths: false,
                    naming: naming,
                    isMigration: true,
                    external: external
                ),
            GoqlFile.ConvertUncertain,
            (text, notes) => GoqlFile.ConvertFragment(text, notes),
            CSharpFile.Convert
        );

    public static ConversionMode ExplicitStreams { get; } =
        new(
            IncludesMigrations: false,
            (text, notes, _, _) => GoqlFile.ConvertExplicitStreams(text, notes),
            (text, notes, _, _) => GoqlFile.ConvertExplicitStreams(text, notes),
            GoqlFile.ConvertExplicitStreamsBlock,
            GoqlFile.ConvertExplicitStreamsFragment,
            (text, notes, _) => CSharpFile.ConvertExplicitStreams(text, notes)
        );

    public bool AcceptsExtension(string extension) =>
        extension is ".goql" or ".dql" or ".dqls" or ".cs" or ".md"
        || (IncludesMigrations && extension == ".goml");
}

internal enum NamingMode
{
    SnakeCase,
    Verbatim,
    Uncertain,
}

/// <summary>Reads the database naming convention from <c>migrations.lock</c> or from the MSBuild files of the project.</summary>
internal static class ProjectNaming
{
    private static readonly string[] DirectoryBuildNames =
    [
        "Directory.Build.props",
        "Directory.Build.targets",
    ];

    public static NamingMode Of(string path, string extension)
    {
        if (extension == ".md")
        {
            return NamingMode.SnakeCase;
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(path));

        if (string.IsNullOrEmpty(directory))
        {
            return NamingMode.SnakeCase;
        }

        if (extension == ".goml")
        {
            var lockPath = Path.Combine(directory, "migrations.lock");

            if (File.Exists(lockPath))
            {
                return FromLock(lockPath);
            }
        }

        return FromProject(directory);
    }

    private static NamingMode FromLock(string lockPath)
    {
        try
        {
            var firstLine = File.ReadLines(lockPath).FirstOrDefault()?.Trim() ?? string.Empty;
            var fields = firstLine.Split(' ');

            if (
                fields.Length == 3
                && fields[0] == "goodb-migrations"
                && fields[1] == "1"
                && fields[2].StartsWith("naming=", StringComparison.Ordinal)
            )
            {
                return Parse(fields[2]["naming=".Length..]);
            }

            return NamingMode.Uncertain;
        }
        catch (IOException)
        {
            return NamingMode.Uncertain;
        }
    }

    private static NamingMode FromProject(string startDirectory)
    {
        var start = new DirectoryInfo(startDirectory);

        var projects =
            UpToRepositoryRoot(start)
                .Select(x => x.GetFiles("*.csproj"))
                .FirstOrDefault(x => x.Length > 0)
            ?? [];

        var projectDirectory = projects.Length > 0 ? projects[0].Directory! : start;

        ProjectFile[] shared =
        [
            .. DirectoryBuildNames
                .Select(name => NearestUpward(projectDirectory, name))
                .OfType<string>()
                .Select(Read),
        ];

        // Without a project, the shared files are all there is to ask.
        ProjectFile[][] evaluations =
            projects.Length > 0
                ? [.. projects.Select(x => (ProjectFile[])[Read(x.FullName), .. shared])]
                : [shared];

        return Agreement(evaluations.Select(Evaluate)) ?? NamingMode.SnakeCase;
    }

    // Imports are not followed: when the files here all say one value, it holds, also with an <Import>; when none says
    // a value, an <Import> may bring one, so it is Uncertain. An Sdk="…" attribute is no import.
    private static NamingMode Evaluate(ProjectFile[] files) =>
        Agreement(files.SelectMany(x => x.Declared))
        ?? (files.Any(x => x.HasImport) ? NamingMode.Uncertain : NamingMode.SnakeCase);

    // The one mode they all say, Uncertain when they differ, and null when there is none.
    private static NamingMode? Agreement(IEnumerable<NamingMode> modes) =>
        modes.Distinct().ToArray() switch
        {
            [] => null,
            [var only] => only,
            _ => NamingMode.Uncertain,
        };

    private static string? NearestUpward(DirectoryInfo start, string fileName) =>
        UpToRepositoryRoot(start)
            .Select(x => Path.Combine(x.FullName, fileName))
            .FirstOrDefault(File.Exists);

    // The folder and those above it, up to the root of the repository.
    private static IEnumerable<DirectoryInfo> UpToRepositoryRoot(DirectoryInfo start)
    {
        for (var current = start; current is not null; current = current.Parent)
        {
            yield return current;

            var git = Path.Combine(current.FullName, ".git");

            if (Directory.Exists(git) || File.Exists(git))
            {
                yield break;
            }
        }
    }

    private static ProjectFile Read(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var elements = XDocument.Load(stream).Descendants().ToArray();

            var declared = elements
                .Where(x =>
                    x.Name.LocalName.Equals(
                        "GoodbNamingConvention",
                        StringComparison.OrdinalIgnoreCase
                    )
                )
                .Select(ModeOf)
                .ToArray();

            return new ProjectFile(declared, elements.Any(x => x.Name.LocalName == "Import"));
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or XmlException)
        {
            return new ProjectFile([NamingMode.Uncertain], HasImport: false);
        }
    }

    private static NamingMode ModeOf(XElement property)
    {
        var isConditional = property
            .AncestorsAndSelf()
            .Any(x => x.Name.LocalName == "Choose" || x.Attribute("Condition") is not null);

        return isConditional ? NamingMode.Uncertain : Parse(property.Value);
    }

    private static NamingMode Parse(string raw) =>
        raw.Trim().ToLowerInvariant() switch
        {
            "snake_case" => NamingMode.SnakeCase,
            "verbatim" => NamingMode.Verbatim,
            _ => NamingMode.Uncertain,
        };
}

/// <summary>What one MSBuild file says of the naming convention, and whether it imports others.</summary>
internal sealed record ProjectFile(NamingMode[] Declared, bool HasImport);

/// <summary>Something left as it was, or converted in a way worth a look.</summary>
internal sealed record Note(int Line, string Message);

/// <summary>A replacement of <c>[Start, End)</c>.</summary>
internal sealed record Edit(int Start, int End, string Text)
{
    /// <summary>
    /// The text with the edits made, from the last place to the first. Of two edits of one range, the first of the list
    /// ends up last in the text.
    /// </summary>
    public static string Apply(string text, List<Edit> edits)
    {
        if (edits.Count == 0)
        {
            return text;
        }

        var result = new StringBuilder(text);

        foreach (var edit in edits.OrderByDescending(x => x.Start).ThenByDescending(x => x.End))
        {
            result.Remove(edit.Start, edit.End - edit.Start).Insert(edit.Start, edit.Text);
        }

        return result.ToString();
    }
}

internal enum Lexeme
{
    Word,
    Text,
    Number,
    Comment,
    Punctuation,
}

internal sealed record Token(Lexeme Kind, string Value, int Start, int End)
{
    public bool Is(string value) => Kind is Lexeme.Word or Lexeme.Punctuation && Value == value;
}

/// <summary>
/// The lines a file is written in, which end in "\n", "\r\n" or a "\r" alone. What ends a comment is for
/// <see cref="GoqlTokens.IsLineEnd"/> to say, which counts more.
/// </summary>
internal static class Lines
{
    public static readonly char[] Breaks = ['\r', '\n'];

    /// <summary>Where the line that <paramref name="position"/> is on starts.</summary>
    public static int StartOf(string text, int position)
    {
        var last = position - 1;

        while (last >= 0 && !EndsAt(text, last))
        {
            last--;
        }

        return last + 1;
    }

    /// <summary>The last character of the line break that comes at or after <paramref name="from"/>, or -1.</summary>
    public static int NextBreak(string text, int from)
    {
        for (var i = from; i < text.Length; i++)
        {
            if (EndsAt(text, i))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// The number, from 1, that the compiler gives to the line <paramref name="position"/> is on: it also ends a line
    /// where <see cref="GoqlTokens.IsLineEnd"/> says.
    /// </summary>
    public static int NumberOf(string text, int position) =>
        1
        + Enumerable
            .Range(0, position)
            .Count(x => GoqlTokens.IsLineEnd(text[x]) && (text[x] != '\r' || EndsAt(text, x)));

    public static bool HasBreak(string text) => text.IndexOfAny(Breaks) >= 0;

    private static bool EndsAt(string text, int at) =>
        text[at] == '\n' || (text[at] == '\r' && (at + 1 == text.Length || text[at + 1] != '\n'));
}

internal static class GoqlTokens
{
    private static readonly string[] Pairs = ["->", "<=", ">=", "==", "!=", "&&", "||", "::", ":="];

    public static List<Token> Of(string text)
    {
        var tokens = new List<Token>();
        var i = 0;

        while (i < text.Length)
        {
            var c = text[i];
            var start = i;

            if (char.IsWhiteSpace(c))
            {
                i++;

                continue;
            }

            if (c == '#' || (c == '/' && i + 1 < text.Length && text[i + 1] == '/'))
            {
                while (i < text.Length && !IsLineEnd(text[i]))
                {
                    i++;
                }

                tokens.Add(new Token(Lexeme.Comment, text[start..i], start, i));
            }
            else if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                // It does not nest; one that is not closed takes the rest of the text, as the generator reads it.
                var close = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = close < 0 ? text.Length : close + 2;
                tokens.Add(new Token(Lexeme.Comment, text[start..i], start, i));
            }
            else if (c == '"')
            {
                i++;

                while (i < text.Length && text[i] != '"')
                {
                    i += text[i] == '\\' && i + 1 < text.Length ? 2 : 1;
                }

                var value = text[(start + 1)..i];
                i = Math.Min(i + 1, text.Length);
                tokens.Add(new Token(Lexeme.Text, value, start, i));
            }
            else if (
                char.IsDigit(c) || (c == '.' && i + 1 < text.Length && char.IsDigit(text[i + 1]))
            )
            {
                var dot = false;

                while (i < text.Length && (char.IsDigit(text[i]) || (text[i] == '.' && !dot)))
                {
                    dot |= text[i] == '.';
                    i++;
                }

                i += ExponentLength(text, i);
                tokens.Add(new Token(Lexeme.Number, text[start..i], start, i));
            }
            else if (IsWord(c))
            {
                while (i < text.Length && (IsWord(text[i]) || char.IsDigit(text[i])))
                {
                    i++;
                }

                tokens.Add(new Token(Lexeme.Word, text[start..i], start, i));
            }
            else
            {
                var pair = i + 1 < text.Length ? text.Substring(i, 2) : string.Empty;
                i += Pairs.Contains(pair) ? 2 : 1;
                tokens.Add(new Token(Lexeme.Punctuation, text[start..i], start, i));
            }
        }

        return tokens;
    }

    // Where C# ends a line, as the generator ends a comment.
    public static bool IsLineEnd(char c) => c is '\r' or '\n' or '\u0085' or '\u2028' or '\u2029';

    // An e, a sign or none, and one digit at least, as the generator reads it. 0 when there is none.
    private static int ExponentLength(string text, int start)
    {
        if (start >= text.Length || text[start] is not ('e' or 'E'))
        {
            return 0;
        }

        var end = start + 1;

        if (end < text.Length && text[end] is '+' or '-')
        {
            end++;
        }

        var digits = end;

        while (end < text.Length && char.IsAsciiDigit(text[end]))
        {
            end++;
        }

        return end > digits ? end - start : 0;
    }

    // A hole of an interpolated C# string stands for a word.
    private static bool IsWord(char c) =>
        char.IsLetter(c) || c == '_' || c is >= '\uE000' and <= '\uF8FF';
}

/// <summary>A <c>constraint …;</c> or <c>annotation …;</c>.</summary>
internal sealed record Statement(
    bool IsConstraint,
    string Name,
    List<(string? Name, Token Value)> Arguments,
    string Expression,
    List<string> Targets,
    string? SqlName,
    int Start,
    int End
)
{
    /// <summary>Whether a value of the arguments is followed by another with no ',' between them.</summary>
    public bool HasJoinedArguments { get; init; }

    /// <summary>Whether <c>on (…)</c> is other than names with a ',' between them.</summary>
    public bool HasMalformedTargets { get; init; }

    /// <summary>Whether what follows 'as' is neither a word nor a text that says a name.</summary>
    public bool HasUnwritableName { get; init; }

    /// <summary>Where the expression of a check stands, comments included.</summary>
    public (int Start, int End) ExpressionSpan { get; init; }

    public bool Quotes(Token comment) =>
        comment.Start >= ExpressionSpan.Start && comment.Start < ExpressionSpan.End;
}

/// <summary>The tokens of one GoodbQL text: the comments apart from the code.</summary>
internal sealed class GoqlCode
{
    private readonly string _text;
    private readonly List<Token> _tokens;
    private readonly List<Token> _code;

    public GoqlCode(string text)
    {
        _text = text;
        _tokens = GoqlTokens.Of(text);
        _code = [.. _tokens.Where(x => x.Kind != Lexeme.Comment)];
    }

    public int Count => _code.Count;

    public Token this[int i] => _code[i];

    public bool Is(int i, string value) => i >= 0 && i < _code.Count && _code[i].Is(value);

    public bool Word(int i) => i >= 0 && i < _code.Count && _code[i].Kind == Lexeme.Word;

    /// <summary>The <c>)</c> that closes the <c>(</c> at <paramref name="open"/>, or the last token.</summary>
    public int ClosingOf(int open)
    {
        var depth = 0;

        for (var i = open; i < _code.Count; i++)
        {
            depth +=
                Is(i, "(") ? 1
                : Is(i, ")") ? -1
                : 0;

            if (depth == 0)
            {
                return i;
            }
        }

        return _code.Count - 1;
    }

    /// <summary>The <c>}</c> that closes the <c>{</c> at <paramref name="open"/>, or <c>-1</c>.</summary>
    public int ClosingBraceOf(int open)
    {
        var depth = 0;

        for (var i = open; i < _code.Count; i++)
        {
            depth +=
                Is(i, "{") ? 1
                : Is(i, "}") ? -1
                : 0;

            if (depth == 0)
            {
                return i;
            }
        }

        return -1;
    }

    public bool IsModuleDirective(int i) =>
        Is(i, "module")
        && Word(i + 1)
        && (
            i == 0
            || (
                !Is(i - 1, "alter")
                && !Is(i - 1, "rename")
                && !Is(i - 1, "keep")
                && !Is(i - 1, "restore")
                && !Is(i - 1, "drop")
            )
        );

    /// <summary>Skips an <c>@annotation[(…)]</c> starting at <paramref name="atIndex"/> and returns the next token index.</summary>
    public int SkipAnnotation(int atIndex)
    {
        var i = atIndex + 1;

        if (!Word(i))
        {
            return i;
        }

        i += Is(i + 1, "::") && Word(i + 2) ? 3 : 1;

        return i < _code.Count && Is(i, "(") ? ClosingOf(i) + 1 : i;
    }

    /// <summary>Whether a new line stands before the token at <paramref name="i"/>.</summary>
    public bool StartsLine(int i) =>
        i > 0
        && i < _code.Count
        && _text[_code[i - 1].End.._code[i].Start].Any(GoqlTokens.IsLineEnd);

    public bool StartsMember(int i) => Word(i) && Is(i + 1, ":") && Word(i + 2);

    // A member ends where its grammar does, with or without a ';' (090): a new line ends it only before what cannot go
    // on with it, so an annotation on a line of its own is still its. No step may look for the ';' instead.

    /// <summary>What comes after the member that starts at <paramref name="name"/>: its <c>;</c>, when it has one.</summary>
    public int EndOfMember(int name)
    {
        var cursor = EndOfAnnotations(EndOfTypeExpression(name + 2), sameLine: false);

        return Is(cursor, "=") ? EndOfAnnotations(EndOfFill(cursor + 1), sameLine: false) : cursor;
    }

    /// <summary>
    /// What comes after the member, module or scalar that starts at <paramref name="i"/>, or null when none starts
    /// there. Outside braces, an annotation on a later line belongs to what stands below it (090 rule 7).
    /// </summary>
    public int? EndOfDeclaration(int i)
    {
        if (StartsMember(i))
        {
            return Is(i - 1, "session")
                ? EndOfAnnotations(EndOfTypeExpression(i + 2), sameLine: true)
                : EndOfMember(i);
        }

        if (Is(i, "module") && Word(i + 1))
        {
            return EndOfAnnotations(i + 2, sameLine: true);
        }

        return Is(i, "scalar") && Word(i + 1) && Is(i + 2, "extending") && Word(i + 3)
            ? EndOfAnnotations(EndOfTypeExpression(i + 3), sameLine: true)
            : null;
    }

    /// <summary>What comes after the type at <paramref name="type"/>, with its arguments, options and key.</summary>
    public int EndOfTypeExpression(int type)
    {
        var cursor = type + 1;

        while ((Is(cursor, ".") || Is(cursor, "::")) && Word(cursor + 1))
        {
            cursor += 2;
        }

        if (Is(cursor, "<"))
        {
            cursor = EndOfTypeArguments(cursor);
        }

        cursor += Is(cursor, "?") ? 1 : 0;
        cursor = Is(cursor, "(") ? ClosingOf(cursor) + 1 : cursor;
        cursor += Is(cursor, "?") ? 1 : 0;
        cursor = Is(cursor, "by") && Is(cursor + 1, "(") ? ClosingOf(cursor + 1) + 1 : cursor;

        return Is(cursor, "?") ? cursor + 1 : cursor;
    }

    // One that is not closed, as at the cursor of an example, ends before what no type holds.
    private int EndOfTypeArguments(int open)
    {
        var depth = 0;

        for (var i = open; i < _code.Count; i++)
        {
            if (Is(i, "{") && ClosingBraceOf(i) is var close && close >= 0)
            {
                i = close;
            }
            else if (Is(i, "}") || Is(i, ";"))
            {
                return i;
            }
            else
            {
                depth +=
                    Is(i, "<") ? 1
                    : Is(i, ">") ? -1
                    : 0;

                if (depth == 0)
                {
                    return i + 1;
                }
            }
        }

        return _code.Count;
    }

    private int EndOfAnnotations(int cursor, bool sameLine)
    {
        while (Is(cursor, "@") && Word(cursor + 1) && !(sameLine && StartsLine(cursor)))
        {
            cursor = SkipAnnotation(cursor);
        }

        return cursor;
    }

    /// <summary>What comes after the fill of a migration: a literal, or a value such as <c>now()</c>.</summary>
    public int EndOfFill(int cursor)
    {
        cursor += Is(cursor, "-") ? 1 : 0;

        var isQualified =
            Word(cursor) && (Is(cursor + 1, "::") || Is(cursor + 1, ".")) && Word(cursor + 2);

        var next = Math.Min(cursor + (isQualified ? 3 : 1), _code.Count);

        return Word(next - 1) && Is(next, "(") ? ClosingOf(next) + 1 : next;
    }

    /// <summary>Reads an optionally module-qualified type name at <paramref name="i"/>.</summary>
    public (string Module, string? Name, int Next) ReadQualifiedName(int i, string? defaultModule)
    {
        if (!Word(i))
        {
            return (defaultModule ?? string.Empty, null, i);
        }

        if (Is(i + 1, ".") && Word(i + 2))
        {
            return (_code[i].Value, _code[i + 2].Value, i + 3);
        }

        return (defaultModule ?? string.Empty, _code[i].Value, i + 1);
    }

    /// <summary>
    /// Reads an <c>alter [@…] entity Name {</c> header starting at <paramref name="start"/>, returning its target
    /// name and opening brace index, or <see langword="null"/>.
    /// </summary>
    public (string Module, string Name, int OpenBrace)? TryReadAlterEntityHeader(
        int start,
        string currentModule
    )
    {
        if (!Is(start, "alter"))
        {
            return null;
        }

        var i = start + 1;

        while (i < _code.Count && Is(i, "@") && Word(i + 1))
        {
            i = SkipAnnotation(i);
        }

        if (!Is(i, "entity"))
        {
            return null;
        }

        var (module, name, next) = ReadQualifiedName(i + 1, currentModule);

        return name is not null && Is(next, "{") ? (module, name, next) : null;
    }

    /// <summary>
    /// Reads an entity or trait declaration header starting at <paramref name="start"/>, returning its name, base
    /// list, leading annotation token indices, and opening brace index, or <see langword="null"/>.
    /// </summary>
    public (
        string Module,
        string Name,
        List<string> Extends,
        List<int> AnnotationStarts,
        int OpenBrace
    )? TryReadEntityHeader(int start, string currentModule)
    {
        var i = start;
        var annotationStarts = new List<int>();

        if (Is(i, "create") || Is(i, "adopt") || Is(i, "abstract") || Is(i, "external"))
        {
            i++;
        }

        while (i < _code.Count && Is(i, "@") && Word(i + 1))
        {
            annotationStarts.Add(i);
            var next = SkipAnnotation(i);

            if (next <= i)
            {
                break;
            }

            i = next;
        }

        if (Is(i, "abstract") || Is(i, "external"))
        {
            i++;
        }

        if (!Is(i, "entity") && !Is(i, "trait"))
        {
            return null;
        }

        var (entityModule, entityName, afterName) = ReadQualifiedName(i + 1, currentModule);

        if (entityName is null)
        {
            return null;
        }

        var (extends, braceIndex) = ReadExtendsList(afterName);

        return Is(braceIndex, "{")
            ? (entityModule, entityName, extends, annotationStarts, braceIndex)
            : null;
    }

    private (List<string> Extends, int Next) ReadExtendsList(int start)
    {
        var extends = new List<string>();
        var i = start;

        if (!Is(i, "extending"))
        {
            return (extends, i);
        }

        i++;

        while (i < _code.Count && Word(i))
        {
            var (baseQual, baseName, afterBase) = ReadQualifiedName(i, null);

            if (baseName is null)
            {
                break;
            }

            extends.Add(baseQual.Length > 0 ? $"{baseQual}.{baseName}" : baseName);
            i = afterBase;

            if (!Is(i, ","))
            {
                break;
            }

            i++;
        }

        return (extends, i);
    }

    public int EndOfType(int type)
    {
        var cursor = type + 1;

        if (Is(cursor, "<"))
        {
            while (cursor < _code.Count && !Is(cursor, ">"))
            {
                cursor++;
            }

            cursor++;
        }

        return Is(cursor, "?") ? cursor + 1 : cursor;
    }

    /// <summary>Whether the innermost brace open at <paramref name="i"/> is that of an entity.</summary>
    public bool IsInEntityBody(int i)
    {
        var depth = 0;

        for (var open = i - 1; open >= 0; open--)
        {
            depth +=
                Is(open, "}") ? 1
                : Is(open, "{") ? -1
                : 0;

            if (depth < 0)
            {
                return IsEntityHeader(open);
            }
        }

        return false;
    }

    public bool DeclaresEntity(string name) =>
        Enumerable.Range(0, _code.Count).Any(i => Is(i, "entity") && Is(i + 1, name));

    /// <summary>The comments in a range that no expression of the statements carries with it.</summary>
    public IEnumerable<Token> Comments(int start, int end, IReadOnlyList<Statement> statements) =>
        _tokens.Where(x =>
            x.Kind == Lexeme.Comment
            && x.Start >= start
            && x.Start < end
            && !statements.Any(s => s.Quotes(x))
        );

    /// <summary>The comments that come next after <paramref name="end"/>, before any code.</summary>
    public IEnumerable<Token> CommentsAfter(int end) =>
        _tokens.SkipWhile(x => x.Start < end).TakeWhile(x => x.Kind == Lexeme.Comment);

    /// <summary>The comments that come last before <paramref name="end"/>, after any code, the last one first.</summary>
    public IEnumerable<Token> CommentsBefore(int end) =>
        _tokens.Where(x => x.Start < end).Reverse().TakeWhile(x => x.Kind == Lexeme.Comment);

    // Walks back over the header that a `{` closes: names, commas and the `db(…)` of before.
    private bool IsEntityHeader(int open)
    {
        for (var i = open - 1; i >= 0; i--)
        {
            if (Is(i, "entity"))
            {
                return true;
            }

            if (Is(i, "{") || Is(i, "}") || Is(i, ";") || Is(i, ":"))
            {
                return false;
            }
        }

        return false;
    }
}

/// <summary>Reads the forms that annotations replaced.</summary>
internal sealed class OldStatements(string text, GoqlCode code)
{
    public bool StartsAt(int i) =>
        (code.Is(i, "constraint") || code.Is(i, "annotation")) && code.Word(i + 1);

    /// <summary>The statements of <c>{ … }</c>, and where its <c>}</c> is, or -1 when it holds anything else.</summary>
    public (List<Statement> Statements, int Close) Block(int open)
    {
        var statements = new List<Statement>();
        var cursor = open + 1;

        while (cursor < code.Count && !code.Is(cursor, "}"))
        {
            if (!StartsAt(cursor) || Read(cursor) is not var (statement, next))
            {
                return (statements, -1);
            }

            statements.Add(statement);
            cursor = next;
        }

        return (statements, cursor < code.Count ? cursor : -1);
    }

    public (Statement Statement, int Next)? Read(int start)
    {
        var isConstraint = code.Is(start, "constraint");
        var name = code[start + 1].Value;

        if (
            ReadParenthesized(start + 2, isCheck: isConstraint && name == "check")
            is not var (arguments, expression, afterArguments, joined)
        )
        {
            return null;
        }

        var (targets, afterTargets, malformed) = ReadTargets(afterArguments);

        var named = code.Is(afterTargets, "as") && afterTargets + 1 < code.Count;
        var sqlName = named ? code[afterTargets + 1].Value : null;

        // The compiler of those forms took a word or a text, and an annotation takes no empty name.
        var unwritable =
            named
            && (
                sqlName!.Length == 0
                || code[afterTargets + 1].Kind is not (Lexeme.Word or Lexeme.Text)
            );

        var end = sqlName is null ? afterTargets : afterTargets + 2;

        return code.Is(end, ";")
            ? (
                new Statement(
                    isConstraint,
                    name,
                    arguments,
                    expression,
                    targets,
                    sqlName,
                    code[start].Start,
                    code[end].End
                )
                {
                    HasJoinedArguments = joined,
                    HasMalformedTargets = malformed,
                    HasUnwritableName = unwritable,
                    ExpressionSpan = SpanOf(expression, start + 3),
                },
                end + 1
            )
            : null;
    }

    private (int Start, int End) SpanOf(string expression, int first) =>
        expression.Length == 0
            ? default
            : (code[first].Start, code[first].Start + expression.Length);

    /// <summary>
    /// The names of <c>db(…)</c>, and where its <c>)</c> is, or -1 when it is not closed. No names when a ',' is
    /// missing or left over.
    /// </summary>
    public (List<string> Names, int Close) DatabaseNames(int db)
    {
        var names = new List<string>();

        var first = db + 2;
        var isList = true;

        for (var i = first; i < code.Count; i++)
        {
            if (code.Is(i, ")"))
            {
                // Name, ',', name: the last thing is a name.
                isList &= i == first || (i - first) % 2 == 1;

                return (isList ? names : [], i);
            }

            isList &= code.Is(i, ",") == ((i - first) % 2 == 1);

            if (code[i].Kind == Lexeme.Text)
            {
                names.Add(code[i].Value);
            }
            else if (!code.Is(i, ","))
            {
                break;
            }
        }

        return (names, -1);
    }

    private (
        List<(string? Name, Token Value)> Arguments,
        string Expression,
        int Next,
        bool Joined
    )? ReadParenthesized(int open, bool isCheck)
    {
        if (!code.Is(open, "("))
        {
            return ([], string.Empty, open, false);
        }

        var first = open + 1;
        var next = first;

        for (var depth = 1; depth > 0; next++)
        {
            if (next >= code.Count)
            {
                return null;
            }

            depth +=
                code.Is(next, "(") ? 1
                : code.Is(next, ")") ? -1
                : 0;
        }

        if (!isCheck)
        {
            var (arguments, joined) = Arguments(first, next - 1);

            return (arguments, string.Empty, next, joined);
        }

        var expression =
            next - 1 > first ? text[code[first].Start..code[next - 2].End] : string.Empty;

        return ([], expression, next, false);
    }

    private (List<(string? Name, Token Value)> Arguments, bool Joined) Arguments(
        int first,
        int close
    )
    {
        var arguments = new List<(string?, Token)>();
        var joined = false;

        for (var i = first; i < close; i++)
        {
            var name = code.Is(i + 1, "=") ? code[i].Value : null;
            i += name is null ? 0 : 2;
            var value = code[i];

            if (code.Is(i, "-") && i + 1 < close && code[i + 1].Kind == Lexeme.Number)
            {
                value = code[++i] with { Start = value.Start };
            }

            arguments.Add((name, value));
            var separated = code.Is(i + 1, ",");
            joined |= !separated && i + 1 < close;
            i += separated ? 1 : 0;
        }

        return (arguments, joined);
    }

    private (List<string> Targets, int Next, bool Malformed) ReadTargets(int on)
    {
        var targets = new List<string>();

        if (!code.Is(on, "on") || !code.Is(on + 1, "("))
        {
            return (targets, on, false);
        }

        var first = on + 2;
        var cursor = first;
        var malformed = false;

        for (; cursor < code.Count && !code.Is(cursor, ")"); cursor++)
        {
            // Name, ',', name; a ',' after the last one was read.
            malformed |= (cursor - first) % 2 == 0 ? !code.Word(cursor) : !code.Is(cursor, ",");

            if (!code.Is(cursor, ","))
            {
                targets.Add(code[cursor].Value);
            }
        }

        return (targets, cursor + 1, malformed);
    }
}

/// <summary>What is said about a text while it is converted.</summary>
internal sealed class Findings(string text, List<Note> notes)
{
    public void Leave(int at, string why) => Note(at, "left as it was: " + why);

    public void Note(int at, string message) =>
        notes.Add(new Note(Lines.NumberOf(text, at), message));
}

/// <summary>The annotation that generates what an old form did, or null, with the reason noted.</summary>
internal sealed class NewAnnotations(string text, Findings findings)
{
    public string? Of(Statement statement, bool targets = false)
    {
        if (statement.HasUnwritableName)
        {
            return Refuse(statement, "has no word or text after 'as' to be the name");
        }

        if (!statement.IsConstraint)
        {
            return statement.Arguments is [var (_, column)] && column.Kind == Lexeme.Text
                ? Column(statement, column)
                : Refuse(statement, "takes one text");
        }

        if (statement.Name == "check")
        {
            if (statement.Expression.Length == 0)
            {
                return Refuse(statement, "has no expression");
            }

            return Call("check", [statement.Expression], statement.SqlName);
        }

        var values = targets ? Members(statement) : Values(statement);

        return values is null ? null : Call(statement.Name, values, statement.SqlName);
    }

    // Written as annotations, what has no ',' between it would be read as a list it never was.
    private List<string>? Members(Statement statement)
    {
        if (!statement.HasMalformedTargets)
        {
            return [.. statement.Targets];
        }

        Refuse(statement, "has an 'on (…)' that is no list of members");

        return null;
    }

    // An empty name has always meant no name of its own: nothing replaces it.
    private string Column(Statement statement, Token name)
    {
        if (name.Value.Length > 0)
        {
            return $"@column({Source(name)})";
        }

        findings.Note(statement.Start, "an empty column name had no effect and was dropped");

        return string.Empty;
    }

    public static string? Table(List<string> names) =>
        names switch
        {
            [{ Length: > 0 } table] => $"@table(\"{table}\")",
            [var schema, var table] => $"@table(\"{table}\", schema: \"{schema}\")",
            _ => null,
        };

    private static string Call(string name, List<string> values, string? sqlName)
    {
        List<string> arguments = sqlName is null ? values : [.. values, $"name: \"{sqlName}\""];

        return arguments.Count == 0 ? $"@{name}" : $"@{name}({string.Join(", ", arguments)})";
    }

    // The arguments by their places. What the constraint does not take, the compiler refuses: dropped or filled in, it
    // would be another schema, so the statement stays as it is.
    private List<string>? Values(Statement statement)
    {
        var arguments = statement.Arguments;

        // Where a value is missing, what stands there instead would be written as one.
        if (arguments.Any(x => x.Value.Kind == Lexeme.Punctuation))
        {
            Refuse(statement, "has an argument that is no value");

            return null;
        }

        if (statement.HasJoinedArguments)
        {
            Refuse(statement, "has arguments without a ',' between them");

            return null;
        }

        var byPlace = arguments.All(x => x.Name is null);

        string[] bounds = statement.Name switch
        {
            "min" or "min_exclusive" => ["min"],
            "max" or "max_exclusive" => ["max"],
            "max_length" or "min_length" or "length" => ["value"],
            "range" => ["min", "max"],
            _ => [],
        };

        var takes = statement.Name switch
        {
            "primary" or "unique" or "concurrency" => arguments.Count == 0,
            "one_of" => arguments.Count > 0 && byPlace,
            "regex" => arguments is [(null or "pattern", _)],
            _ => bounds.Length > 0
                && arguments.Count == bounds.Length
                && (byPlace || bounds.All(x => arguments.Any(a => a.Name == x))),
        };

        if (!takes)
        {
            Refuse(statement, "does not take these arguments");

            return null;
        }

        return byPlace || bounds.Length == 0
            ? [.. arguments.Select(x => Source(x.Value))]
            : [.. bounds.Select(bound => Source(arguments.First(x => x.Name == bound).Value))];
    }

    private string? Refuse(Statement statement, string why)
    {
        findings.Leave(statement.Start, $"'{statement.Name}' {why}");

        return null;
    }

    private string Source(Token token) => text[token.Start..token.End];
}

/// <summary>Edits of one text that keep its layout and its comments.</summary>
internal sealed class SourceEditor(string text, GoqlCode code)
{
    private readonly List<Edit> _edits = [];

    public List<Edit> Edits => _edits;

    public void Replace(int start, int end, string replacement) =>
        _edits.Add(new Edit(start, end, replacement));

    /// <summary>
    /// Takes out the <c>db(…)</c> at <c>[start, end)</c>, with the blank that sets it apart. A comment before it or
    /// inside it stays.
    /// </summary>
    public void RemoveDatabaseName(int previousEnd, int start, int end)
    {
        var inside = code.Comments(start, end, []).Select(x => x.Value).ToList();

        if (inside.Count > 0)
        {
            ReplaceByComments(start, end, inside);
        }
        else if (code.Comments(previousEnd, start, []).Any())
        {
            RemoveWithinLine(start, end);
        }
        else
        {
            Replace(previousEnd, end, string.Empty);
        }
    }

    /// <summary>Takes a statement of an entity out, with the comments that are about it, which are returned.</summary>
    public List<string> Remove(Statement statement, out string? trailing)
    {
        var (start, end) = (statement.Start, statement.End);
        var leading = StartOfCommentsAlone(start);
        var lineStart = LineStart(leading ?? start);
        var trailingEnd = EndOfTrailingComments(end);
        var lineEnd = LineEnd(trailingEnd);
        trailing = trailingEnd == end ? null : text[end..trailingEnd].Trim();
        var inside = code.Comments(start, end, [statement]).Select(x => x.Value).ToList();

        var alone =
            string.IsNullOrWhiteSpace(text[lineStart..(leading ?? start)])
            && string.IsNullOrWhiteSpace(text[trailingEnd..lineEnd]);

        if (!alone)
        {
            RemoveWithinLine(start, trailingEnd);

            return inside;
        }

        List<string> above = leading is null ? [] : [text[leading.Value..start].Trim()];

        // Comment lines right above, with no blank line between, say something about it.
        while (StartOfCommentAbove(lineStart) is { } commentStart)
        {
            above.Insert(0, text[commentStart..lineStart].Trim());
            lineStart = commentStart;
        }

        RemoveLines(lineStart, lineEnd);

        return [.. above, .. inside];
    }

    /// <summary>Takes out an annotation, and its line when nothing else is on it.</summary>
    public void RemoveAnnotation(int start, int end)
    {
        var lineStart = LineStart(start);
        var lineEnd = LineEnd(end);

        if (
            string.IsNullOrWhiteSpace(text[lineStart..start])
            && string.IsNullOrWhiteSpace(text[end..lineEnd])
        )
        {
            var next = lineEnd < text.Length ? text.IndexOf('\n', lineEnd) + 1 : text.Length;
            Replace(lineStart, next, string.Empty);

            return;
        }

        RemoveWithinLine(start, end);
    }

    /// <summary>
    /// What stands between two places, to be written somewhere else: without the blanks around it, and with a line break
    /// after a comment that would take what follows.
    /// </summary>
    public string Moved(int start, int end)
    {
        var moved = text[start..end].Trim();

        return
            GoqlTokens.Of(moved) is [.., { Kind: Lexeme.Comment } last]
            && !last.Value.StartsWith("/*", StringComparison.Ordinal)
            ? moved + NewLine() + IndentOf(LineStart(start))
            : moved;
    }

    /// <summary>Puts annotations in front of the declaration that starts at <paramref name="at"/>.</summary>
    public void Before(int at, List<string> annotations, bool separateLine)
    {
        var lineStart = LineStart(at);
        var startsLine = string.IsNullOrWhiteSpace(text[lineStart..at]);
        var hasComments = annotations.Any(x => GoqlTokens.Of(x).Any(t => t.Kind == Lexeme.Comment));

        if ((separateLine && startsLine) || hasComments)
        {
            var indent = startsLine ? text[lineStart..at] : IndentOf(lineStart);
            var lead = startsLine ? string.Empty : NewLine() + indent;
            Replace(at, at, lead + string.Concat(annotations.Select(x => x + NewLine() + indent)));
        }
        else
        {
            Replace(at, at, string.Concat(annotations.Select(x => x + " ")));
        }
    }

    /// <summary>A member written with its annotations and comments, over as many lines as it had.</summary>
    public string Member(
        int at,
        string declaration,
        List<(int At, string Text, bool IsComment)> lines,
        bool multiline
    )
    {
        if (lines.Count == 0)
        {
            return declaration;
        }

        if (!multiline)
        {
            return string.Join(" ", lines.Select(x => x.Text)) + " " + declaration;
        }

        var lineStart = LineStart(at);
        var startsLine = string.IsNullOrWhiteSpace(text[lineStart..at]);
        var indent = startsLine ? text[lineStart..at] : IndentOf(lineStart);
        var written = new StringBuilder(startsLine ? string.Empty : NewLine() + indent);

        for (var i = 0; i < lines.Count; i++)
        {
            // A comment that trailed a statement stays on its line.
            var trails = i > 0 && lines[i].IsComment && SameLine(lines[i - 1].At, lines[i].At);

            if (i > 0)
            {
                written.Append(trails ? " " : NewLine() + indent);
            }

            written.Append(lines[i].Text);
        }

        return written.Append(NewLine()).Append(indent).Append(declaration).ToString();
    }

    // Where the comments that start on the line of 'end', one after the other, end; 'end' when there is none.
    private int EndOfTrailingComments(int end)
    {
        var last = end;

        foreach (var comment in code.CommentsAfter(end).TakeWhile(x => SameLine(last, x.Start)))
        {
            last = comment.End;
        }

        return last;
    }

    // Where the line starts that begins the comments which end the line above 'lineStart', or null when that line is
    // blank or does not end in comments that are alone on their lines.
    private int? StartOfCommentAbove(int lineStart)
    {
        if (lineStart == 0)
        {
            return null;
        }

        var previous = LineStart(lineStart - 1);
        var end = previous + text.AsSpan(previous, lineStart - previous).TrimEnd().Length;

        return StartOfCommentsAlone(end) is { } first ? LineStart(first) : null;
    }

    // Where the comments that end at 'end', one after the other on its line, begin; null when there is none, or code is
    // on their line before them.
    private int? StartOfCommentsAlone(int end)
    {
        var first = end;

        var touching = code.CommentsBefore(end)
            .TakeWhile(x => x.End >= first || IsBlankWithinLine(x.End, first));

        foreach (var comment in touching)
        {
            first = comment.Start;
        }

        return first < end && string.IsNullOrWhiteSpace(text[LineStart(first)..first])
            ? first
            : null;
    }

    private bool IsBlankWithinLine(int from, int to) =>
        SameLine(from, to) && string.IsNullOrWhiteSpace(text[from..to]);

    private void ReplaceByComments(int start, int end, List<string> comments)
    {
        var written = string.Join(
            " ",
            comments.Select(x => x.StartsWith("/*", StringComparison.Ordinal) ? x : x + NewLine())
        );

        // A comment that ends its line leaves what follows at the start of the next one.
        while (
            written.EndsWith(NewLine(), StringComparison.Ordinal)
            && end < text.Length
            && text[end] is ' ' or '\t'
        )
        {
            end++;
        }

        Replace(start, end, written);
    }

    private void RemoveWithinLine(int from, int to)
    {
        while (to < text.Length && text[to] is ' ' or '\t')
        {
            to++;
        }

        // At the end of a line, the blanks before it are the ones left over.
        if (to == text.Length || text[to] is '\r' or '\n')
        {
            while (from > 0 && text[from - 1] is ' ' or '\t')
            {
                from--;
            }
        }

        Replace(from, to, string.Empty);
    }

    private void RemoveLines(int lineStart, int lineEnd)
    {
        var lastBreak = Lines.NextBreak(text, lineEnd);
        var next = lastBreak < 0 ? text.Length : lastBreak + 1;

        // The blank line that set it apart from the members would be left before the closing brace.
        if (text[next..].TrimStart().StartsWith('}'))
        {
            while (
                lineStart > 0
                && string.IsNullOrWhiteSpace(text[LineStart(lineStart - 1)..lineStart])
                && !IsEdited(LineStart(lineStart - 1))
            )
            {
                lineStart = LineStart(lineStart - 1);
            }
        }

        Replace(lineStart, next, string.Empty);
    }

    private bool IsEdited(int position) => _edits.Any(x => x.Start <= position && position < x.End);

    private int LineStart(int position) => Lines.StartOf(text, position);

    private int LineEnd(int position)
    {
        var end = Lines.NextBreak(text, position);

        return end < 0 ? text.Length
            : end > position && text[end - 1] == '\r' ? end - 1
            : end;
    }

    private string IndentOf(int lineStart)
    {
        var end = lineStart;

        while (end < text.Length && text[end] is ' ' or '\t')
        {
            end++;
        }

        return text[lineStart..end];
    }

    public string NewLine() =>
        text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n"
        : text.Contains('\r') && !text.Contains('\n') ? "\r"
        : "\n";

    private bool SameLine(int from, int to) => !text[from..to].Any(GoqlTokens.IsLineEnd);
}

/// <summary>The value types of GoodbQL.</summary>
internal static class ValueTypes
{
    private static readonly string[] Names =
    [
        "String",
        "Char",
        "Byte",
        "Short",
        "Int",
        "Long",
        "Float",
        "Double",
        "Decimal",
        "Bool",
        "Uuid",
        "DateTime",
        "LocalDateTime",
        "Date",
        "Time",
        "Bytes",
        "Json",
        "JsonText",
    ];

    public static bool Contains(GoqlCode code, int i) => Names.Any(x => code.Is(i, x));

    public static bool Contains(string name) => Names.Contains(name);
}

/// <summary>Moves the <c>@order_by</c> and <c>@key</c> of a member into the parentheses after its type.</summary>
internal sealed class CollectionAnnotations(GoqlCode code, Findings findings, SourceEditor editor)
{
    public static bool StartAt(GoqlCode code, int i) =>
        code.Is(i, "@") && (code.Is(i + 1, "order_by") || code.Is(i + 1, "key"));

    /// <summary>Converts the annotations of the member that start at <paramref name="first"/>.</summary>
    /// <returns>The last token that was dealt with.</returns>
    public int Convert(int first)
    {
        var annotations = new List<(int At, int Close)>();
        var cursor = first;

        while (code.Is(cursor, "@"))
        {
            var close = code.SkipAnnotation(cursor) - 1;

            if (StartAt(code, cursor))
            {
                annotations.Add((cursor, close));
            }

            cursor = close + 1;
        }

        var last = cursor - 1;

        // A parameter of SQL, such as '@key', stands before no member.
        if (!code.Word(cursor) || !code.Is(cursor + 1, ":"))
        {
            return last;
        }

        if (WhyLeft(annotations, cursor) is { } why)
        {
            findings.Leave(code[first].Start, why);

            return last;
        }

        var options = annotations
            .OrderBy(x => code.Is(x.At + 1, "key"))
            .Select(x => Option(x.At, x.Close))
            .ToList();

        var closingAngle = Enumerable
            .Range(cursor, code.Count - cursor)
            .First(i => code.Is(i, ">"));

        var written = string.Join(", ", options);

        if (code.Is(closingAngle + 1, "("))
        {
            var separator = code.Is(closingAngle + 2, ")") ? string.Empty : ", ";
            var open = code[closingAngle + 1].End;
            editor.Replace(open, open, written + separator);
        }
        else
        {
            var end = code[closingAngle].End;
            editor.Replace(end, end, $"({written})");
        }

        foreach (var (at, close) in annotations)
        {
            editor.RemoveAnnotation(code[at].Start, code[close].End);
        }

        return last;
    }

    private string? WhyLeft(List<(int At, int Close)> annotations, int member)
    {
        var kind =
            code.Word(member) && code.Is(member + 1, ":") && code.Is(member + 3, "<")
                ? code[member + 2].Value
                : null;

        foreach (var (at, close) in annotations)
        {
            var name = code[at + 1].Value;
            var takes = name == "order_by" ? "List" : "Map";

            if (IsNamedType(member))
            {
                var type = code[member + 2].Value;
                var option = name == "order_by" ? "order" : "key";

                return $"'{type}' does not say that it is a {takes}; if it is an alias of one, write '{type}({option}: …)'";
            }

            if (kind != takes)
            {
                return $"'@{name}' is not before a {takes}, and was an error";
            }

            if (!NamesMembers(at + 3, close, many: name == "order_by"))
            {
                return $"'@{name}' was not given what it takes";
            }
        }

        return Enumerable.Range(member, code.Count - member).Any(i => code.Is(i, ">"))
            ? null
            : "the type of the member is not closed";
    }

    // 'member: Name', where the name may be an alias of a collection.
    private bool IsNamedType(int member) =>
        code.Word(member)
        && code.Is(member + 1, ":")
        && code.Word(member + 2)
        && !code.Is(member + 3, "<")
        && !ValueTypes.Contains(code, member + 2)
        && code[member + 2].Value is not ("Set" or "List" or "Bag" or "Map");

    // 'name', or for an order 'name [desc], …'.
    private bool NamesMembers(int from, int close, bool many)
    {
        var cursor = from;

        while (cursor < close && code.Word(cursor))
        {
            cursor += many && code.Is(cursor + 1, "desc") ? 2 : 1;

            if (cursor == close)
            {
                return true;
            }

            if (!many || !code.Is(cursor, ","))
            {
                return false;
            }

            cursor++;
        }

        return false;
    }

    private string Option(int at, int close)
    {
        var members = editor.Moved(code[at + 2].End, code[close].Start);

        if (code.Is(at + 1, "key"))
        {
            return $"key: {members}";
        }

        var isList = Enumerable.Range(at + 3, close - at - 3).Any(i => code.Is(i, ","));

        return isList ? $"order: [{members}]" : $"order: {members}";
    }
}

/// <summary>
/// Moves the annotations that stand in front of a member, a scalar or a module after its type or name (038). The member
/// is written on one line while that has at most 100 columns; a longer one keeps the first annotation on the line and
/// puts each other one on a line of its own.
/// </summary>
internal sealed class AfterType
{
    private const int Columns = 100;

    // Those of the compiler's catalogue and the two that are options now. A '@' before another word is not of GoodbQL, as
    // in a sentence that a string of C# holds.
    private static readonly string[] KnownNames =
    [
        "primary",
        "concurrency",
        "unique",
        "check",
        "one_of",
        "max",
        "min",
        "max_exclusive",
        "min_exclusive",
        "max_length",
        "min_length",
        "length",
        "range",
        "regex",
        "column",
        "table",
        "schema",
        "generated",
        "default",
        "index",
        "policy",
        "postgres",
        "sqlite",
        "order_by",
        "key",
    ];

    private readonly string _text;
    private readonly GoqlCode _code;
    private readonly SourceEditor _editor;
    private readonly bool _inline;

    private AfterType(string text, bool inline)
    {
        _text = text;
        _inline = inline || !Lines.HasBreak(text);
        _code = new GoqlCode(text);
        _editor = new SourceEditor(text, _code);
    }

    public static List<Edit> Edits(string text, bool inline, List<Note> notes)
    {
        var placing = new AfterType(text, inline);
        placing.Scan();

        return placing._editor.Edits;
    }

    /// <summary>Whether a text that cannot be read may hold an annotation.</summary>
    public static bool MayHoldAnnotations(string text) =>
        KnownNames.Any(x => text.Contains("@" + x, StringComparison.Ordinal));

    private void Scan()
    {
        for (var i = 0; i < _code.Count; i++)
        {
            // What a declaration already has is not in front of the next one, whether or not a ';' stands between.
            if (_code.EndOfDeclaration(i) is { } next)
            {
                i = next - 1;

                continue;
            }

            var run = Run(i);

            if (run.Count == 0)
            {
                continue;
            }

            var target = run[^1].Last + 1;

            // '@order_by' and '@key' that are still here were left, and said, by the rewriting of the older forms.
            var isLeft = run.Any(x => CollectionAnnotations.StartAt(_code, x.First));

            var isKnown = run.All(x => KnownNames.Any(name => _code.Is(x.First + 1, name)));

            if (isKnown && !isLeft && !_code.Is(i - 1, "=") && !_code.Is(i - 1, "("))
            {
                if (EndOfDeclaredType(target) is { } end)
                {
                    Move(run, target, end);
                }
            }

            i = target - 1;
        }
    }

    // The annotations that start at 'first', one after the other.
    private List<(int First, int Last)> Run(int first)
    {
        var run = new List<(int First, int Last)>();

        for (var i = first; _code.Is(i, "@") && _code.Word(i + 1); )
        {
            var last = _code.SkipAnnotation(i) - 1;
            run.Add((i, last));
            i = last + 1;
        }

        return run;
    }

    // The last token of what annotations at 'target' were in front of, or null when they are in their place there.
    private int? EndOfDeclaredType(int target)
    {
        if (_code.Word(target) && _code.Is(target + 1, ":"))
        {
            if (!_code.Word(target + 2))
            {
                return null;
            }

            return _code.EndOfTypeExpression(target + 2) - 1;
        }

        if (_code.Is(target, "module") && _code.Word(target + 1))
        {
            return target + 1;
        }

        if (
            _code.Is(target, "scalar")
            && _code.Is(target + 2, "extending")
            && _code.Word(target + 3)
        )
        {
            return _code.Is(target + 4, "(") ? _code.ClosingOf(target + 4) : target + 3;
        }

        return null;
    }

    private void Move(List<(int First, int Last)> run, int target, int end)
    {
        var start = _code[run[0].First].Start;
        var name = _code[target].Start;
        var lineStart = Lines.StartOf(_text, start);
        var before = _text[lineStart..start];

        // A statement of a migration may have its verb in front.
        var startsLine = before.Trim() is "" or "add" or "alter" or "restore" or "create";
        var indent = before[..(before.Length - before.TrimStart().Length)];

        var comments = _code
            .Comments(start, name, [])
            .Where(x =>
                !run.Any(a => x.Start > _code[a.First].Start && x.Start < _code[a.Last].End)
            )
            .Select(x => x.Value)
            .ToList();

        var already = AlreadyAfter(target, end + 1);
        var typeEnd = _code[end].End;
        var afterEnd = already.Count == 0 ? typeEnd : _code[already[^1].Last].End;

        // A comment among those after the type keeps them where they are.
        var joinsThem = !_code.Comments(typeEnd, afterEnd, []).Any();
        var replaced = joinsThem ? afterEnd : typeEnd;

        List<string> annotations = [.. TextsOf(run), .. joinsThem ? TextsOf(already) : []];

        var written =
            startsLine && !_inline
                ? Wrapped(
                    indent
                        + (before.Trim() is "" ? "" : before.Trim() + " ")
                        + _text[name..typeEnd],
                    annotations,
                    RestOfStatement(target, replaced),
                    indent + Step(run[0].First, indent)
                )
                : OnOneLine(annotations);

        WriteInFront(start, name, lineStart, indent, startsLine, comments);
        _editor.Replace(typeEnd, replaced, written);
    }

    // The annotations that stand after the type already. Those of a module or a scalar stand on its line, or end in its
    // ';'.
    private List<(int First, int Last)> AlreadyAfter(int target, int first)
    {
        var run = Run(first);

        return _code.StartsMember(target) || run.Count == 0 || _code.Is(run[^1].Last + 1, ";")
            ? run
            : [.. run.TakeWhile(x => !_code.StartsLine(x.First))];
    }

    // What follows the type on a line of its own: on it while the whole has at most 100 columns, or else with each
    // annotation after the first on a further line.
    private string Wrapped(string line, List<string> annotations, string rest, string furtherIndent)
    {
        var written = OnOneLine(annotations);

        var fits = !Lines.HasBreak(written) && (line + written + rest).Length <= Columns;

        return annotations.Count == 1 || fits
            ? written
            : " " + string.Join(_editor.NewLine() + furtherIndent, annotations);
    }

    private static string OnOneLine(List<string> annotations) =>
        string.Concat(annotations.Select(x => " " + x));

    // What is left in the place of the annotations: their comments, before the member.
    private void WriteInFront(
        int start,
        int name,
        int lineStart,
        string indent,
        bool startsLine,
        List<string> comments
    )
    {
        var written = new StringBuilder();

        foreach (var comment in comments)
        {
            var endsLine =
                !comment.StartsWith("/*", StringComparison.Ordinal) || (startsLine && !_inline);

            written.Append(comment).Append(endsLine ? _editor.NewLine() + indent : " ");
        }

        var verb = _text[(lineStart + indent.Length)..start];

        if (startsLine && verb.Length > 0 && written.Length > 0)
        {
            // Before the verb, which belongs to the member.
            _editor.Replace(
                lineStart + indent.Length,
                lineStart + indent.Length,
                written.ToString()
            );
            _editor.Replace(start, name, string.Empty);

            return;
        }

        _editor.Replace(start, name, written.ToString());
    }

    private IEnumerable<string> TextsOf(List<(int First, int Last)> run) =>
        run.Select(x => _text[_code[x.First].Start.._code[x.Last].End]);

    // What follows on the line up to the end of the declaration, such as the value of a migration.
    private string RestOfStatement(int target, int from)
    {
        var end = _code.EndOfDeclaration(target) ?? target;
        var last = _code.Is(end, ";") ? end : end - 1;
        var rest = _code[last].End > from ? _text[from.._code[last].End] : string.Empty;

        return Lines.HasBreak(rest) ? string.Empty : rest;
    }

    // One level: what the member is indented by beyond the line that opens its body, or two blanks.
    private string Step(int member, string indent)
    {
        var depth = 0;

        for (var i = member - 1; i >= 0; i--)
        {
            depth +=
                _code.Is(i, "}") ? 1
                : _code.Is(i, "{") ? -1
                : 0;

            if (depth < 0)
            {
                var line = _text[Lines.StartOf(_text, _code[i].Start).._code[i].Start];
                var outer = line.Length - line.TrimStart().Length;

                if (indent.Length > outer)
                {
                    return indent[outer..];
                }

                break;
            }
        }

        return indent.Contains('\t') ? "\t" : "  ";
    }
}

/// <summary>Finds the old forms of one GoodbQL text and says what replaces them.</summary>
internal sealed class GoqlDocument
{
    private readonly string _text;
    private readonly GoqlCode _code;
    private readonly OldStatements _old;
    private readonly Findings _findings;
    private readonly NewAnnotations _annotations;
    private readonly SourceEditor _editor;
    private readonly HashSet<int> _converted = [];
    private readonly bool _inline;

    private GoqlDocument(string text, bool inline, List<Note> notes)
    {
        _text = text;
        _inline = inline || !Lines.HasBreak(text);
        _code = new GoqlCode(text);
        _old = new OldStatements(text, _code);
        _findings = new Findings(text, notes);
        _annotations = new NewAnnotations(text, _findings);
        _editor = new SourceEditor(text, _code);
    }

    /// <summary>
    /// The edits that turn <paramref name="text"/> into the new forms. With <paramref name="inline"/>, the annotations
    /// of an entity go on its line, as a C# string of one line wants them.
    /// </summary>
    public static List<Edit> Edits(string text, bool inline, List<Note> notes)
    {
        var document = new GoqlDocument(text, inline, notes);
        document.Scan();

        return document._editor.Edits;
    }

    private void Scan()
    {
        for (var i = 0; i < _code.Count; i++)
        {
            if (_converted.Contains(i))
            {
                continue;
            }

            if (CollectionAnnotations.StartAt(_code, i))
            {
                Skip(i, new CollectionAnnotations(_code, _findings, _editor).Convert(i));
            }
            else if (
                _code.Is(i, "module")
                && _code.Word(i + 1)
                && _code.Is(i + 2, "db")
                && _code.Is(i + 3, "(")
            )
            {
                ConvertModule(i);
            }
            else if (
                _code.Is(i, "scalar")
                && _code.Word(i + 1)
                && _code.Is(i + 2, "extending")
                && _code.Word(i + 3)
            )
            {
                ConvertScalar(i);
            }
            else if (_code.Is(i, "entity") && _code.Word(i + 1) && !_code.Is(i + 1, "extending"))
            {
                ConvertEntity(i);
            }
            else if (StartsMember(i))
            {
                ConvertMember(i);
            }
            else if (StartsModifiers(i))
            {
                ConvertModifiers(i);
            }
            else if (IsEmptyBlockOfValueType(i))
            {
                _findings.Leave(
                    _code[i].Start,
                    $"'{_code[i].Value}: {_code[i + 2].Value} {{}}' outside an entity: if it is a member, end it in ';'"
                );
            }
            else if (_old.StartsAt(i) && (_old.Read(i) is not null || HasArgumentsOrEnd(i)))
            {
                // Its entity is not in this text, so there is nowhere to move it to.
                _findings.Leave(
                    _code[i].Start,
                    $"'{_code[i].Value} …' without its entity: move it by hand in front of the entity"
                );
            }
        }
    }

    private void ConvertModule(int module)
    {
        var (names, close) = _old.DatabaseNames(module + 2);

        if (close < 0)
        {
            _findings.Leave(_code[module].Start, "db(…) is not closed");

            return;
        }

        if (names is not [{ Length: > 0 } schema])
        {
            _findings.Leave(
                _code[module].Start,
                "db(…) after 'module' takes one name, and was an error otherwise"
            );

            return;
        }

        _editor.RemoveDatabaseName(
            _code[module + 1].End,
            _code[module + 2].Start,
            _code[close].End
        );

        _editor.Before(_code[module].Start, [$"@schema(\"{schema}\")"], separateLine: !_inline);
    }

    private void ConvertScalar(int scalar)
    {
        var open = scalar + 4;

        if (!_code.Is(open, "{"))
        {
            return;
        }

        var (statements, close) = _old.Block(open);

        if (close < 0)
        {
            _findings.Leave(
                _code[scalar].Start,
                "the block of the scalar holds more than constraints"
            );

            Skip(open, EndOfBlock(open));

            return;
        }

        // What is said about the block is said once, whether or not it is converted.
        Skip(open, close);

        var annotations = new List<string>();

        foreach (var statement in statements)
        {
            if (!statement.IsConstraint)
            {
                _findings.Note(
                    statement.Start,
                    $"'annotation {statement.Name}' of a scalar had no effect and was dropped"
                );
            }
            else if (statement.Targets.Count > 0)
            {
                _findings.Leave(
                    statement.Start,
                    $"'constraint {statement.Name}' of a scalar names no member: remove 'on (…)'"
                );

                return;
            }
            else if (_annotations.Of(statement) is { } annotation)
            {
                annotations.Add(annotation);
            }
            else
            {
                return;
            }
        }

        var comments = _code
            .Comments(_code[open].Start, _code[close].End, statements)
            .Select(x => x.Value)
            .ToList();

        _editor.Replace(_code[scalar + 3].End, _code[close].End, ";");
        var multiline = !_inline && Lines.HasBreak(_text[_code[open].Start.._code[close].End]);

        _editor.Before(
            _code[scalar].Start,
            [.. comments, .. annotations],
            separateLine: multiline || comments.Count > 0
        );
    }

    private void ConvertEntity(int entity)
    {
        var first = entity > 0 && _code.Is(entity - 1, "abstract") ? entity - 1 : entity;
        var cursor = entity + 2;

        while (
            cursor < _code.Count
            && (
                _code.Is(cursor, "extending")
                || _code.Is(cursor, ",")
                || _code.Is(cursor - 1, "extending")
                || _code.Is(cursor - 1, ",")
            )
        )
        {
            cursor++;
        }

        var annotations = new List<string>();

        if (_code.Is(cursor, "db") && _code.Is(cursor + 1, "("))
        {
            if (
                ConvertEntityTable(cursor, _code[entity + 1].Value, first != entity)
                is not var (table, next)
            )
            {
                return;
            }

            if (table is not null)
            {
                annotations.Add(table);
            }

            cursor = next;
        }

        // A header alone, as a C# string may hold it, has no body to take statements out of.
        if (_code.Is(cursor, "{"))
        {
            annotations.AddRange(MoveStatements(cursor));
        }

        if (annotations.Count > 0)
        {
            _editor.Before(_code[first].Start, annotations, separateLine: !_inline);
        }
    }

    // Takes out the `db(…)` of an entity: the '@table' that replaces it, if any, and where the header goes on.
    private (string? Table, int Next)? ConvertEntityTable(int db, string entity, bool isAbstract)
    {
        var (names, close) = _old.DatabaseNames(db);

        if (close < 0 || names is not ([_] or [{ Length: > 0 }, { Length: > 0 }]))
        {
            _findings.Leave(
                _code[db].Start,
                "db(…) after an entity takes a table, or a schema and a table, and was an error otherwise"
            );

            return null;
        }

        _editor.RemoveDatabaseName(_code[db - 1].End, _code[db].Start, _code[close].End);
        var table = NewAnnotations.Table(names);

        if (isAbstract && table is not null)
        {
            _findings.Note(
                _code[db].Start,
                $"db(…) of abstract entity '{entity}' had no effect and was dropped"
            );

            return (null, close + 1);
        }

        return (table, close + 1);
    }

    // Takes the statements out of the body of an entity, and returns what goes in front of it.
    private List<string> MoveStatements(int open)
    {
        var annotations = new List<string>();
        var depth = 0;

        for (var i = open; i < _code.Count; i++)
        {
            depth +=
                _code.Is(i, "{") ? 1
                : _code.Is(i, "}") ? -1
                : 0;

            if (depth == 0)
            {
                break;
            }

            if (depth != 1 || !_old.StartsAt(i) || _code.Is(i - 1, ":"))
            {
                continue;
            }

            if (_old.Read(i) is not var (statement, next))
            {
                _findings.Leave(_code[i].Start, $"'{_code[i].Value} …' could not be read");

                continue;
            }

            Skip(i, next - 1);
            i = next - 1;
            Move(statement, annotations);
        }

        return annotations;
    }

    private void Move(Statement statement, List<string> annotations)
    {
        var movable =
            statement.IsConstraint
            && (
                (statement.Name == "check" && statement.Targets.Count == 0)
                || (
                    statement.Name is "primary" or "unique"
                    && statement.Targets.Count > 0
                    && statement.Arguments.Count == 0
                )
            );

        if (!movable)
        {
            _findings.Leave(
                statement.Start,
                $"'{(statement.IsConstraint ? "constraint" : "annotation")} {statement.Name}' of an entity had no effect: remove it, or put it before its member"
            );

            return;
        }

        if (_annotations.Of(statement, targets: statement.Name != "check") is { } annotation)
        {
            var comments = _editor.Remove(statement, out var trailing);
            annotations.AddRange(comments);
            annotations.Add(trailing is null ? annotation : $"{annotation} {trailing}");
        }
    }

    // `name: Type {` is how other things are written too: an empty block is a member's only inside an entity.
    private bool StartsMember(int name)
    {
        if (!_code.Word(name) || !_code.Is(name + 1, ":") || !_code.Word(name + 2))
        {
            return false;
        }

        var open = _code.EndOfType(name + 2);

        return _code.Is(open, "{")
            && (_old.StartsAt(open + 1) || (_code.Is(open + 1, "}") && _code.IsInEntityBody(name)));
    }

    // `name: Type primary`, removed in 012. Only in an entity, as the words may follow a type elsewhere.
    private bool StartsModifiers(int name) =>
        _code.Word(name)
        && _code.Is(name + 1, ":")
        && _code.Word(name + 2)
        && IsModifier(_code.EndOfType(name + 2))
        && _code.IsInEntityBody(name);

    // Before a ':' the word names the member that follows.
    private bool IsModifier(int i) =>
        (_code.Is(i, "primary") || _code.Is(i, "concurrency") || _code.Is(i, "db"))
        && !_code.Is(i + 1, ":");

    private void ConvertModifiers(int name)
    {
        var first = _code.EndOfType(name + 2);
        var annotations = new List<string>();
        var cursor = first;

        while (IsModifier(cursor))
        {
            if (!_code.Is(cursor, "db"))
            {
                annotations.Add($"@{_code[cursor].Value}");
                cursor++;

                continue;
            }

            if (!_code.Is(cursor + 1, "("))
            {
                cursor++;

                continue;
            }

            var (names, close) = _old.DatabaseNames(cursor);

            if (close < 0)
            {
                _findings.Leave(_code[cursor].Start, "db(…) is not closed");

                return;
            }

            // Without a name it said nothing.
            if (names is [{ Length: > 0 } column, ..])
            {
                annotations.Add($"@column(\"{column}\")");
            }

            cursor = close + 1;
        }

        Skip(first, cursor - 1);

        _editor.Replace(
            _code[first - 1].End,
            _code[cursor - 1].End,
            string.Concat(annotations.Select(x => " " + x))
        );
    }

    // What tells an old form that cannot be read, such as one without its ';', from the words of a sentence.
    private bool HasArgumentsOrEnd(int keyword) =>
        _code.Is(keyword + 2, "(") || _code.Is(keyword + 2, ";");

    // Not converted, as other things are written so; said, as a member in a fragment is written so too.
    private bool IsEmptyBlockOfValueType(int name)
    {
        if (!_code.Word(name) || !_code.Is(name + 1, ":") || !ValueTypes.Contains(_code, name + 2))
        {
            return false;
        }

        var open = _code.EndOfType(name + 2);

        return _code.Is(open, "{") && _code.Is(open + 1, "}");
    }

    private void ConvertMember(int name)
    {
        var open = _code.EndOfType(name + 2);
        var (statements, close) = _old.Block(open);

        if (close < 0)
        {
            _findings.Leave(
                _code[name].Start,
                $"the block of '{_code[name].Value}' holds more than constraints and annotations"
            );

            Skip(open, EndOfBlock(open));

            return;
        }

        Skip(open, close);

        if (WhyLeft(name, statements) is { } why)
        {
            _findings.Leave(_code[name].Start, why);

            return;
        }

        var lines = new List<(int At, string Text, bool IsComment)>();

        foreach (var statement in statements)
        {
            if (!statement.IsConstraint && statement.Name != "column")
            {
                _findings.Leave(statement.Start, $"unknown annotation '{statement.Name}'");

                return;
            }

            if (_annotations.Of(statement) is not { } annotation)
            {
                return;
            }

            if (annotation.Length > 0)
            {
                lines.Add((statement.Start, annotation, false));
            }
        }

        // A comment before the block is part of the declaration, which is written with it.
        lines.AddRange(
            _code
                .Comments(_code[open - 1].End, _code[close].End, statements)
                .Select(x => (x.Start, x.Value, true))
        );

        lines.Sort((a, b) => a.At.CompareTo(b.At));
        WriteMember(name, open, close, lines);
    }

    // Why a block of a member that reads as one cannot be converted.
    private string? WhyLeft(int name, List<Statement> statements)
    {
        var member = _code[name].Value;

        if (_code.Is(name + 3, "<") && statements.Count > 0)
        {
            return $"collection '{member}' takes no constraint or annotation: remove them";
        }

        if (_code.DeclaresEntity(_code[name + 2].Value) && statements.Any(x => x.IsConstraint))
        {
            return $"reference '{member}' takes no constraint: remove them";
        }

        return statements.Any(x => x.Targets.Count > 0)
            ? $"'{member}' has a constraint 'on (…)', which was ignored over a member: move it in front of the entity"
            : null;
    }

    private void WriteMember(
        int name,
        int open,
        int close,
        List<(int At, string Text, bool IsComment)> lines
    )
    {
        var declaration = _text[_code[name].Start.._code[open - 1].End] + ";";
        var block = _text[_code[name].Start.._code[close].End];

        // What goes in front of this member would go on with the one that a new line ended.
        if (lines.Any(x => !x.IsComment) && FollowsOpenMember(name))
        {
            _editor.Replace(_code[name - 1].End, _code[name - 1].End, ";");
        }

        // A `;` after the block was tolerated nowhere, but costs nothing to take.
        var end = _code.Is(close + 1, ";") ? _code[close + 1].End : _code[close].End;

        _editor.Replace(
            _code[name].Start,
            end,
            _editor.Member(
                _code[name].Start,
                declaration,
                lines,
                multiline: Lines.HasBreak(block) || lines.Any(x => x.IsComment)
            )
        );
    }

    // Whether the member before this one goes on up to it, with no ';' between them.
    private bool FollowsOpenMember(int name) =>
        Enumerable.Range(0, name).Any(i => _code.StartsMember(i) && _code.EndOfMember(i) == name);

    // The '}' that closes the brace at <paramref name="open"/>, or the last token.
    private int EndOfBlock(int open)
    {
        var depth = 0;

        for (var i = open; i < _code.Count; i++)
        {
            depth +=
                _code.Is(i, "{") ? 1
                : _code.Is(i, "}") ? -1
                : 0;

            if (depth == 0)
            {
                return i;
            }
        }

        return _code.Count - 1;
    }

    private void Skip(int first, int last)
    {
        for (var i = first; i <= last; i++)
        {
            _converted.Add(i);
        }
    }
}

/// <summary>
/// The <c>sql</c> blocks of a migration. Their bodies are SQL, so where one ends is read by the rules of its database,
/// as the compiler reads it, and nothing inside is converted.
/// </summary>
internal static class SqlBlocks
{
    // What names something: the 'sql' that follows is a name, and the '{' after it opens no body.
    private static readonly string[] Namers =
    [
        "entity",
        "module",
        "scalar",
        "trait",
        "struct",
        "record",
        "group",
        "query",
        "mutation",
    ];

    /// <summary>The header of one block, and where its body is.</summary>
    private sealed record Block(int Start, DatabaseList? List, int BodyStart, int BodyEnd);

    /// <summary>The list of the removed <c>sql(…)</c>: the one database it names, or empty when it names both.</summary>
    private sealed record DatabaseList(string Database, int End, bool HasComment);

    /// <summary>Writes each database of a list before its <c>sql</c>.</summary>
    public static List<Edit> Edits(string text, bool inline, List<Note> notes)
    {
        var edits = new List<Edit>();

        foreach (var block in Of(text))
        {
            if (block.List is not { } list)
            {
                continue;
            }

            if (list.HasComment)
            {
                var line = Lines.NumberOf(text, block.Start);

                notes.Add(
                    new Note(line, "a list of databases holds a comment: write the block by hand")
                );

                continue;
            }

            var written = list.Database.Length == 0 ? "sql" : list.Database + "::sql";
            edits.Add(new Edit(block.Start, list.End, written));
        }

        return edits;
    }

    /// <summary>The text with every body blanked, so that nothing else reads it; every place stays where it was.</summary>
    public static string Blanked(string text)
    {
        var blanked = text.ToCharArray();

        foreach (var block in Of(text))
        {
            for (var i = block.BodyStart; i < block.BodyEnd; i++)
            {
                if (!GoqlTokens.IsLineEnd(blanked[i]))
                {
                    blanked[i] = ' ';
                }
            }
        }

        return new string(blanked);
    }

    private static IEnumerable<Block> Of(string text)
    {
        var previous = string.Empty;
        var database = string.Empty;
        var isExtending = false;
        var i = 0;

        while (i < text.Length)
        {
            var afterTrivia = SkipTrivia(text, i);

            if (afterTrivia > i)
            {
                i = afterTrivia;

                continue;
            }

            if (text[i] == '"')
            {
                i = SkipString(text, i);
                previous = "\"";

                continue;
            }

            var end = EndOfWord(text, i);

            if (end == i)
            {
                var length = i + 1 < text.Length && text[i] == ':' && text[i + 1] == ':' ? 2 : 1;
                database = length == 2 ? previous : database;
                previous = text.Substring(i, length);
                isExtending &= previous is not ("{" or ";" or "}");
                i += length;

                continue;
            }

            var word = text[i..end];
            isExtending |= word == "extending";

            if (word == "sql" && !isExtending && previous != "." && !Namers.Contains(previous))
            {
                var named = previous == "::" ? database : string.Empty;

                if (BlockAt(text, i, end, named) is { } block)
                {
                    yield return block;

                    i = block.BodyEnd;
                    previous = "}";

                    continue;
                }
            }

            previous = word;
            i = end;
        }
    }

    // 'sql {' or 'sql(postgres, sqlite) {'; null when no body follows.
    private static Block? BlockAt(string text, int start, int afterKeyword, string database)
    {
        var at = SkipAllTrivia(text, afterKeyword);
        var hasList = at < text.Length && text[at] == '(';
        var list = hasList ? ListAt(text, at) : null;

        if (hasList && list is null)
        {
            return null;
        }

        var brace = list is null ? at : SkipAllTrivia(text, list.End);

        if (brace >= text.Length || text[brace] != '{')
        {
            return null;
        }

        var isSqlite = (list?.Database ?? database) == "sqlite";

        return new Block(start, list, brace + 1, EndOfBody(text, brace + 1, isSqlite));
    }

    // '(postgres)' and the like, from its '('; null when it is no list of databases.
    private static DatabaseList? ListAt(string text, int open)
    {
        var named = new HashSet<string>(StringComparer.Ordinal);
        var hasComment = false;
        var i = open + 1;

        while (i < text.Length && text[i] != ')')
        {
            var next = SkipTrivia(text, i);
            var end = EndOfWord(text, i);

            if (next > i)
            {
                hasComment |= text[i] is '#' or '/';
                i = next;
            }
            else if (end > i && text[i..end] is "postgres" or "sqlite")
            {
                named.Add(text[i..end]);
                i = end;
            }
            else if (text[i] == ',')
            {
                i++;
            }
            else
            {
                return null;
            }
        }

        if (i >= text.Length || named.Count == 0)
        {
            return null;
        }

        var database = named.Count == 1 ? named.First() : string.Empty;

        return new DatabaseList(database, i + 1, hasComment);
    }

    // The '}' that closes the body, counting braces outside of what the database reads as one piece.
    private static int EndOfBody(string text, int start, bool isSqlite)
    {
        var braces = 0;
        var i = start;

        while (i < text.Length)
        {
            if (text[i] == '}' && braces == 0)
            {
                return i;
            }

            braces += text[i] switch
            {
                '{' => 1,
                '}' => -1,
                _ => 0,
            };

            i = isSqlite ? EndOfSqlitePiece(text, i) : EndOfPostgresPiece(text, i);
        }

        return text.Length;
    }

    // Where what PostgreSQL reads as one piece from 'at' ends.
    private static int EndOfPostgresPiece(string text, int at) =>
        text[at] switch
        {
            '-' when Follows(text, at, '-') => EndOfSqlLine(text, at, ['\n', '\r']),
            '/' when Follows(text, at, '*') => EndOfSqlComment(text, at, nests: true),
            '\'' or '"' => EndOfQuoted(text, at, text[at], escapes: false),
            '$' => EndOfDollarQuoted(text, at),
            var c when char.IsAsciiDigit(c) => EndOfNumber(text, at),
            var c when IsSqlName(c) => EndOfPostgresWord(text, at),
            _ => at + 1,
        };

    // The same for SQLite, whose line comments end at '\n' alone and whose block comments do not nest.
    private static int EndOfSqlitePiece(string text, int at) =>
        text[at] switch
        {
            '-' when Follows(text, at, '-') => EndOfSqlLine(text, at, ['\n']),
            '/' when Follows(text, at, '*') => EndOfSqlComment(text, at, nests: false),
            '\'' or '"' or '`' => EndOfQuoted(text, at, text[at], escapes: false),
            '[' => EndOfBracketed(text, at),
            '$' or '@' or ':' or '#' when at + 1 < text.Length && IsSqlName(text[at + 1]) =>
                EndOfVariable(text, at),
            var c when char.IsAsciiDigit(c) => EndOfNumber(text, at),
            var c when IsSqlName(c) && c != '$' => EndOfSqlName(text, at),
            _ => at + 1,
        };

    private static bool Follows(string text, int at, char next) =>
        at + 1 < text.Length && text[at + 1] == next;

    private static int EndOfSqlLine(string text, int start, char[] breaks)
    {
        var end = text.IndexOfAny(breaks, start);

        return end < 0 ? text.Length : end;
    }

    private static int EndOfBracketed(string text, int start)
    {
        var close = text.IndexOf(']', start);

        return close < 0 ? text.Length : close + 1;
    }

    // A '$' ends a number: what follows it may open a dollar quote.
    private static int EndOfNumber(string text, int start)
    {
        var i = start;

        while (i < text.Length && IsSqlName(text[i]) && text[i] != '$')
        {
            i++;
        }

        return i;
    }

    private static int EndOfSqlName(string text, int start)
    {
        var i = start;

        while (i < text.Length && IsSqlName(text[i]))
        {
            i++;
        }

        return i;
    }

    // Only a whole word 'E' starts a string with backslash escapes.
    private static int EndOfPostgresWord(string text, int start)
    {
        var end = EndOfSqlName(text, start);
        var isEscape = end == start + 1 && text[start] is 'e' or 'E';

        return isEscape && end < text.Length && text[end] == '\''
            ? EndOfQuoted(text, end, '\'', escapes: true)
            : end;
    }

    private static bool IsSqlName(char c) =>
        char.IsAsciiLetterOrDigit(c) || c is '_' or '$' || c >= '\u0080';

    private static int EndOfSqlComment(string text, int start, bool nests)
    {
        var depth = 1;
        var i = start + 2;

        while (depth > 0 && i < text.Length)
        {
            if (string.CompareOrdinal(text, i, "*/", 0, 2) == 0)
            {
                depth--;
                i += 2;
            }
            else if (nests && string.CompareOrdinal(text, i, "/*", 0, 2) == 0)
            {
                depth++;
                i += 2;
            }
            else
            {
                i++;
            }
        }

        return i;
    }

    // The quote doubled stands for itself.
    private static int EndOfQuoted(string text, int start, char quote, bool escapes)
    {
        var i = start + 1;

        while (i < text.Length)
        {
            if (escapes && text[i] == '\\')
            {
                i += 2;
            }
            else if (text[i] != quote)
            {
                i++;
            }
            else if (i + 1 < text.Length && text[i + 1] == quote)
            {
                i += 2;
            }
            else if (escapes && ContinuationAfter(text, i + 1) is { } continued)
            {
                i = continued + 1;
            }
            else
            {
                return i + 1;
            }
        }

        return text.Length;
    }

    // The quote that goes on with a string that closed before 'start': only blanks and '--' comments, with a new line
    // among them, stand between. PostgreSQL reads the next part of an E'…' by the same rules.
    private static int? ContinuationAfter(string text, int start)
    {
        var hasNewLine = false;
        var i = start;

        while (i < text.Length)
        {
            if (text[i] is '\n' or '\r')
            {
                hasNewLine = true;
                i++;
            }
            else if (text[i] is ' ' or '\t' or '\f' or '\v')
            {
                i++;
            }
            else if (string.CompareOrdinal(text, i, "--", 0, 2) == 0)
            {
                while (i < text.Length && text[i] is not ('\n' or '\r'))
                {
                    i++;
                }
            }
            else
            {
                return hasNewLine && text[i] == '\'' ? i : null;
            }
        }

        return null;
    }

    // '$tag$ … $tag$'; otherwise the '$' stands alone, as in '$1'.
    private static int EndOfDollarQuoted(string text, int start)
    {
        var end = start + 1;

        if (end < text.Length && char.IsAsciiDigit(text[end]))
        {
            while (end < text.Length && char.IsAsciiDigit(text[end]))
            {
                end++;
            }

            return end;
        }

        while (end < text.Length && text[end] != '$' && IsSqlName(text[end]))
        {
            end++;
        }

        if (end >= text.Length || text[end] != '$')
        {
            return start + 1;
        }

        var delimiter = text[start..(end + 1)];
        var close = text.IndexOf(delimiter, end + 1, StringComparison.Ordinal);

        return close < 0 ? text.Length : close + delimiter.Length;
    }

    // '$name', '@name', ':name' and '#name' of SQLite, with the '::' and the '(…)' without blanks that such a name takes.
    private static int EndOfVariable(string text, int start)
    {
        var i = start + 1;

        while (
            i < text.Length
            && (IsSqlName(text[i]) || string.CompareOrdinal(text, i, "::", 0, 2) == 0)
        )
        {
            i += text[i] == ':' ? 2 : 1;
        }

        if (i >= text.Length || text[i] != '(')
        {
            return i;
        }

        var end = i + 1;

        while (end < text.Length && text[end] != ')' && !char.IsWhiteSpace(text[end]))
        {
            end++;
        }

        return end < text.Length && text[end] == ')' ? end + 1 : end;
    }

    private static int EndOfWord(string text, int start)
    {
        var i = start;

        while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_'))
        {
            i++;
        }

        return i;
    }

    // One blank or one comment of GoodbQL; the start when there is none.
    private static int SkipTrivia(string text, int start)
    {
        if (start >= text.Length)
        {
            return start;
        }

        if (char.IsWhiteSpace(text[start]))
        {
            return start + 1;
        }

        if (text[start] == '#' || string.CompareOrdinal(text, start, "//", 0, 2) == 0)
        {
            var i = start;

            while (i < text.Length && !GoqlTokens.IsLineEnd(text[i]))
            {
                i++;
            }

            return i;
        }

        if (string.CompareOrdinal(text, start, "/*", 0, 2) == 0)
        {
            return EndOfSqlComment(text, start, nests: false);
        }

        return start;
    }

    private static int SkipAllTrivia(string text, int start)
    {
        var at = start;

        while (SkipTrivia(text, at) is var next && next > at)
        {
            at = next;
        }

        return at;
    }

    private static int SkipString(string text, int start)
    {
        var i = start + 1;

        while (i < text.Length && text[i] != '"')
        {
            i += text[i] == '\\' ? 2 : 1;
        }

        return Math.Min(i + 1, text.Length);
    }
}

/// <summary>
/// Rewrites <c>on conflict</c> clauses into <c>matched by … else</c> (083 FR-025), preserving comments between the
/// insert block and the clause as well as comments inside the clause.
/// </summary>
internal sealed class OnConflictRewriter
{
    private readonly string _text;
    private readonly GoqlCode _code;
    private readonly Findings _findings;
    private readonly SourceEditor _editor;
    private readonly bool _isInline;

    private OnConflictRewriter(string text, bool inline, List<Note> notes)
    {
        _isInline = inline;
        _text = text;
        _code = new GoqlCode(text);
        _findings = new Findings(text, notes);
        _editor = new SourceEditor(text, _code);
    }

    public static List<Edit> Edits(string text, bool inline, List<Note> notes)
    {
        var rewriter = new OnConflictRewriter(text, inline, notes);
        rewriter.Scan();

        return rewriter._editor.Edits;
    }

    private void Scan()
    {
        for (var i = 0; i + 1 < _code.Count; i++)
        {
            if (!_code.Is(i, "on") || !_code.Is(i + 1, "conflict"))
            {
                continue;
            }

            if (ConvertAt(i) is { } next)
            {
                i = next;
            }
        }
    }

    // In a string of C# the words may be prose, such as the name of a test. A piece of a clause has a target, or is
    // 'ignore' with nothing after it but the end of the insert or its result.
    private bool IsPieceOfClause(int onIndex) =>
        _code.Is(onIndex + 2, "(")
        || _code.Is(onIndex + 2, "ignore")
            && (
                onIndex + 3 == _code.Count
                || _code.Is(onIndex + 3, "}")
                || _code.Is(onIndex + 3, "returning")
            );

    private int? ConvertAt(int onIndex)
    {
        var openBrace = InsertBlockBefore(onIndex);

        if (openBrace < 0)
        {
            if (_isInline && !IsPieceOfClause(onIndex))
            {
                return null;
            }

            _findings.Leave(_code[onIndex].Start, "'on conflict' has no 'insert' block before it");

            return null;
        }

        var cursor = onIndex + 2;
        string? targetText = null;
        int? targetStart = null;
        int? targetEnd = null;

        if (_code.Is(cursor, "("))
        {
            var closeParen = _code.ClosingOf(cursor);

            if (!_code.Is(closeParen, ")"))
            {
                _findings.Leave(_code[onIndex].Start, "'on conflict (…)' is not closed");

                return null;
            }

            targetStart = _code[cursor].End;
            targetEnd = _code[closeParen].Start;
            targetText = _editor.Moved(targetStart.Value, targetEnd.Value);

            if (targetText.Length == 0)
            {
                _findings.Leave(
                    _code[onIndex].Start,
                    "'on conflict ()' has no target, and was an error"
                );

                return null;
            }

            cursor = closeParen + 1;
        }

        string? whereText = null;
        int? whereStart = null;
        int? whereEnd = null;

        if (_code.Is(cursor, "where"))
        {
            var actionIndex = FindActionAfterWhere(cursor + 1);

            if (actionIndex < 0)
            {
                _findings.Leave(
                    _code[onIndex].Start,
                    "'on conflict … where' has no action after its condition"
                );

                return null;
            }

            if (targetText is null)
            {
                _findings.Leave(
                    _code[onIndex].Start,
                    "'on conflict where' has no target, and was an error"
                );

                return null;
            }

            whereStart = _code[cursor].Start;
            whereEnd = _code[actionIndex - 1].End;
            whereText = _editor.Moved(whereStart.Value, whereEnd.Value);
            cursor = actionIndex;
        }

        var action =
            _code.Is(cursor, "ignore") ? "else discard"
            : _code.Is(cursor, "keep") ? "else keep"
            : _code.Is(cursor, "update") ? "else update"
            : null;

        if (action is null)
        {
            _findings.Leave(
                _code[onIndex].Start,
                "'on conflict' is not followed by 'ignore', 'keep', or 'update'"
            );

            return null;
        }

        if (targetText is null && action != "else discard")
        {
            _findings.Leave(
                _code[onIndex].Start,
                $"'on conflict {_code[cursor].Value}' has no target, and was an error"
            );

            return null;
        }

        if (targetText is not null)
        {
            var matched = whereText is null
                ? $" matched by {targetText}"
                : $" matched by {targetText} {whereText}";

            var insertAt = _code[openBrace - 1].End;
            _editor.Replace(insertAt, insertAt, matched);
        }

        var strayComments = _code
            .Comments(_code[onIndex].Start, _code[cursor].Start, [])
            .Where(c =>
                (targetStart is null || c.Start < targetStart.Value || c.Start >= targetEnd!.Value)
                && (whereStart is null || c.Start < whereStart.Value || c.Start >= whereEnd!.Value)
            )
            .Select(c => c.Value)
            .ToList();

        if (
            action == "else update"
            && targetText is not null
            && _code.Is(cursor + 1, "{")
            && !_code.Comments(_code[cursor].End, _code[cursor + 1].Start, []).Any()
            && TryShortenUpdateWithSame(
                openBrace,
                onIndex - 1,
                cursor + 1,
                targetText,
                out var shortened,
                out var updateClose
            )
        )
        {
            var shortenedReplacement = WithComments(strayComments, _code[onIndex].Start, shortened);
            _editor.Replace(_code[onIndex].Start, _code[updateClose].End, shortenedReplacement);

            return updateClose;
        }

        var replacement = WithComments(strayComments, _code[onIndex].Start, action);
        _editor.Replace(_code[onIndex].Start, _code[cursor].End, replacement);

        return cursor;
    }

    private sealed record SimpleAssignment(
        bool IsOverwrite,
        string Member,
        string Operator,
        string NormalizedValue,
        int Start,
        int End
    );

    private bool TryShortenUpdateWithSame(
        int insertOpen,
        int insertClose,
        int updateOpen,
        string targetText,
        out string shortened,
        out int updateClose
    )
    {
        shortened = string.Empty;
        updateClose = MatchingCloseBrace(updateOpen);

        if (updateClose < 0)
        {
            return false;
        }

        // Never drop comments inside the update block.
        if (_code.Comments(_code[updateOpen].Start, _code[updateClose].End, []).Any())
        {
            return false;
        }

        if (InsertHeader(insertOpen) is not var (entityName, alias))
        {
            return false;
        }

        var matched = ParseMatchedMembers(targetText, alias);

        if (matched is null)
        {
            return false;
        }

        var insertAssignments = ParseSimpleAssignments(insertOpen, insertClose, alias);
        var updateAssignments = ParseSimpleAssignments(updateOpen, updateClose, alias);

        if (insertAssignments is null || updateAssignments is null || updateAssignments.Count == 0)
        {
            return false;
        }

        // 'same' never copies the primary key, so an update that assigned it would lose that without a word.
        if (PrimaryKeyOf(entityName) is not { } pkMembers)
        {
            return false;
        }

        var updateByMember = new Dictionary<string, SimpleAssignment>(StringComparer.Ordinal);

        foreach (var u in updateAssignments)
        {
            if (!updateByMember.TryAdd(u.Member, u))
            {
                return false;
            }
        }

        var copied = new HashSet<string>(StringComparer.Ordinal);
        var seenInsert = new HashSet<string>(StringComparer.Ordinal);

        foreach (var ins in insertAssignments)
        {
            if (!seenInsert.Add(ins.Member))
            {
                return false;
            }

            if (ins.IsOverwrite || matched.Contains(ins.Member) || pkMembers.Contains(ins.Member))
            {
                continue;
            }

            if (updateByMember.TryGetValue(ins.Member, out var upd))
            {
                if (
                    ins.Operator == "="
                    && upd.Operator == "="
                    && !upd.IsOverwrite
                    && ins.NormalizedValue == upd.NormalizedValue
                )
                {
                    copied.Add(ins.Member);
                }
            }
            else
            {
                // 'same except' would also update a member that the insert gets later, which this list does not.
                return false;
            }
        }

        if (copied.Count == 0)
        {
            return false;
        }

        var remaining = updateAssignments.Where(u => !copied.Contains(u.Member)).ToList();
        var candidate = new StringBuilder("else update same");

        if (remaining.Count > 0)
        {
            var body = string.Join("; ", remaining.Select(r => _text[r.Start..r.End]));
            candidate.Append(" { ").Append(body).Append(" }");
        }

        var candidateText = candidate.ToString();

        var plainLength =
            "else update ".Length + (_code[updateClose].End - _code[updateOpen].Start);

        if (candidateText.Length >= plainLength)
        {
            return false;
        }

        shortened = candidateText;

        return true;
    }

    private int MatchingCloseBrace(int openBrace)
    {
        var depth = 0;

        for (var j = openBrace; j < _code.Count; j++)
        {
            if (_code.Is(j, "{"))
            {
                depth++;
            }
            else if (_code.Is(j, "}"))
            {
                depth--;

                if (depth == 0)
                {
                    return j;
                }
            }
        }

        return -1;
    }

    private (string Entity, string Alias)? InsertHeader(int openBrace)
    {
        var k = openBrace - 1;

        if (
            k >= 3
            && _code.Word(k)
            && _code.Is(k - 1, "in")
            && _code.Word(k - 2)
            && _code.Is(k - 3, "from")
        )
        {
            k -= 4;
        }

        if (k < 2 || !_code.Word(k))
        {
            return null;
        }

        var alias = _code[k].Value;
        k--;

        if (k < 1 || !_code.Word(k))
        {
            return null;
        }

        // An entity of another module is not the one that this file declares with the same name.
        if (_code.Is(k - 1, "."))
        {
            return null;
        }

        var entity = _code[k].Value;

        return (entity, alias);
    }

    private static HashSet<string>? ParseMatchedMembers(string targetText, string alias)
    {
        var prefix = alias + ".";
        var result = new HashSet<string>(StringComparer.Ordinal);

        foreach (var raw in targetText.Split(','))
        {
            var part = raw.Trim();

            if (!part.StartsWith(prefix, StringComparison.Ordinal))
            {
                return null;
            }

            var member = part[prefix.Length..].Trim();

            // Conservative: skip dotted reference.part names.
            if (member.Length == 0 || member.Contains('.', StringComparison.Ordinal))
            {
                return null;
            }

            result.Add(member);
        }

        return result.Count == 0 ? null : result;
    }

    private List<SimpleAssignment>? ParseSimpleAssignments(
        int openBrace,
        int closeBrace,
        string alias
    )
    {
        var assignments = new List<SimpleAssignment>();
        var i = openBrace + 1;

        while (i < closeBrace)
        {
            if (_code.Is(i, ",") || _code.Is(i, ";"))
            {
                i++;
                continue;
            }

            var start = _code[i].Start;
            var isOverwrite = false;

            if (_code.Is(i, "overwrite"))
            {
                isOverwrite = true;
                i++;
            }

            if (
                i + 3 >= closeBrace
                || !_code.Is(i, alias)
                || !_code.Is(i + 1, ".")
                || !_code.Word(i + 2)
            )
            {
                return null;
            }

            var member = _code[i + 2].Value;
            var opIndex = i + 3;

            // Skip map-index assignments like a.m[k] = v.
            if (_code.Is(opIndex, "["))
            {
                return null;
            }

            if (ReadAssignmentOperator(opIndex, closeBrace) is not var (op, valueStart))
            {
                return null;
            }

            var valueEnd = valueStart;
            var depth = 0;

            while (valueEnd < closeBrace)
            {
                if (_code.Is(valueEnd, "(") || _code.Is(valueEnd, "[") || _code.Is(valueEnd, "{"))
                {
                    depth++;
                }
                else if (
                    _code.Is(valueEnd, ")")
                    || _code.Is(valueEnd, "]")
                    || _code.Is(valueEnd, "}")
                )
                {
                    depth--;
                }
                else if (depth == 0)
                {
                    if (_code.Is(valueEnd, ",") || _code.Is(valueEnd, ";"))
                    {
                        break;
                    }

                    if (
                        _code.Is(valueEnd, "overwrite")
                        || (
                            valueEnd + 2 < closeBrace
                            && _code.Is(valueEnd, alias)
                            && _code.Is(valueEnd + 1, ".")
                            && _code.Word(valueEnd + 2)
                            && IsAssignmentStart(valueEnd + 3, closeBrace)
                        )
                    )
                    {
                        break;
                    }
                }

                valueEnd++;
            }

            if (valueEnd <= valueStart)
            {
                return null;
            }

            var normalized = string.Join(
                " ",
                Enumerable.Range(valueStart, valueEnd - valueStart).Select(idx => _code[idx].Value)
            );

            assignments.Add(
                new SimpleAssignment(
                    isOverwrite,
                    member,
                    op,
                    normalized,
                    start,
                    _code[valueEnd - 1].End
                )
            );

            i = valueEnd;
        }

        return assignments;
    }

    private bool IsAssignmentStart(int opIndex, int limit) =>
        opIndex < limit
        && (
            _code.Is(opIndex, "=")
            || _code.Is(opIndex, "[")
            || (
                opIndex + 1 < limit
                && (_code.Is(opIndex, "+") || _code.Is(opIndex, "-"))
                && _code.Is(opIndex + 1, "=")
            )
            || (
                opIndex + 2 < limit
                && _code.Is(opIndex, "?")
                && _code.Is(opIndex + 1, "?")
                && _code.Is(opIndex + 2, "=")
            )
        );

    // Finds the primary key members of 'entityName' if declared in this file, or null if not declared here or extending another.
    private HashSet<string>? PrimaryKeyOf(string entityName)
    {
        for (var i = 0; i + 1 < _code.Count; i++)
        {
            if (!_code.Is(i, "entity") || !_code.Is(i + 1, entityName))
            {
                continue;
            }

            // Conservative: if it extends an abstract entity/trait, its PK may be inherited.
            if (_code.Is(i + 2, "extending"))
            {
                return null;
            }

            var pk = new HashSet<string>(StringComparer.Ordinal);

            // Check entity-level @primary(...) annotations right before 'entity'.
            var k = i - 1;

            if (k >= 0 && (_code.Is(k, "abstract") || _code.Is(k, "external")))
            {
                k--;
            }

            while (k >= 0)
            {
                if (_code.Is(k, ")"))
                {
                    var open = MatchingOpenParen(k);

                    if (open >= 2 && _code.Is(open - 1, "primary") && _code.Is(open - 2, "@"))
                    {
                        for (var m = open + 1; m < k; m++)
                        {
                            if (_code.Word(m) && !_code.Is(m + 1, ":"))
                            {
                                pk.Add(_code[m].Value);
                            }
                        }

                        k = open - 3;
                        continue;
                    }

                    if (open >= 2 && _code.Is(open - 2, "@"))
                    {
                        k = open - 3;
                        continue;
                    }

                    if (open >= 4 && _code.Is(open - 2, "::") && _code.Is(open - 4, "@"))
                    {
                        k = open - 5;
                        continue;
                    }
                }
                else if (k >= 1 && _code.Word(k) && _code.Is(k - 1, "@"))
                {
                    k -= 2;
                    continue;
                }

                break;
            }

            if (!_code.Is(i + 2, "{"))
            {
                return null;
            }

            var close = MatchingCloseBrace(i + 2);

            if (close < 0)
            {
                return null;
            }

            // Scan members for @primary.
            var cursor = i + 3;

            while (cursor < close)
            {
                if (_code.Is(cursor, "{") && MatchingCloseBrace(cursor) is var nested and >= 0)
                {
                    cursor = nested + 1;

                    continue;
                }

                if (!_code.StartsMember(cursor))
                {
                    cursor++;

                    continue;
                }

                var next = Math.Min(_code.EndOfMember(cursor), close);

                for (var t = cursor + 2; t + 1 < next; t++)
                {
                    if (_code.Is(t, "@") && _code.Is(t + 1, "primary"))
                    {
                        pk.Add(_code[cursor].Value);
                    }
                }

                cursor = next;
            }

            return pk.Count > 0 ? pk : null;
        }

        return null;
    }

    private int MatchingOpenParen(int closeParen)
    {
        var depth = 0;

        for (var j = closeParen; j >= 0; j--)
        {
            if (_code.Is(j, ")"))
            {
                depth++;
            }
            else if (_code.Is(j, "("))
            {
                depth--;

                if (depth == 0)
                {
                    return j;
                }
            }
        }

        return -1;
    }

    private string WithComments(List<string> comments, int at, string action)
    {
        if (comments.Count == 0)
        {
            return action;
        }

        var lineStart = Lines.StartOf(_text, at);
        var indentEnd = lineStart;

        while (indentEnd < _text.Length && _text[indentEnd] is ' ' or '\t')
        {
            indentEnd++;
        }

        var indent = _text[lineStart..indentEnd];
        var written = new StringBuilder();

        foreach (var comment in comments)
        {
            var isBlock = comment.StartsWith("/*", StringComparison.Ordinal);
            written.Append(comment).Append(isBlock ? " " : _editor.NewLine() + indent);
        }

        return written.Append(action).ToString();
    }

    private int FindActionAfterWhere(int from)
    {
        var depth = 0;

        for (var j = from; j < _code.Count; j++)
        {
            if (_code.Is(j, "(") || _code.Is(j, "["))
            {
                depth++;
            }
            else if (_code.Is(j, ")") || _code.Is(j, "]"))
            {
                depth--;
            }
            else if (
                depth == 0
                && !_code.Is(j - 1, ".")
                && (_code.Is(j, "ignore") || _code.Is(j, "keep") || _code.Is(j, "update"))
            )
            {
                return j;
            }
            else if (depth == 0 && (_code.Is(j, "}") || _code.Is(j, ";") || _code.Is(j, "{")))
            {
                return -1;
            }
        }

        return -1;
    }

    // Returns the index of the '{' opening the insert block right before 'on conflict', or -1 if not an insert.
    private int InsertBlockBefore(int onIndex)
    {
        var closeBrace = onIndex - 1;

        if (closeBrace < 0 || !_code.Is(closeBrace, "}"))
        {
            return -1;
        }

        var depth = 0;
        var openBrace = -1;

        for (var j = closeBrace; j >= 0; j--)
        {
            if (_code.Is(j, "}"))
            {
                depth++;
            }
            else if (_code.Is(j, "{"))
            {
                depth--;

                if (depth == 0)
                {
                    openBrace = j;
                    break;
                }
            }
        }

        if (openBrace < 3)
        {
            return -1;
        }

        var k = openBrace - 1;

        // Optional 'from item in list'
        if (
            k >= 3
            && _code.Word(k)
            && _code.Is(k - 1, "in")
            && _code.Word(k - 2)
            && _code.Is(k - 3, "from")
        )
        {
            k -= 4;
        }

        // Alias
        if (k < 2 || !_code.Word(k))
        {
            return -1;
        }

        k--;

        // Entity (or module.Entity)
        if (k < 1 || !_code.Word(k))
        {
            return -1;
        }

        k--;

        if (k >= 2 && _code.Is(k, ".") && _code.Word(k - 1))
        {
            k -= 2;
        }

        return k >= 0 && _code.Is(k, "insert") ? openBrace : -1;
    }

    private (string Operator, int ValueStart)? ReadAssignmentOperator(int opIndex, int closeBrace)
    {
        if (_code.Is(opIndex, "="))
        {
            return ("=", opIndex + 1);
        }

        if (
            opIndex + 1 < closeBrace
            && (_code.Is(opIndex, "+") || _code.Is(opIndex, "-"))
            && _code.Is(opIndex + 1, "=")
        )
        {
            return (_code[opIndex].Value + "=", opIndex + 2);
        }

        if (
            opIndex + 2 < closeBrace
            && _code.Is(opIndex, "?")
            && _code.Is(opIndex + 1, "?")
            && _code.Is(opIndex + 2, "=")
        )
        {
            return ("??=", opIndex + 3);
        }

        return null;
    }
}

internal static class ExplicitStreamsRewriter
{
    public static List<Edit> Edits(string text, bool inline, List<Note> notes, bool isWholeFile)
    {
        var rewriter = new Scanner(text, inline, notes, isWholeFile);

        return rewriter.Run();
    }

    private sealed class Scanner(string text, bool inline, List<Note> notes, bool isWholeFile)
    {
        private readonly List<Token> _tokens = GoqlTokens.Of(text);
        private readonly GoqlCode _code = new(text);
        private readonly List<Edit> _edits = [];
        private bool _failed;

        private enum ItemKind
        {
            Other,
            With,
            Atomic,
            PlainInsertWithoutReturning,
        }

        private readonly record struct MutationItem(
            ItemKind Kind,
            int NextIndex,
            int InnerStart = 0,
            int InnerEnd = 0,
            string? Alias = null,
            int InsertEnd = 0
        );

        public List<Edit> Run()
        {
            if (!isWholeFile && !ContainsUnitHeader())
            {
                return [];
            }

            if (!CheckLexicalIntegrity() || !CheckBalancedDelimiters())
            {
                return [];
            }

            ScanDeclarations(0, _code.Count, inGroup: false);

            return _failed ? [] : _edits;
        }

        private bool ContainsUnitHeader()
        {
            for (var i = 0; i + 2 < _code.Count; i++)
            {
                if (
                    (_code.Is(i, "query") || _code.Is(i, "mutation"))
                    && _code.Word(i + 1)
                    && _code.Is(i + 2, "(")
                )
                {
                    return true;
                }

                if (_code.Is(i, "group") && _code.Word(i + 1) && _code.Is(i + 2, "{"))
                {
                    return true;
                }
            }

            return false;
        }

        private bool CheckLexicalIntegrity()
        {
            foreach (var token in _tokens)
            {
                if (
                    token.Kind == Lexeme.Comment
                    && token.Value.StartsWith("/*", StringComparison.Ordinal)
                    && (
                        token.Value.Length < 4
                        || !token.Value.EndsWith("*/", StringComparison.Ordinal)
                    )
                )
                {
                    Fail(token.Start, "left as it was: an unclosed block comment stops reading");

                    return false;
                }

                if (token.Kind == Lexeme.Text && !IsClosedString(token))
                {
                    Fail(token.Start, "left as it was: an unclosed string stops reading");

                    return false;
                }
            }

            return true;
        }

        private bool IsClosedString(Token token)
        {
            if (token.End - token.Start < 2 || text[token.End - 1] != '"')
            {
                return false;
            }

            var slashes = 0;

            for (var i = token.End - 2; i > token.Start && text[i] == '\\'; i--)
            {
                slashes++;
            }

            return slashes % 2 == 0;
        }

        private bool CheckBalancedDelimiters()
        {
            var stack = new Stack<(string Open, int Start)>();

            for (var i = 0; i < _code.Count; i++)
            {
                if (_code.Is(i, "{") || _code.Is(i, "("))
                {
                    stack.Push((_code[i].Value, _code[i].Start));
                }
                else if (_code.Is(i, "}") || _code.Is(i, ")"))
                {
                    var expected = _code.Is(i, "}") ? "{" : "(";

                    if (stack.Count == 0 || stack.Peek().Open != expected)
                    {
                        Fail(_code[i].Start, "left as it was: unbalanced delimiters");

                        return false;
                    }

                    stack.Pop();
                }
            }

            if (stack.Count > 0)
            {
                Fail(stack.Peek().Start, "left as it was: unbalanced delimiters");

                return false;
            }

            return true;
        }

        private void ScanDeclarations(int start, int end, bool inGroup)
        {
            var i = start;

            while (i < end && !_failed)
            {
                if (_code.Is(i, "@"))
                {
                    i = SkipAnnotation(i, end);

                    continue;
                }

                if (!inGroup && _code.Is(i, "group") && _code.Word(i + 1) && _code.Is(i + 2, "{"))
                {
                    var close = ClosingBraceOf(i + 2);
                    ScanDeclarations(i + 3, close, inGroup: true);
                    i = close + 1;

                    continue;
                }

                if (
                    _code.Is(i, "stream")
                    && _code.Is(i + 1, "query")
                    && _code.Word(i + 2)
                    && _code.Is(i + 3, "(")
                )
                {
                    i = ScanQuery(i + 1, end, alreadyStream: true);

                    continue;
                }

                if (_code.Is(i, "query") && _code.Word(i + 1) && _code.Is(i + 2, "("))
                {
                    i = ScanQuery(i, end, alreadyStream: false);

                    continue;
                }

                if (_code.Is(i, "mutation") && _code.Word(i + 1) && _code.Is(i + 2, "("))
                {
                    i = ScanMutation(i, end);

                    continue;
                }

                if (_code.Is(i, "{"))
                {
                    i = ClosingBraceOf(i) + 1;

                    continue;
                }

                if (_code.Is(i, "("))
                {
                    i = _code.ClosingOf(i) + 1;

                    continue;
                }

                i++;
            }
        }

        private int SkipAnnotation(int at, int end)
        {
            var i = at + 1;

            if (i < end && _code.Word(i))
            {
                i++;
            }

            if (i + 1 < end && _code.Is(i, "::") && _code.Word(i + 1))
            {
                i += 2;
            }

            if (i < end && _code.Is(i, "("))
            {
                i = _code.ClosingOf(i) + 1;
            }

            return i;
        }

        private int ScanQuery(int queryIndex, int end, bool alreadyStream)
        {
            var closeParen = _code.ClosingOf(queryIndex + 2);
            var openBrace = closeParen + 1;

            if (openBrace >= end || !_code.Is(openBrace, "{"))
            {
                Fail(_code[queryIndex].Start, "left as it was: query has no '{' body");

                return end;
            }

            var closeBrace = ClosingBraceOf(openBrace);
            var first = openBrace + 1;

            if (first >= closeBrace)
            {
                Fail(_code[queryIndex].Start, "left as it was: query body is empty");

                return end;
            }

            if (_code.Is(first, "from"))
            {
                if (!alreadyStream)
                {
                    _edits.Add(
                        new Edit(_code[queryIndex].Start, _code[queryIndex].Start, "stream ")
                    );
                }
            }
            else if (!_code.Is(first, "let") && !_code.Is(first, "select"))
            {
                Fail(_code[first].Start, "left as it was: could not read the query body");

                return end;
            }

            return closeBrace + 1;
        }

        private int ScanMutation(int mutationIndex, int end)
        {
            var closeParen = _code.ClosingOf(mutationIndex + 2);
            var openBrace = closeParen + 1;

            if (openBrace >= end || !_code.Is(openBrace, "{"))
            {
                Fail(_code[mutationIndex].Start, "left as it was: mutation has no '{' body");

                return end;
            }

            var closeBrace = ClosingBraceOf(openBrace);
            RewriteMutationBody(openBrace + 1, closeBrace);

            return closeBrace + 1;
        }

        private void RewriteMutationBody(int bodyStart, int bodyEnd)
        {
            var i = bodyStart;
            var last = default(MutationItem?);

            while (i < bodyEnd && !_failed)
            {
                var item = ReadMutationItem(i, bodyEnd);

                if (item is null)
                {
                    return;
                }

                last = item;
                i = item.Value.NextIndex;
            }

            if (_failed)
            {
                return;
            }

            if (last is null)
            {
                Fail(
                    _code[Math.Min(bodyStart, _code.Count - 1)].Start,
                    "left as it was: empty mutation body"
                );

                return;
            }

            if (last.Value.Kind == ItemKind.Atomic)
            {
                RewriteMutationBody(last.Value.InnerStart, last.Value.InnerEnd);
            }
            else if (last.Value.Kind == ItemKind.PlainInsertWithoutReturning)
            {
                _edits.Add(
                    new Edit(
                        last.Value.InsertEnd,
                        last.Value.InsertEnd,
                        $" returning {last.Value.Alias}"
                    )
                );
            }
            else if (last.Value.Kind == ItemKind.With)
            {
                Fail(_code[bodyStart].Start, "left as it was: mutation ends with a 'with' binding");
            }
        }

        private MutationItem? ReadMutationItem(int start, int end)
        {
            if (_code.Is(start, "with"))
            {
                return ReadWithBinding(start, end);
            }

            if (_code.Is(start, "atomic") && StartsAtomicBlock(start, end))
            {
                return ReadAtomicBlock(start, end);
            }

            if (_code.Is(start, "insert"))
            {
                return ReadInsert(start, end);
            }

            if (_code.Is(start, "update") || _code.Is(start, "delete"))
            {
                return ReadOtherCommand(start, end);
            }

            Fail(
                _code[start].Start,
                $"left as it was: unexpected '{_code[start].Value}' in mutation"
            );

            return null;
        }

        private bool StartsAtomicBlock(int index, int end) =>
            index + 1 < end && (_code.Is(index + 1, "{") || _code.Is(index + 1, "("));

        private MutationItem? ReadWithBinding(int start, int end)
        {
            var i = start + 1;

            if (i + 2 >= end || !_code.Word(i) || !_code.Is(i + 1, "="))
            {
                Fail(_code[start].Start, "left as it was: could not read 'with' binding");

                return null;
            }

            i += 2;

            if (_code.Is(i, "atomic") && StartsAtomicBlock(i, end))
            {
                var block = ReadAtomicBlock(i, end);

                return block is null
                    ? null
                    : new MutationItem(ItemKind.With, block.Value.NextIndex);
            }

            if (!_code.Is(i, "("))
            {
                Fail(_code[i].Start, "left as it was: expected '(' or 'atomic' in 'with' binding");

                return null;
            }

            var next = _code.ClosingOf(i) + 1;

            if (next < end && _code.Is(next, ";"))
            {
                next++;
            }

            return new MutationItem(ItemKind.With, next);
        }

        private MutationItem? ReadAtomicBlock(int start, int end)
        {
            var i = start + 1;

            if (i < end && _code.Is(i, "("))
            {
                i = _code.ClosingOf(i) + 1;
            }

            if (i >= end || !_code.Is(i, "{"))
            {
                Fail(_code[start].Start, "left as it was: expected '{' to open 'atomic' block");

                return null;
            }

            var close = ClosingBraceOf(i);
            var next = close + 1;

            if (next < end && _code.Is(next, ";"))
            {
                next++;
            }

            return new MutationItem(ItemKind.Atomic, next, i + 1, close);
        }

        private MutationItem? ReadInsert(int start, int end)
        {
            var header = ReadInsertHeader(start, end);

            if (header is null)
            {
                return null;
            }

            var (alias, afterHeader) = header.Value;
            var fromSource = SkipFromSource(afterHeader, end);

            if (fromSource is null)
            {
                return null;
            }

            var (isList, afterFrom) = fromSource.Value;
            var openBrace = SkipMatchedBy(afterFrom, end);

            if (openBrace >= end || !_code.Is(openBrace, "{"))
            {
                Fail(_code[start].Start, "left as it was: expected '{' in 'insert'");

                return null;
            }

            var i = ClosingBraceOf(openBrace) + 1;

            if (i + 1 < end && _code.Is(i, "on") && _code.Is(i + 1, "conflict"))
            {
                Fail(
                    _code[i].Start,
                    "left as it was: convert 'on conflict' first before running --explicit-streams"
                );

                return null;
            }

            if (i < end && _code.Is(i, "else"))
            {
                var afterElse = ReadInsertElse(i, end);

                if (afterElse is null)
                {
                    return null;
                }

                i = afterElse.Value;
            }

            var insertEnd = _code[i - 1].End;
            var returning = SkipReturningClause(i, end);

            if (returning is null)
            {
                return null;
            }

            var (hasReturning, afterReturning) = returning.Value;

            var next =
                afterReturning < end && _code.Is(afterReturning, ";")
                    ? afterReturning + 1
                    : afterReturning;

            return !isList && !hasReturning
                ? new MutationItem(
                    ItemKind.PlainInsertWithoutReturning,
                    next,
                    Alias: alias,
                    InsertEnd: insertEnd
                )
                : new MutationItem(ItemKind.Other, next);
        }

        private (string Alias, int Next)? ReadInsertHeader(int start, int end)
        {
            var i = start + 1;

            if (i >= end || !_code.Word(i))
            {
                Fail(_code[start].Start, "left as it was: expected entity name after 'insert'");

                return null;
            }

            i++;

            // Qualified `module.Entity`
            if (i + 1 < end && _code.Is(i, ".") && _code.Word(i + 1))
            {
                i += 2;
            }

            if (i >= end || !_code.Word(i))
            {
                Fail(_code[start].Start, "left as it was: expected row alias in 'insert'");

                return null;
            }

            return (_code[i].Value, i + 1);
        }

        private (bool IsList, int Next)? SkipFromSource(int index, int end)
        {
            if (index >= end || !_code.Is(index, "from"))
            {
                return (false, index);
            }

            if (
                index + 3 >= end
                || !_code.Word(index + 1)
                || !_code.Is(index + 2, "in")
                || !_code.Word(index + 3)
            )
            {
                Fail(_code[index].Start, "left as it was: could not read 'from … in …' of insert");

                return null;
            }

            return (true, index + 4);
        }

        private int SkipMatchedBy(int index, int end)
        {
            var i = index;

            while (i < end && !_code.Is(i, "{"))
            {
                i = _code.Is(i, "(") ? _code.ClosingOf(i) + 1 : i + 1;
            }

            return i;
        }

        private (bool HasReturning, int Next)? SkipReturningClause(int index, int end)
        {
            if (index >= end || !_code.Is(index, "returning"))
            {
                return (false, index);
            }

            var i = index + 1;

            if (i >= end)
            {
                Fail(_code[index].Start, "left as it was: incomplete 'returning' clause");

                return null;
            }

            if (_code.Is(i, "{"))
            {
                i = ClosingBraceOf(i) + 1;
            }
            else if (_code.Word(i))
            {
                i++;

                if (i + 1 < end && _code.Is(i, ".") && _code.Word(i + 1))
                {
                    i += 2;
                }
            }
            else
            {
                Fail(_code[i].Start, "left as it was: could not read 'returning' clause");

                return null;
            }

            if (i + 2 < end && _code.Is(i, "order") && _code.Is(i + 1, "by") && _code.Word(i + 2))
            {
                i += 3;
            }

            return (true, i);
        }

        private int? ReadInsertElse(int elseIndex, int end)
        {
            var i = elseIndex + 1;

            if (i >= end)
            {
                Fail(_code[elseIndex].Start, "left as it was: incomplete 'else' clause");

                return null;
            }

            if (_code.Is(i, "discard") || _code.Is(i, "keep"))
            {
                return i + 1;
            }

            if (!_code.Is(i, "update"))
            {
                Fail(_code[i].Start, $"left as it was: unexpected '{_code[i].Value}' after 'else'");

                return null;
            }

            i = SkipUpdateSameExcept(i + 1, end);
            i = SkipIfCondition(i, end);

            if (i < end && _code.Is(i, "{"))
            {
                i = ClosingBraceOf(i) + 1;
            }

            return SkipOptionalElseTail(i, end);
        }

        private int SkipUpdateSameExcept(int index, int end)
        {
            if (index >= end || !_code.Is(index, "same"))
            {
                return index;
            }

            var i = index + 1;

            if (i >= end || !_code.Is(i, "except"))
            {
                return i;
            }

            i++;

            while (i < end && _code.Word(i))
            {
                i++;

                if (i + 1 < end && _code.Is(i, ".") && _code.Word(i + 1))
                {
                    i += 2;
                }

                if (i < end && _code.Is(i, ","))
                {
                    i++;
                }
                else
                {
                    break;
                }
            }

            return i;
        }

        private int SkipIfCondition(int index, int end)
        {
            if (index >= end || !_code.Is(index, "if"))
            {
                return index;
            }

            var i = index + 1;

            while (i < end)
            {
                if (_code.Is(i, "("))
                {
                    i = _code.ClosingOf(i) + 1;
                }
                else if (
                    _code.Is(i, "{")
                    || _code.Is(i, ";")
                    || (!IsExpressionContinuationBefore(i) && StopsCondition(i, end))
                )
                {
                    break;
                }
                else
                {
                    i++;
                }
            }

            return i;
        }

        private int SkipOptionalElseTail(int index, int end) =>
            index + 1 < end
            && _code.Is(index, "else")
            && (_code.Is(index + 1, "keep") || _code.Is(index + 1, "discard"))
                ? index + 2
                : index;

        private bool StopsCondition(int i, int end) =>
            _code.Is(i, "else") || _code.Is(i, "returning") || StartsMutationItem(i, end);

        private MutationItem ReadOtherCommand(int start, int end)
        {
            var i = start + 1;

            while (i < end)
            {
                if (_code.Is(i, "{"))
                {
                    i = ClosingBraceOf(i) + 1;
                }
                else if (_code.Is(i, "("))
                {
                    i = _code.ClosingOf(i) + 1;
                }
                else if (_code.Is(i, ";"))
                {
                    i++;

                    break;
                }
                else if (!IsExpressionContinuationBefore(i) && StartsMutationItem(i, end))
                {
                    break;
                }
                else
                {
                    i++;
                }
            }

            return new MutationItem(ItemKind.Other, i);
        }

        private bool IsExpressionContinuationBefore(int i) =>
            i > 0
            && _code[i - 1].Value
                is "."
                    or "else"
                    or "="
                    or "=="
                    or "!="
                    or "<"
                    or "<="
                    or ">"
                    or ">="
                    or "&&"
                    or "||"
                    or "+"
                    or "-"
                    or "*"
                    or "/"
                    or "%"
                    or "??"
                    or ","
                    or ":"
                    or "?"
                    or "!"
                    or "("
                    or "[";

        private bool StartsMutationItem(int i, int end) =>
            (_code.Is(i, "with") && i + 2 < end && _code.Word(i + 1) && _code.Is(i + 2, "="))
            || (_code.Is(i, "atomic") && StartsAtomicBlock(i, end))
            || StartsEntityCommand(i, end, "insert")
            || StartsEntityCommand(i, end, "update")
            || StartsEntityCommand(i, end, "delete");

        private bool StartsEntityCommand(int i, int end, string keyword)
        {
            if (!_code.Is(i, keyword) || i + 1 >= end || !_code.Word(i + 1))
            {
                return false;
            }

            var aliasIndex =
                i + 3 < end && _code.Is(i + 2, ".") && _code.Word(i + 3) ? i + 4 : i + 2;

            return aliasIndex < end && _code.Word(aliasIndex);
        }

        private int ClosingBraceOf(int open)
        {
            var depth = 0;

            for (var i = open; i < _code.Count; i++)
            {
                depth +=
                    _code.Is(i, "{") ? 1
                    : _code.Is(i, "}") ? -1
                    : 0;

                if (depth == 0)
                {
                    return i;
                }
            }

            return _code.Count - 1;
        }

        private void Fail(int position, string message)
        {
            _failed = true;

            if (!inline)
            {
                notes.Add(new Note(Lines.NumberOf(text, position), message));
            }
        }
    }
}

/// <summary>Writes <c>@length(n)</c>, which was refused (079), as the <c>@length(n, n)</c> that it meant.</summary>
internal static class OneLengths
{
    public static List<Edit> Edits(string text, bool inline, List<Note> notes)
    {
        var tokens = GoqlTokens.Of(text).Where(x => x.Kind != Lexeme.Comment).ToList();

        return
        [
            .. Enumerable
                .Range(0, Math.Max(0, tokens.Count - 4))
                .Where(i =>
                    tokens[i].Is("@")
                    && tokens[i + 1].Is("length")
                    && tokens[i + 2].Is("(")
                    && tokens[i + 3].Kind == Lexeme.Number
                    && EndsArgument(tokens, i + 4)
                )
                .Select(i => tokens[i + 3])
                .Select(x => new Edit(x.End, x.End, $", {x.Value}")),
        ];
    }

    // The one number is followed by nothing or by 'name:'; after a second number it is a range.
    private static bool EndsArgument(List<Token> tokens, int at) =>
        tokens[at].Is(")")
        || (tokens[at].Is(",") && at + 2 < tokens.Count && tokens[at + 2].Is(":"));
}

/// <summary>
/// Writes <c>name: optional Type</c> of a query as <c>name: Type? = null</c> (100). A mutation, which never took the
/// word, is left for a hand.
/// </summary>
internal static class OptionalParametersRewriter
{
    public static List<Edit> Edits(string text, bool inline, List<Note> notes)
    {
        var code = new GoqlCode(text);
        var edits = new List<Edit>();
        var isOfMutation = false;

        for (var i = 0; i < code.Count; i++)
        {
            if (code.Word(i + 1) && code.Is(i + 2, "("))
            {
                isOfMutation = code.Is(i, "mutation") || (isOfMutation && !code.Is(i, "query"));
            }

            if (
                code.Word(i - 2)
                && code.Is(i - 1, ":")
                && code.Is(i, "optional")
                && code.Word(i + 1)
                && !isOfMutation
            )
            {
                edits.AddRange(OfParameter(code, i));
            }
        }

        return edits;
    }

    private static IEnumerable<Edit> OfParameter(GoqlCode code, int optional)
    {
        var type = EndOfType(code, optional + 1);
        var isMarked = code.Is(type + 1, "?");
        var last = isMarked ? type + 1 : type;

        if (code.Is(last + 1, "by") && code.Is(last + 2, "("))
        {
            last = code.ClosingOf(last + 2);
        }

        yield return new Edit(code[optional].Start, code[optional + 1].Start, string.Empty);

        // Two edits of one place would have no order.
        if (last == type)
        {
            yield return new Edit(code[type].End, code[type].End, "? = null");

            yield break;
        }

        if (!isMarked)
        {
            yield return new Edit(code[type].End, code[type].End, "?");
        }

        yield return new Edit(code[last].End, code[last].End, " = null");
    }

    // The last token of 'Type', 'module.Type' or 'List<Type>'.
    private static int EndOfType(GoqlCode code, int start)
    {
        var end = start;

        while (code.Is(end + 1, ".") && code.Word(end + 2))
        {
            end += 2;
        }

        if (!code.Is(end + 1, "<"))
        {
            return end;
        }

        for (var i = end + 2; i < code.Count && !code.Is(i, ")"); i++)
        {
            if (code.Is(i, ">"))
            {
                return i;
            }
        }

        return end;
    }
}

/// <summary>
/// Moves entity-level annotations before <c>entity</c>/<c>abstract entity</c>/<c>trait</c> (and <c>create</c>/
/// <c>adopt</c>/<c>external entity</c>) into a <c>rules { … }</c> block without <c>@</c>, moves single-own-member
/// rules onto their member, moves member <c>where:</c>/<c>include:</c> into <c>rules</c>, and strips <c>@</c> from
/// entity-rule lines inside <c>alter entity</c> (085).
/// </summary>
internal sealed class EntityRulesRewriter
{
    private static readonly HashSet<string> RuleNames = new(StringComparer.Ordinal)
    {
        "primary",
        "unique",
        "check",
        "index",
        "policy",
    };

    private static readonly HashSet<string> Databases = new(StringComparer.Ordinal)
    {
        "postgres",
        "sqlite",
    };

    private static readonly HashSet<string> ConditionKeywords = new(StringComparer.Ordinal)
    {
        "true",
        "false",
        "null",
        "and",
        "or",
        "not",
        "is",
        "in",
        "like",
        "session",
        "std",
    };

    private static readonly HashSet<string> CollectionTypes = new(StringComparer.Ordinal)
    {
        "Set",
        "List",
        "Bag",
        "Map",
    };

    private const int NameBytes = 63;

    private readonly string _text;
    private readonly GoqlCode _code;
    private readonly bool _inline;
    private readonly List<Note> _notes;
    private readonly NamingMode _naming;
    private readonly bool _isMigration;
    private readonly bool _mayAddLines;
    private readonly List<Edit> _edits = [];
    private readonly HashSet<string> _scalars;

    private EntityRulesRewriter(
        string text,
        bool inline,
        List<Note> notes,
        NamingMode naming,
        bool isMigration,
        bool mayAddLines
    )
    {
        _text = text;
        _inline = inline || !Lines.HasBreak(text);
        _notes = notes;
        _naming = naming;
        _isMigration = isMigration;
        _mayAddLines = mayAddLines;
        _code = new GoqlCode(text);
        _scalars = CollectScalars(_code);
    }

    public static List<Edit> Edits(string text, bool inline, List<Note> notes) =>
        Edits(text, inline, notes, NamingMode.SnakeCase, isMigration: false);

    public static List<Edit> Edits(
        string text,
        bool inline,
        List<Note> notes,
        NamingMode naming,
        bool isMigration = false,
        bool mayAddLines = false
    )
    {
        var rewriter = new EntityRulesRewriter(
            text,
            inline,
            notes,
            naming,
            isMigration,
            mayAddLines
        );

        rewriter.Scan();

        return rewriter._edits;
    }

    private void Scan()
    {
        for (var i = 0; i < _code.Count; i++)
        {
            if (_code.Is(i, "alter"))
            {
                if (TryRewriteAlterEntity(i, out var next))
                {
                    i = next;
                }

                continue;
            }

            // What a scalar or a module has is no rule of the entity below, whether or not a ';' stands between.
            if (_code.EndOfDeclaration(i) is { } end)
            {
                i = end - 1;

                continue;
            }

            if (TryRewriteEntity(i, out var after))
            {
                i = after;
            }
        }
    }

    // Matches: alter [annotations...] entity Name { ... }
    private bool TryRewriteAlterEntity(int start, out int after)
    {
        after = start;
        var i = start + 1;

        while (TryReadAnnotation(i, out var ann))
        {
            i = ann.Last + 1;
        }

        if (!_code.Is(i, "entity"))
        {
            return false;
        }

        i++;

        // Name or module.Name
        if (!_code.Word(i))
        {
            return false;
        }

        i++;

        while (_code.Is(i, ".") && _code.Word(i + 1))
        {
            i += 2;
        }

        if (!_code.Is(i, "{"))
        {
            return false;
        }

        var close = ClosingBraceOf(i);

        if (close < 0)
        {
            return false;
        }

        RewriteAlterBody(i + 1, close);
        after = close;

        return true;
    }

    private void RewriteAlterBody(int first, int close)
    {
        for (var i = first; i < close; i++)
        {
            if (!(_code.Is(i, "add") || _code.Is(i, "remove") || _code.Is(i, "adopt")))
            {
                continue;
            }

            if (
                TryReadAnnotation(i + 1, out var ann)
                && ann.Last < close
                && RuleNames.Contains(ann.Name)
                && EndsRule(ann.Last + 1)
            )
            {
                // Strip leading '@'.
                _edits.Add(new Edit(_code[ann.First].Start, _code[ann.First].End, string.Empty));
                i = ann.Last;
            }
        }
    }

    // Whether the rule ends before 'next'. Before a 'name:' on a later line it is the annotation of that member.
    private bool EndsRule(int next) =>
        _code.Is(next, ";")
        || _code.Is(next, "}")
        || (_code.StartsLine(next) && !(_code.Word(next) && _code.Is(next + 1, ":")));

    // Matches: [create|adopt|external] [annotations...] [abstract|external] (entity|trait) Name [extending ...] { ... }
    private bool TryRewriteEntity(int start, out int after)
    {
        after = start;
        var i = start;
        var hasVerb = false;
        var isTemplate = false;
        var entityKind = "entity";

        // Top-level annotations before entity/abstract/external/trait, OR migration verb before annotations/entity.
        var annotations = new List<AnnSpan>();

        if (_code.Is(i, "create") || _code.Is(i, "adopt"))
        {
            hasVerb = true;
            i++;
        }

        while (TryReadAnnotation(i, out var ann))
        {
            annotations.Add(ann);
            i = ann.Last + 1;
        }

        if (!hasVerb && (_code.Is(i, "abstract") || _code.Is(i, "external")))
        {
            if (_code.Is(i, "abstract"))
            {
                isTemplate = true;
                entityKind = "abstract entity";
            }

            i++;

            while (TryReadAnnotation(i, out var ann))
            {
                annotations.Add(ann);
                i = ann.Last + 1;
            }
        }

        if (!(_code.Is(i, "entity") || _code.Is(i, "trait")))
        {
            return false;
        }

        if (_code.Is(i, "trait"))
        {
            isTemplate = true;
            entityKind = "trait";
        }

        // Skip 'alter entity', 'drop entity', 'keep entity', 'restore entity', 'rename entity'.
        if (
            !hasVerb
            && annotations.Count == 0
            && start > 0
            && (
                _code.Is(start - 1, "alter")
                || _code.Is(start - 1, "drop")
                || _code.Is(start - 1, "keep")
                || _code.Is(start - 1, "restore")
                || _code.Is(start - 1, "rename")
            )
        )
        {
            return false;
        }

        i++;

        // Name or module.Name
        if (!_code.Word(i))
        {
            return false;
        }

        var entityName = _code[i].Value;
        i++;

        while (_code.Is(i, ".") && _code.Word(i + 1))
        {
            entityName = _code[i + 1].Value;
            i += 2;
        }

        // Optional extending clause
        if (_code.Is(i, "extending"))
        {
            i++;

            while (i < _code.Count && !_code.Is(i, "{") && !_code.Is(i, ";"))
            {
                i++;
            }
        }

        if (!_code.Is(i, "{"))
        {
            return false;
        }

        var openBrace = i;
        var closeBrace = ClosingBraceOf(openBrace);

        if (closeBrace < 0)
        {
            return false;
        }

        var header = new EntityHeader(entityName, isTemplate, entityKind, annotations);
        RewriteEntityDeclaration(header, openBrace, closeBrace);
        after = closeBrace;

        return true;
    }

    private void RewriteEntityDeclaration(EntityHeader header, int openBrace, int closeBrace)
    {
        var members = ParseMembers(openBrace + 1, closeBrace, out var existingRules);
        var byName = IndexMembersByName(members);
        var table = ResolveTableName(header);
        var addedMemberAnns = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var keptRules = new List<string>();

        var existingRulesChanged = ClassifyExistingRules(
            header,
            existingRules,
            byName,
            table,
            addedMemberAnns,
            keptRules
        );

        var removedPrefix = ClassifyPrefixRules(header, byName, table, addedMemberAnns, keptRules);

        var removedMemberAnns = CollectMemberRulesForBlock(members, keptRules);

        if (
            removedPrefix.Count == 0
            && removedMemberAnns.Count == 0
            && addedMemberAnns.Count == 0
            && !existingRulesChanged
        )
        {
            return;
        }

        EmitEntityRuleEdits(
            removedPrefix,
            removedMemberAnns,
            addedMemberAnns,
            byName,
            existingRules,
            keptRules,
            openBrace,
            closeBrace
        );
    }

    private List<AnnSpan> ClassifyPrefixRules(
        EntityHeader header,
        Dictionary<string, EntityMember> byName,
        TableResolution table,
        Dictionary<string, List<string>> addedMemberAnns,
        List<string> keptRules
    )
    {
        var removed = new List<AnnSpan>();

        foreach (var ann in header.PrefixAnnotations)
        {
            if (!RuleNames.Contains(ann.Name))
            {
                continue;
            }

            var rule = RuleFromAnnotation(ann);
            var outcome = ClassifyRule(rule, byName, table);

            if (outcome.IsUncertain)
            {
                var written = _text[_code[ann.First].Start.._code[ann.Last].End];
                NoteUncertainCheck(_code[ann.First].Start, written, header.Name, outcome.Reason!);

                continue;
            }

            removed.Add(ann);

            if (outcome.Moved is { } moved)
            {
                AddMemberAnnotation(addedMemberAnns, moved.Member, moved.Annotation, byName);
            }
            else
            {
                keptRules.Add(rule.RuleText);
            }
        }

        return removed;
    }

    private List<AnnSpan> CollectMemberRulesForBlock(
        List<EntityMember> members,
        List<string> keptRules
    )
    {
        var removed = new List<AnnSpan>();

        foreach (var member in members)
        {
            foreach (var ann in member.Annotations)
            {
                if (IsMemberOptionForRules(ann))
                {
                    removed.Add(ann);
                    keptRules.Add(RuleFromMemberAnnotation(ann, member.Name).RuleText);
                }
            }
        }

        return removed;
    }

    private bool ClassifyExistingRules(
        EntityHeader header,
        RulesBlock? existingRules,
        Dictionary<string, EntityMember> byName,
        TableResolution table,
        Dictionary<string, List<string>> addedMemberAnns,
        List<string> keptRules
    )
    {
        if (existingRules is not { } block)
        {
            return false;
        }

        var changed = false;

        foreach (var rule in block.Rules)
        {
            var outcome = ClassifyRule(
                rule,
                byName,
                table,
                keepUnnamedMigrationCheck: _isMigration && !rule.HasAt
            );

            if (outcome.IsUncertain)
            {
                var written = _text[rule.RawStart.._code[rule.Last].End];
                NoteUncertainCheck(rule.RawStart, written, header.Name, outcome.Reason!);
                keptRules.Add(written);

                continue;
            }

            if (rule.HasAt)
            {
                changed = true;
            }

            if (outcome.Moved is { } moved)
            {
                changed = true;
                AddMemberAnnotation(addedMemberAnns, moved.Member, moved.Annotation, byName);
            }
            else
            {
                keptRules.Add(rule.RuleText);
            }
        }

        return changed;
    }

    private void NoteUncertainCheck(
        int position,
        string written,
        string entityName,
        string reason
    ) =>
        _notes.Add(
            new Note(
                Lines.NumberOf(_text, position),
                $"left '{written}' on '{entityName}' as it was: {reason}"
            )
        );

    private void EmitEntityRuleEdits(
        List<AnnSpan> removedPrefix,
        List<AnnSpan> removedMemberAnns,
        Dictionary<string, List<string>> addedMemberAnns,
        Dictionary<string, EntityMember> byName,
        RulesBlock? existingRules,
        List<string> keptRules,
        int openBrace,
        int closeBrace
    )
    {
        foreach (var ann in removedPrefix)
        {
            RemoveAnnotationSpan(ann);
        }

        foreach (var ann in removedMemberAnns)
        {
            RemoveInlineAnnotation(ann);
        }

        foreach (var (memberName, anns) in addedMemberAnns)
        {
            var member = byName[memberName];
            var insertAt = member.InsertAnnotationAt;
            var added = string.Concat(anns.Select(x => " " + x));
            _edits.Add(new Edit(insertAt, insertAt, added));
        }

        var isSingleLine =
            _inline || !Lines.HasBreak(_text[_code[openBrace].Start.._code[closeBrace].End]);

        if (existingRules is { } oldBlock)
        {
            if (keptRules.Count == 0)
            {
                RemoveRulesBlock(oldBlock, isSingleLine);
            }
            else
            {
                var replacement = FormatRulesBlock(keptRules, oldBlock.Indent, isSingleLine);

                _edits.Add(new Edit(oldBlock.Start, oldBlock.End, replacement));
            }
        }
        else if (keptRules.Count > 0)
        {
            InsertRulesBlock(openBrace, closeBrace, keptRules, isSingleLine);
        }
    }

    private void AddMemberAnnotation(
        Dictionary<string, List<string>> target,
        string memberName,
        string annotation,
        Dictionary<string, EntityMember> byName
    )
    {
        var member = byName[memberName];

        // Avoid duplicating an annotation the member already carries (e.g. @primary or @unique).
        if (
            member.Annotations.Any(x =>
                string.Equals(
                    _text[_code[x.First].Start.._code[x.Last].End],
                    annotation,
                    StringComparison.Ordinal
                )
            )
        )
        {
            return;
        }

        if (!target.TryGetValue(memberName, out var list))
        {
            list = [];
            target[memberName] = list;
        }

        if (!list.Contains(annotation, StringComparer.Ordinal))
        {
            list.Add(annotation);
        }
    }

    private void RemoveAnnotationSpan(AnnSpan ann)
    {
        var start = _code[ann.First].Start;
        var end = _code[ann.Last].End;
        var lineStart = Lines.StartOf(_text, start);
        var beforeOnLine = _text[lineStart..start];

        // If annotation is alone on its line, remove the whole line including trailing newline.
        if (string.IsNullOrWhiteSpace(beforeOnLine))
        {
            var after = end;

            while (after < _text.Length && _text[after] is ' ' or '\t')
            {
                after++;
            }

            if (after < _text.Length && _text[after] is '\r' or '\n')
            {
                if (_text[after] == '\r' && after + 1 < _text.Length && _text[after + 1] == '\n')
                {
                    after += 2;
                }
                else
                {
                    after++;
                }

                _edits.Add(new Edit(lineStart, after, string.Empty));

                return;
            }
        }

        // Inline annotation (e.g. 'create @unique(a, b) entity Foo' or '@table("t") @unique(a, b) entity Foo'):
        // remove the annotation and one trailing space (or leading space).
        if (end < _text.Length && _text[end] == ' ')
        {
            _edits.Add(new Edit(start, end + 1, string.Empty));
        }
        else if (start > 0 && _text[start - 1] == ' ')
        {
            _edits.Add(new Edit(start - 1, end, string.Empty));
        }
        else
        {
            _edits.Add(new Edit(start, end, string.Empty));
        }
    }

    private void RemoveInlineAnnotation(AnnSpan ann)
    {
        var start = _code[ann.First].Start;
        var end = _code[ann.Last].End;
        var lineStart = Lines.StartOf(_text, start);

        if (string.IsNullOrWhiteSpace(_text[lineStart..start]))
        {
            // Annotation on its own indented continuation line.
            var cutStart = lineStart;

            if (cutStart > 0 && _text[cutStart - 1] == '\n')
            {
                cutStart--;

                if (cutStart > 0 && _text[cutStart - 1] == '\r')
                {
                    cutStart--;
                }
            }

            _edits.Add(new Edit(cutStart, end, string.Empty));

            return;
        }

        if (start > 0 && _text[start - 1] == ' ')
        {
            _edits.Add(new Edit(start - 1, end, string.Empty));
        }
        else
        {
            _edits.Add(new Edit(start, end, string.Empty));
        }
    }

    private void RemoveRulesBlock(RulesBlock block, bool isSingleLine)
    {
        if (isSingleLine)
        {
            var start = block.Start;

            if (start > 0 && _text[start - 1] == ' ')
            {
                start--;
            }

            _edits.Add(new Edit(start, block.End, string.Empty));

            return;
        }

        var cutStart = Lines.StartOf(_text, block.Start);
        var cutEnd = block.End;

        while (cutEnd < _text.Length && _text[cutEnd] is ' ' or '\t')
        {
            cutEnd++;
        }

        if (cutEnd < _text.Length && _text[cutEnd] is '\r' or '\n')
        {
            cutEnd +=
                _text[cutEnd] == '\r' && cutEnd + 1 < _text.Length && _text[cutEnd + 1] == '\n'
                    ? 2
                    : 1;
        }

        // Also remove a single blank line directly above the removed rules block if present.
        var prevLineEnd = cutStart;

        if (prevLineEnd > 0 && _text[prevLineEnd - 1] == '\n')
        {
            var check = prevLineEnd - 1;

            if (check > 0 && _text[check - 1] == '\r')
            {
                check--;
            }

            var prevLineStart = Lines.StartOf(_text, check);

            if (string.IsNullOrWhiteSpace(_text[prevLineStart..check]))
            {
                cutStart = prevLineStart;
            }
        }

        _edits.Add(new Edit(cutStart, cutEnd, string.Empty));
    }

    private void InsertRulesBlock(
        int openBrace,
        int closeBrace,
        List<string> rules,
        bool isSingleLine
    )
    {
        var closeStart = _code[closeBrace].Start;

        // An entity of one line in a file of several takes the block in lines of its own. A string of C# keeps its lines.
        if (isSingleLine && !_inline && _mayAddLines)
        {
            InsertRulesBlockInLines(closeStart, rules);

            return;
        }

        if (isSingleLine)
        {
            var inner = string.Join(" ", rules.Select(x => x + ";"));
            var before = closeStart > 0 && _text[closeStart - 1] == ' ' ? string.Empty : " ";
            _edits.Add(new Edit(closeStart, closeStart, $"{before}rules {{ {inner} }} "));

            return;
        }

        var lineBreak = LineBreakOf(_text);
        var closeLineStart = Lines.StartOf(_text, closeStart);

        var entityIndent = string.IsNullOrWhiteSpace(_text[closeLineStart..closeStart])
            ? _text[closeLineStart..closeStart]
            : string.Empty;

        var memberIndent = DetectMemberIndent(openBrace, closeBrace, entityIndent);
        var block = FormatRulesBlock(rules, memberIndent, isSingleLine: false, lineBreak);

        // Insert right before the closing brace's line indentation, with a blank line separating members from rules.
        var insertAt = closeLineStart;

        var needsLeadingBlank =
            insertAt > 0 && !EndsWithBlankLine(_text, insertAt) && closeBrace > openBrace + 1;

        var prefix = needsLeadingBlank ? lineBreak : string.Empty;
        _edits.Add(new Edit(insertAt, insertAt, $"{prefix}{memberIndent}{block}{lineBreak}"));
    }

    private static string IndentStepOf(string indent) => indent.EndsWith('\t') ? "\t" : "  ";

    private void InsertRulesBlockInLines(int closeStart, List<string> rules)
    {
        var lineBreak = LineBreakOf(_text);
        var line = _text[Lines.StartOf(_text, closeStart)..closeStart];
        var entityIndent = line[..(line.Length - line.TrimStart().Length)];
        var memberIndent = entityIndent + IndentStepOf(entityIndent);
        var rulesBlock = FormatRulesBlock(rules, memberIndent, isSingleLine: false, lineBreak);
        var membersEnd = _text[..closeStart].TrimEnd().Length;

        var block = new Edit(
            membersEnd,
            closeStart,
            $"{lineBreak}{memberIndent}{rulesBlock}{lineBreak}{entityIndent}"
        );

        // An annotation that moves to the last member goes to this same place when nothing is between it and the brace,
        // and has to stay before the block: of two edits of one place, the first of the list ends up last in the text.
        _edits.Insert(0, block);
    }

    private string DetectMemberIndent(int openBrace, int closeBrace, string entityIndent)
    {
        if (openBrace + 1 < closeBrace)
        {
            var firstStart = _code[openBrace + 1].Start;
            var lineStart = Lines.StartOf(_text, firstStart);

            if (string.IsNullOrWhiteSpace(_text[lineStart..firstStart]))
            {
                var candidate = _text[lineStart..firstStart];

                if (candidate.Length > entityIndent.Length)
                {
                    return candidate;
                }
            }
        }

        return entityIndent + "  ";
    }

    private string FormatRulesBlock(
        List<string> rules,
        string indent,
        bool isSingleLine,
        string? lineBreak = null
    )
    {
        if (isSingleLine)
        {
            return $"rules {{ {string.Join(" ", rules.Select(x => x + ";"))} }}";
        }

        var br = lineBreak ?? LineBreakOf(_text);
        var step = IndentStepOf(indent);
        var ruleIndent = indent + step;

        var sb = new StringBuilder();
        sb.Append("rules {").Append(br);

        foreach (var rule in rules)
        {
            sb.Append(ruleIndent).Append(rule).Append(';').Append(br);
        }

        sb.Append(indent).Append('}');

        return sb.ToString();
    }

    private List<EntityMember> ParseMembers(int first, int closeBrace, out RulesBlock? rulesBlock)
    {
        var members = new List<EntityMember>();
        rulesBlock = null;

        for (var i = first; i < closeBrace; )
        {
            if (_code.Is(i, "rules") && _code.Is(i + 1, "{"))
            {
                var end = ClosingBraceOf(i + 1);

                if (end < 0 || end >= closeBrace)
                {
                    break;
                }

                var startPos = _code[i].Start;
                var lineStart = Lines.StartOf(_text, startPos);

                var indent = string.IsNullOrWhiteSpace(_text[lineStart..startPos])
                    ? _text[lineStart..startPos]
                    : string.Empty;

                var blockRules = ParseRulesInsideBlock(i + 2, end);

                rulesBlock = new RulesBlock(startPos, _code[end].End, indent, blockRules);

                i = end + 1;

                continue;
            }

            if (_code.Word(i) && _code.Is(i + 1, ":"))
            {
                var name = _code[i].Value;
                var typeStart = i + 2;

                if (typeStart >= closeBrace)
                {
                    break;
                }

                var kind = ClassifyMemberType(typeStart, closeBrace, out var afterType);

                var anns = new List<AnnSpan>();
                var next = Math.Min(_code.EndOfMember(i), closeBrace);
                var cursor = afterType;
                var insertAt = _code[afterType - 1].End;

                while (cursor < next && !_code.Is(cursor, "="))
                {
                    if (TryReadAnnotation(cursor, out var ann) && ann.Last < closeBrace)
                    {
                        anns.Add(ann);
                        insertAt = _code[ann.Last].End;
                        cursor = ann.Last + 1;
                    }
                    else
                    {
                        cursor++;
                    }
                }

                cursor = Math.Max(cursor, next);

                // A block of a member that was left holds no members of the entity.
                if (cursor < closeBrace && _code.Is(cursor, "{"))
                {
                    var innerClose = ClosingBraceOf(cursor);
                    cursor = innerClose < 0 ? closeBrace : innerClose + 1;
                }

                if (cursor < closeBrace && _code.Is(cursor, ";"))
                {
                    cursor++;
                }

                members.Add(new EntityMember(name, kind, anns, insertAt));
                i = cursor;

                continue;
            }

            i++;
        }

        return members;
    }

    private MemberKind ClassifyMemberType(int typeStart, int limit, out int afterType)
    {
        var typeName = _code[typeStart].Value;
        var cursor = typeStart + 1;

        // Qualified type name like module.Entity
        while (cursor + 1 < limit && _code.Is(cursor, ".") && _code.Word(cursor + 1))
        {
            typeName = _code[cursor + 1].Value;
            cursor += 2;
        }

        if (CollectionTypes.Contains(typeName) && _code.Is(cursor, "<"))
        {
            var angleEnd = cursor + 1;
            var angleDepth = 1;
            var lastTypeWord = string.Empty;

            while (angleEnd < limit && angleDepth > 0)
            {
                if (_code.Is(angleEnd, "<"))
                {
                    angleDepth++;
                }
                else if (_code.Is(angleEnd, ">"))
                {
                    angleDepth--;
                }
                else if (_code.Word(angleEnd))
                {
                    lastTypeWord = _code[angleEnd].Value;
                }

                angleEnd++;
            }

            cursor = angleEnd;

            var hasTableOrReadOption = false;

            if (cursor < limit && _code.Is(cursor, "("))
            {
                var closeParen = _code.ClosingOf(cursor);

                for (var j = cursor + 1; j < closeParen; j++)
                {
                    if (
                        (_code.Is(j, "table") || _code.Is(j, "from") || _code.Is(j, "value"))
                        && _code.Is(j + 1, ":")
                    )
                    {
                        hasTableOrReadOption = true;
                    }
                }

                cursor = closeParen + 1;
            }

            if (cursor < limit && _code.Is(cursor, "?"))
            {
                cursor++;
            }

            afterType = cursor;

            var isValueElement =
                !hasTableOrReadOption
                && (ValueTypes.Contains(lastTypeWord) || _scalars.Contains(lastTypeWord));

            return isValueElement ? MemberKind.ValueCollection : MemberKind.EntityCollection;
        }

        // Optional '?' before shared parts or after
        if (cursor < limit && _code.Is(cursor, "?"))
        {
            cursor++;
        }

        // Optional shared parts '(' ... ')'
        if (cursor < limit && _code.Is(cursor, "("))
        {
            cursor = _code.ClosingOf(cursor) + 1;
        }

        // Optional 'by (...)' key clause (086)
        if (cursor + 1 < limit && _code.Is(cursor, "by") && _code.Is(cursor + 1, "("))
        {
            cursor = _code.ClosingOf(cursor + 1) + 1;
        }

        if (cursor < limit && _code.Is(cursor, "?"))
        {
            cursor++;
        }

        afterType = cursor;

        return ValueTypes.Contains(typeName) || _scalars.Contains(typeName)
            ? MemberKind.Scalar
            : MemberKind.Reference;
    }

    private List<RuleEntry> ParseRulesInsideBlock(int first, int closeBrace)
    {
        var rules = new List<RuleEntry>();

        for (var i = first; i < closeBrace; )
        {
            if (TryReadAnnotation(i, out var ann) && ann.Last < closeBrace)
            {
                rules.Add(RuleFromAnnotation(ann) with { HasAt = true });
                i = ann.Last + 1;

                if (i < closeBrace && _code.Is(i, ";"))
                {
                    i++;
                }

                continue;
            }

            if (TryReadUnprefixedRule(i, closeBrace, out var rule))
            {
                rules.Add(rule);
                i = rule.Last + 1;

                if (i < closeBrace && _code.Is(i, ";"))
                {
                    i++;
                }

                continue;
            }

            i++;
        }

        return rules;
    }

    private bool TryReadAnnotation(int i, out AnnSpan ann)
    {
        ann = default;

        if (!_code.Is(i, "@") || !_code.Word(i + 1))
        {
            return false;
        }

        var (database, nameIdx) = ReadDatabasePrefix(i + 1, _code.Count);
        var name = _code[nameIdx].Value;
        var (openParen, last) = ReadArgumentRange(nameIdx, _code.Count);

        ann = new AnnSpan(i, last, database, name, openParen);

        return true;
    }

    private bool TryReadUnprefixedRule(int i, int limit, out RuleEntry rule)
    {
        rule = default!;

        if (!_code.Word(i))
        {
            return false;
        }

        var (database, nameIdx) = ReadDatabasePrefix(i, limit);
        var name = _code[nameIdx].Value;

        if (!RuleNames.Contains(name))
        {
            return false;
        }

        var (openParen, last) = ReadArgumentRange(nameIdx, limit);
        var startPos = _code[i].Start;
        var text = _text[startPos.._code[last].End];

        rule = new RuleEntry(
            database,
            name,
            startPos,
            startPos,
            openParen,
            last,
            text,
            HasAt: false
        );

        return true;
    }

    private (string? Database, int NameIndex) ReadDatabasePrefix(int start, int limit) =>
        Databases.Contains(_code[start].Value)
        && start + 2 < limit
        && _code.Is(start + 1, "::")
        && _code.Word(start + 2)
            ? (_code[start].Value, start + 2)
            : (null, start);

    private (int OpenParen, int Last) ReadArgumentRange(int nameIdx, int limit)
    {
        if (nameIdx + 1 < limit && _code.Is(nameIdx + 1, "("))
        {
            var openParen = nameIdx + 1;

            return (openParen, _code.ClosingOf(openParen));
        }

        return (-1, nameIdx);
    }

    private RuleEntry RuleFromAnnotation(AnnSpan ann)
    {
        var rawStart = _code[ann.First].Start;
        var ruleStart = _code[ann.First + 1].Start;
        var ruleText = _text[ruleStart.._code[ann.Last].End];

        return new RuleEntry(
            ann.Database,
            ann.Name,
            rawStart,
            ruleStart,
            ann.OpenParen,
            ann.Last,
            ruleText,
            HasAt: false
        );
    }

    private RuleEntry RuleFromMemberAnnotation(AnnSpan ann, string memberName)
    {
        var raw = _text[_code[ann.First].Start.._code[ann.Last].End];
        var withoutAt = raw.StartsWith('@') ? raw[1..] : raw;
        var open = withoutAt.IndexOf('(');

        var ruleText =
            open < 0
                ? $"{withoutAt}({memberName})"
                : $"{withoutAt[..(open + 1)]}{memberName}, {withoutAt[(open + 1)..]}";

        return new RuleEntry(
            ann.Database,
            ann.Name,
            RawStart: _code[ann.First].Start,
            RuleStart: _code[ann.First + 1].Start,
            OpenParen: -1,
            Last: -1,
            ruleText,
            HasAt: false
        );
    }

    private bool IsMemberOptionForRules(AnnSpan ann)
    {
        if (ann.OpenParen < 0 || ann.Name is not ("unique" or "index"))
        {
            return false;
        }

        var depth = 0;

        for (var i = ann.OpenParen + 1; i < ann.Last; i++)
        {
            if (_code.Is(i, "("))
            {
                depth++;
            }
            else if (_code.Is(i, ")"))
            {
                depth--;
            }
            else if (
                depth == 0
                && (
                    _code.Is(i, "where")
                    || (ann.Name == "index" && _code.Is(i, "include"))
                    || (ann.Name == "unique" && DistinctNullsFile.IsName(_code[i]))
                )
                && _code.Is(i + 1, ":")
            )
            {
                return true;
            }
        }

        return false;
    }

    private RuleOutcome ClassifyRule(
        RuleEntry rule,
        Dictionary<string, EntityMember> members,
        TableResolution table,
        bool keepUnnamedMigrationCheck = false
    )
    {
        if (rule.OpenParen < 0)
        {
            return RuleOutcome.KeepInRules;
        }

        var args = SplitTopLevelArguments(rule.OpenParen + 1, rule.Last);

        return rule.Name switch
        {
            "primary" or "unique" or "index" => TryKeyOrIndexMemberAnnotation(rule, args, members)
                is { } moved
                ? RuleOutcome.Move(moved.Member, moved.Annotation)
                : RuleOutcome.KeepInRules,
            "check" when args.Count >= 1 => ClassifyCheckRule(
                rule,
                args,
                members,
                table,
                keepUnnamedMigrationCheck
            ),
            _ => RuleOutcome.KeepInRules,
        };
    }

    private (string Member, string Annotation)? TryKeyOrIndexMemberAnnotation(
        RuleEntry rule,
        List<(int Start, int End)> args,
        Dictionary<string, EntityMember> members
    )
    {
        var positional = new List<(int Start, int End)>();
        var named = new List<string>();

        foreach (var (aStart, aEnd) in args)
        {
            if (aStart + 1 <= aEnd && _code.Word(aStart) && _code.Is(aStart + 1, ":"))
            {
                // They stand in 'rules' alone, also over one member.
                if (
                    _code[aStart].Value is "where" or "include"
                    || DistinctNullsFile.IsName(_code[aStart])
                )
                {
                    return null;
                }

                named.Add(_text[_code[aStart].Start.._code[aEnd].End]);
            }
            else
            {
                positional.Add((aStart, aEnd));
            }
        }

        if (positional.Count != 1)
        {
            return null;
        }

        var (pStart, pEnd) = positional[0];

        var isSingleName =
            _code.Word(pStart)
            && (
                pStart == pEnd
                || (rule.Name == "index" && pEnd == pStart + 1 && _code.Is(pEnd, "asc"))
            );

        if (!isSingleName)
        {
            return null;
        }

        var memberName = _code[pStart].Value;

        if (
            !members.TryGetValue(memberName, out var member)
            || !IsMemberAllowedForRule(rule.Name, member.Kind)
        )
        {
            return null;
        }

        var prefix = rule.Database is not null ? $"{rule.Database}::" : string.Empty;

        var annotation =
            named.Count == 0
                ? $"@{prefix}{rule.Name}"
                : $"@{prefix}{rule.Name}({string.Join(", ", named)})";

        return (memberName, annotation);
    }

    private RuleOutcome ClassifyCheckRule(
        RuleEntry rule,
        List<(int Start, int End)> args,
        Dictionary<string, EntityMember> members,
        TableResolution table,
        bool keepUnnamedMigrationCheck
    )
    {
        if (HasSqlLanguageArgument(args))
        {
            return RuleOutcome.KeepInRules;
        }

        var (condStart, condEnd) = args[0];

        var roots =
            _code[condStart].Kind == Lexeme.Text && condStart == condEnd
                ? CollectConditionRoots(new GoqlCode(_code[condStart].Value))
                : CollectConditionRoots(_code, condStart, condEnd);

        if (
            roots.Count != 1
            || !members.TryGetValue(roots.First(), out var member)
            || member.Kind != MemberKind.Scalar
        )
        {
            return RuleOutcome.KeepInRules;
        }

        if (HasNamedArgument(args, "name"))
        {
            return RuleOutcome.Move(member.Name, "@" + rule.RuleText);
        }

        if (keepUnnamedMigrationCheck)
        {
            return RuleOutcome.KeepInRules;
        }

        if (table.Name is not { } tableName)
        {
            return RuleOutcome.Uncertain(table.Reason!);
        }

        var sqlName = ConstraintNameOf(tableName, "check");

        return RuleOutcome.Move(member.Name, "@" + WithCheckName(rule, args, sqlName));
    }

    private TableResolution ResolveTableName(EntityHeader header)
    {
        if (header.IsTemplate)
        {
            var article = header.Kind == "trait" ? "a trait" : "an abstract entity";

            return TableResolution.Uncertain(
                $"'{header.Name}' is {article}, so the SQL name of the check depends on each concrete entity"
            );
        }

        if (ContainsHole(header.Name))
        {
            return TableResolution.Uncertain(
                $"the table name of '{header.Name}' cannot be read with certainty"
            );
        }

        var tables = header
            .PrefixAnnotations.Where(x => x.Database is null && x.Name == "table")
            .ToList();

        if (tables.Count > 1)
        {
            return TableResolution.Uncertain(
                $"'{header.Name}' has more than one '@table' annotation"
            );
        }

        if (tables.Count == 1)
        {
            return ResolveExplicitTable(header.Name, tables[0]);
        }

        return ResolveDerivedTable(header.Name);
    }

    private TableResolution ResolveExplicitTable(string entityName, AnnSpan tableAnn)
    {
        if (tableAnn.OpenParen < 0 || tableAnn.Last <= tableAnn.OpenParen)
        {
            return TableResolution.Uncertain(
                $"'{entityName}' has an unreadable '@table' annotation"
            );
        }

        var args = SplitTopLevelArguments(tableAnn.OpenParen + 1, tableAnn.Last);
        var positional = new List<(int Start, int End)>();

        foreach (var (aStart, aEnd) in args)
        {
            if (aStart + 1 <= aEnd && _code.Word(aStart) && _code.Is(aStart + 1, ":"))
            {
                continue;
            }

            positional.Add((aStart, aEnd));
        }

        if (positional.Count == 0)
        {
            return ResolveDerivedTable(entityName);
        }

        if (positional.Count > 1)
        {
            return TableResolution.Uncertain(
                $"'{entityName}' has an unreadable '@table' annotation"
            );
        }

        var (pStart, pEnd) = positional[0];

        if (
            pStart != pEnd
            || _code[pStart].Kind != Lexeme.Text
            || ContainsHole(_code[pStart].Value)
        )
        {
            return TableResolution.Uncertain(
                $"'{entityName}' has an unreadable '@table' annotation"
            );
        }

        var explicitName = _code[pStart].Value.Replace("\\\"", "\"", StringComparison.Ordinal);

        return string.IsNullOrEmpty(explicitName)
            ? ResolveDerivedTable(entityName)
            : TableResolution.Certain(explicitName);
    }

    private TableResolution ResolveDerivedTable(string entityName) =>
        _naming switch
        {
            NamingMode.Uncertain => TableResolution.Uncertain(
                $"the naming convention for '{entityName}' could not be determined"
            ),
            NamingMode.Verbatim => TableResolution.Certain(entityName),
            _ => TableResolution.Certain(ToSnakeCase(entityName)),
        };

    private string WithCheckName(RuleEntry rule, List<(int Start, int End)> args, string sqlName)
    {
        var lastArgEnd = args[^1].End;
        var insertPos = _code[lastArgEnd].End;

        var afterInsertPos =
            lastArgEnd + 1 < rule.Last && _code.Is(lastArgEnd + 1, ",")
                ? _code[lastArgEnd + 1].End
                : insertPos;

        var before = _text[rule.RuleStart..insertPos];
        var after = _text[afterInsertPos.._code[rule.Last].End];

        return $"{before}, name: {Quote(sqlName)}{after}";
    }

    private bool HasNamedArgument(List<(int Start, int End)> args, string name)
    {
        for (var k = 1; k < args.Count; k++)
        {
            if (_code.Is(args[k].Start, name) && _code.Is(args[k].Start + 1, ":"))
            {
                return true;
            }
        }

        return false;
    }

    private bool HasSqlLanguageArgument(List<(int Start, int End)> args)
    {
        for (var k = 1; k < args.Count; k++)
        {
            if (
                _code.Is(args[k].Start, "language")
                && _code.Is(args[k].Start + 1, ":")
                && args[k].Start + 2 <= args[k].End
                && _code[args[k].Start + 2].Kind == Lexeme.Text
                && _code[args[k].Start + 2].Value == "sql"
            )
            {
                return true;
            }
        }

        return false;
    }

    private List<(int Start, int End)> SplitTopLevelArguments(int first, int closeParen)
    {
        var result = new List<(int Start, int End)>();

        if (first >= closeParen)
        {
            return result;
        }

        var depth = 0;
        var argStart = first;

        for (var i = first; i < closeParen; i++)
        {
            // The comma of a list or of a block is not that of the arguments.
            if (_code.Is(i, "(") || _code.Is(i, "[") || _code.Is(i, "{"))
            {
                depth++;
            }
            else if (_code.Is(i, ")") || _code.Is(i, "]") || _code.Is(i, "}"))
            {
                depth--;
            }
            else if (depth == 0 && _code.Is(i, ","))
            {
                if (i > argStart)
                {
                    result.Add((argStart, i - 1));
                }

                argStart = i + 1;
            }
        }

        if (closeParen > argStart)
        {
            result.Add((argStart, closeParen - 1));
        }

        return result;
    }

    private int ClosingBraceOf(int open)
    {
        var depth = 0;

        for (var i = open; i < _code.Count; i++)
        {
            if (_code.Is(i, "{"))
            {
                depth++;
            }
            else if (_code.Is(i, "}"))
            {
                depth--;

                if (depth == 0)
                {
                    return i;
                }
            }
        }

        return -1;
    }

    private enum MemberKind
    {
        Scalar,
        Reference,
        ValueCollection,
        EntityCollection,
    }

    private readonly record struct AnnSpan(
        int First,
        int Last,
        string? Database,
        string Name,
        int OpenParen
    );

    private sealed record EntityHeader(
        string Name,
        bool IsTemplate,
        string Kind,
        List<AnnSpan> PrefixAnnotations
    );

    private readonly record struct TableResolution
    {
        private TableResolution(string? name, string? reason)
        {
            Name = name;
            Reason = reason;
        }

        public string? Name { get; }

        public string? Reason { get; }

        public static TableResolution Certain(string name) => new(name, null);

        public static TableResolution Uncertain(string reason) => new(null, reason);
    }

    private readonly record struct RuleOutcome
    {
        private RuleOutcome((string Member, string Annotation)? moved, string? reason)
        {
            Moved = moved;
            Reason = reason;
        }

        public static RuleOutcome KeepInRules => new(null, null);

        public (string Member, string Annotation)? Moved { get; }

        public string? Reason { get; }

        public bool IsUncertain => Reason is not null;

        public static RuleOutcome Move(string member, string annotation) =>
            new((member, annotation), null);

        public static RuleOutcome Uncertain(string reason) => new(null, reason);
    }

    private sealed record RuleEntry(
        string? Database,
        string Name,
        int RawStart,
        int RuleStart,
        int OpenParen,
        int Last,
        string RuleText,
        bool HasAt
    );

    private static bool ContainsHole(string value)
    {
        foreach (var ch in value)
        {
            if (ch >= '\uE000' && ch <= '\uF8FF')
            {
                return true;
            }
        }

        return false;
    }

    private static string Quote(string value) =>
        "\"" + value.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    // Matches NamingConventions.ToSnakeCase in Goodb.Language.
    private static string ToSnakeCase(string identifier)
    {
        if (identifier.Length == 0)
        {
            return identifier;
        }

        var sb = new StringBuilder(identifier.Length + 4);

        for (var i = 0; i < identifier.Length; i++)
        {
            var c = identifier[i];

            if (char.IsUpper(c))
            {
                if (i > 0 && identifier[i - 1] != '_')
                {
                    sb.Append('_');
                }

                sb.Append(char.ToLowerInvariant(c));
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    // Matches ConstraintNames.Of(stem, kind) and StableHash.Of in Goodb.Language.
    private static string ConstraintNameOf(string stem, string kind)
    {
        var name = $"{stem}_{kind}";

        if (Encoding.UTF8.GetByteCount(name) <= NameBytes)
        {
            return name;
        }

        var suffix = "_" + StableHashOf(name) + "_" + kind;

        return StartOf(name, NameBytes - suffix.Length) + suffix;
    }

    private static string StableHashOf(string text)
    {
        var hash = 2166136261u;

        foreach (var value in Encoding.UTF8.GetBytes(text))
        {
            hash = unchecked((hash ^ value) * 16777619u);
        }

        return hash.ToString("x8", CultureInfo.InvariantCulture);
    }

    private static string StartOf(string name, int bytes)
    {
        var length = Math.Min(name.Length, bytes);

        while (
            length > 0
            && (
                Encoding.UTF8.GetByteCount(name[..length]) > bytes
                || char.IsHighSurrogate(name[length - 1])
            )
        )
        {
            length--;
        }

        return name[..length];
    }

    private static HashSet<string> CollectScalars(GoqlCode code)
    {
        var scalars = new HashSet<string>(StringComparer.Ordinal);

        for (var i = 0; i + 2 < code.Count; i++)
        {
            if (code.Is(i, "scalar") && code.Word(i + 1) && code.Is(i + 2, "extending"))
            {
                scalars.Add(code[i + 1].Value);
            }
        }

        return scalars;
    }

    private static Dictionary<string, EntityMember> IndexMembersByName(List<EntityMember> members)
    {
        var byName = new Dictionary<string, EntityMember>(StringComparer.Ordinal);

        foreach (var member in members)
        {
            byName.TryAdd(member.Name, member);
        }

        return byName;
    }

    private static bool IsMemberAllowedForRule(string ruleName, MemberKind kind) =>
        ruleName switch
        {
            "primary" => kind == MemberKind.Scalar,
            "unique" => kind is MemberKind.Scalar or MemberKind.Reference,
            "index" => kind
                is MemberKind.Scalar
                    or MemberKind.Reference
                    or MemberKind.ValueCollection,
            _ => false,
        };

    private static string LineBreakOf(string text) =>
        text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n"
        : text.Contains('\n') ? "\n"
        : text.Contains('\r') ? "\r"
        : "\n";

    private static bool EndsWithBlankLine(string text, int before)
    {
        var i = before - 1;

        if (i >= 0 && text[i] == '\n')
        {
            i--;

            if (i >= 0 && text[i] == '\r')
            {
                i--;
            }
        }
        else if (i >= 0 && text[i] == '\r')
        {
            i--;
        }

        var lineStart = Lines.StartOf(text, Math.Max(0, i));

        return i < 0 || string.IsNullOrWhiteSpace(text[lineStart..(i + 1)]);
    }

    private static HashSet<string> CollectConditionRoots(GoqlCode code) =>
        code.Count == 0 ? [] : CollectConditionRoots(code, 0, code.Count - 1);

    private static HashSet<string> CollectConditionRoots(GoqlCode code, int condStart, int condEnd)
    {
        var roots = new HashSet<string>(StringComparer.Ordinal);

        for (var t = condStart; t <= condEnd; t++)
        {
            if (!code.Word(t))
            {
                continue;
            }

            if (t > condStart && (code.Is(t - 1, ".") || code.Is(t - 1, "::")))
            {
                continue;
            }

            if (t + 1 <= condEnd && (code.Is(t + 1, "(") || code.Is(t + 1, "::")))
            {
                continue;
            }

            var word = code[t].Value;

            if (!ConditionKeywords.Contains(word))
            {
                roots.Add(word);
            }
        }

        return roots;
    }

    private sealed record EntityMember(
        string Name,
        MemberKind Kind,
        List<AnnSpan> Annotations,
        int InsertAnnotationAt
    );

    private sealed record RulesBlock(int Start, int End, string Indent, List<RuleEntry> Rules);
}

/// <summary>
/// Rewrites removed PascalCase aggregate method calls (<c>.Count(…)</c>, <c>.Any(…)</c>, <c>.All(…)</c>,
/// <c>.Sum(…)</c>, <c>.Average(…)</c>, <c>.Min(…)</c>, <c>.Max(…)</c>) into aggregate function calls (087).
/// Renames lambda parameters or nested aliases that would shadow a name in scope, leaves unreadable files untouched,
/// is idempotent, and never touches C#.
/// </summary>
internal static class AggregateRewriter
{
    public static string Convert(
        string text,
        List<Note> notes,
        bool isWholeFile,
        bool requireQueryContext = false
    )
    {
        if (!AggregateSyntax.MayContainRemovedAggregate(text))
        {
            return text;
        }

        if (requireQueryContext && !AggregateSyntax.LooksLikeGoodbql(text))
        {
            return text;
        }

        var blanked = SqlBlocks.Blanked(text);

        if (!AggregateSyntax.IsReadable(blanked, isWholeFile ? notes : null))
        {
            return text;
        }

        var code = new GoqlCode(blanked);
        var edits = new List<Edit>();

        if (AggregateSyntax.HasUnits(code))
        {
            ScanUnits(text, code, edits, notes);
        }
        else if (!requireQueryContext)
        {
            var scope = AggregateScope.CollectImmediateScope(code, 0, code.Count);
            ScanRange(text, code, 0, code.Count, scope, edits, notes);
        }

        return Edit.Apply(text, edits);
    }

    private static void ScanUnits(string text, GoqlCode code, List<Edit> edits, List<Note> notes)
    {
        var i = 0;

        while (i < code.Count)
        {
            if (code.Is(i, "group") && code.Word(i + 1) && code.Is(i + 2, "{"))
            {
                i += 3;

                continue;
            }

            if (code.Is(i, "stream") && code.Is(i + 1, "query"))
            {
                i++;
            }

            if ((code.Is(i, "query") || code.Is(i, "mutation")) && code.Word(i + 1))
            {
                var cursor = i + 2;
                var scope = new HashSet<string>(StringComparer.Ordinal);

                if (code.Is(cursor, "("))
                {
                    var closeParam = code.ClosingOf(cursor);
                    AggregateScope.CollectParameters(code, cursor + 1, closeParam, scope);
                    cursor = closeParam + 1;
                }

                if (code.Is(cursor, "{"))
                {
                    var closeBrace = AggregateSyntax.ClosingBraceOf(code, cursor);
                    ScanUnitBody(text, code, cursor + 1, closeBrace, scope, edits, notes);
                    i = closeBrace + 1;

                    continue;
                }
            }

            if (code.Is(i, "{"))
            {
                i = AggregateSyntax.ClosingBraceOf(code, i) + 1;

                continue;
            }

            i++;
        }
    }

    private static void ScanUnitBody(
        string text,
        GoqlCode code,
        int start,
        int end,
        HashSet<string> baseScope,
        List<Edit> edits,
        List<Note> notes
    )
    {
        var scope = new HashSet<string>(baseScope, StringComparer.Ordinal);
        AggregateScope.CollectImmediateScope(code, start, end, scope);
        ScanRange(text, code, start, end, scope, edits, notes);
    }

    // Scans top-level calls in [start, end), handling outermost removed aggregate calls first so that
    // outer-to-inner scope merging knows every name in scope when renaming colliding inner lambdas/aliases.
    private static void ScanRange(
        string text,
        GoqlCode code,
        int start,
        int end,
        HashSet<string> scope,
        List<Edit> edits,
        List<Note> notes
    )
    {
        var calls = AggregateSyntax.FindOutermostCalls(code, start, end);

        foreach (var call in calls)
        {
            var effectiveScope = AggregateScope.ScopeAt(code, start, call.ReceiverStart, scope);

            if (TryRewriteCall(text, code, call, effectiveScope, notes, out var replacement))
            {
                edits.Add(
                    new Edit(code[call.ReceiverStart].Start, code[call.CloseParen].End, replacement)
                );
            }
        }
    }

    private static bool TryRewriteCall(
        string text,
        GoqlCode code,
        AggregateCallSpan call,
        HashSet<string> scope,
        List<Note> notes,
        out string replacement
    )
    {
        replacement = string.Empty;

        var isQueryReceiver = AggregateSyntax.IsParenthesizedQuery(
            code,
            call.ReceiverStart,
            call.ReceiverEnd
        );

        var argStart = call.OpenParen + 1;
        var argEnd = call.CloseParen;
        var hasArgs = argStart < argEnd;

        if (!hasArgs)
        {
            if (call.FunctionName == "all")
            {
                notes.Add(
                    new Note(
                        Lines.NumberOf(text, code[call.MethodIndex].Start),
                        "left as it was: 'All()' has no condition"
                    )
                );

                return false;
            }

            if (isQueryReceiver)
            {
                replacement = RewriteQueryWithoutLambda(text, code, call, scope, notes);

                return true;
            }

            var receiver = AggregateSyntax.Slice(text, code, call.ReceiverStart, call.ReceiverEnd);
            replacement = $"{call.FunctionName}({receiver})";

            return true;
        }

        if (
            !AggregateSyntax.TryReadLambda(
                code,
                argStart,
                argEnd,
                out var paramIndex,
                out var bodyStart
            )
        )
        {
            notes.Add(
                new Note(
                    Lines.NumberOf(text, code[call.MethodIndex].Start),
                    $"left as it was: '{code[call.MethodIndex].Value}(…)' argument is not a lambda"
                )
            );

            return false;
        }

        var paramName = code[paramIndex].Value;

        return isQueryReceiver
            ? TryRewriteQueryWithLambda(
                text,
                code,
                call,
                paramName,
                bodyStart,
                argEnd,
                scope,
                notes,
                out replacement
            )
            : TryRewriteCollectionWithLambda(
                text,
                code,
                call,
                paramName,
                bodyStart,
                argEnd,
                scope,
                notes,
                out replacement
            );
    }

    private static string RewriteQueryWithoutLambda(
        string text,
        GoqlCode code,
        AggregateCallSpan call,
        HashSet<string> scope,
        List<Note> notes
    )
    {
        var innerStart = call.ReceiverStart + 1;
        var innerEnd = call.ReceiverEnd - 1;
        var openChar = code[call.ReceiverStart].End;
        var closeChar = code[call.ReceiverEnd - 1].Start;
        var innerScope = new HashSet<string>(scope, StringComparer.Ordinal);
        AggregateScope.CollectImmediateScope(code, innerStart, innerEnd, innerScope);

        var alias = code[innerStart + 1].Value;
        var selectIndex = AggregateSyntax.FindTopLevelSelect(code, innerStart, innerEnd);

        var rawInner =
            call.FunctionName is "count" or "any"
            && selectIndex >= 0
            && AggregateSyntax.SelectsBareAlias(code, selectIndex, innerEnd, alias)
                ? AggregateSyntax.StripTrailingSelect(text, code, openChar, selectIndex, closeChar)
                : text[openChar..closeChar];

        var convertedInner = RewriteFragmentWithScope(rawInner, innerScope, notes);

        return $"{call.FunctionName}({convertedInner})";
    }

    private static bool TryRewriteQueryWithLambda(
        string text,
        GoqlCode code,
        AggregateCallSpan call,
        string paramName,
        int bodyStart,
        int bodyEnd,
        HashSet<string> scope,
        List<Note> notes,
        out string replacement
    )
    {
        replacement = string.Empty;
        var innerStart = call.ReceiverStart + 1;
        var innerEnd = call.ReceiverEnd - 1;
        var openChar = code[call.ReceiverStart].End;
        var selectIndex = AggregateSyntax.FindTopLevelSelect(code, innerStart, innerEnd);

        if (selectIndex < 0)
        {
            notes.Add(
                new Note(
                    Lines.NumberOf(text, code[call.MethodIndex].Start),
                    "left as it was: query before aggregate has no 'select'"
                )
            );

            return false;
        }

        if (AggregateSyntax.IsSelectDistinct(code, selectIndex, innerEnd))
        {
            notes.Add(
                new Note(
                    Lines.NumberOf(text, code[call.MethodIndex].Start),
                    "left as it was: lambda over a 'select distinct' query cannot be rewritten automatically"
                )
            );

            return false;
        }

        var innerScope = new HashSet<string>(scope, StringComparer.Ordinal);
        AggregateScope.CollectImmediateScope(code, innerStart, innerEnd, innerScope);

        var alias = code[innerStart + 1].Value;
        var clause = call.FunctionName is "count" or "any" ? "where" : "select";
        var rawPrefix = text[openChar..code[selectIndex].Start].TrimEnd();
        var convertedPrefix = RewriteFragmentWithScope(rawPrefix, innerScope, notes);
        var separator = SeparatorAfterPrefix(text, convertedPrefix, code[selectIndex].Start);
        var rawBody = AggregateSyntax.Slice(text, code, bodyStart, bodyEnd);

        if (AggregateSyntax.SelectsBareAlias(code, selectIndex, innerEnd, alias))
        {
            var finalBody = RewriteLambdaBody(rawBody, paramName, alias, innerScope, notes);
            replacement = $"{call.FunctionName}({convertedPrefix}{separator}{clause} {finalBody})";

            return true;
        }

        if (AggregateSyntax.SelectsCompositionOrShape(code, selectIndex, innerEnd, alias))
        {
            notes.Add(
                new Note(
                    Lines.NumberOf(text, code[call.MethodIndex].Start),
                    "left as it was: lambda over a shaped or composed query cannot be rewritten automatically"
                )
            );

            return false;
        }

        var selectedExpr = AggregateSyntax.Slice(text, code, selectIndex + 1, innerEnd);
        var selectedConverted = RewriteFragmentWithScope(selectedExpr, innerScope, notes);
        var letName = AggregateScope.ChooseFreshName(paramName, innerScope, rawBody);
        var bodyScope = new HashSet<string>(innerScope, StringComparer.Ordinal) { letName };
        var finalLetBody = RewriteLambdaBody(rawBody, paramName, letName, bodyScope, notes);

        replacement =
            $"{call.FunctionName}({convertedPrefix}{separator}let {letName} = {selectedConverted} {clause} {finalLetBody})";

        return true;
    }

    private static string SeparatorAfterPrefix(string text, string prefix, int selectStart)
    {
        if (
            GoqlTokens.Of(prefix) is not [.., { Kind: Lexeme.Comment } last]
            || last.Value.StartsWith("/*", StringComparison.Ordinal)
        )
        {
            return " ";
        }

        var newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lineStart = Lines.StartOf(text, selectStart);
        var indentEnd = lineStart;

        while (indentEnd < text.Length && text[indentEnd] is ' ' or '\t')
        {
            indentEnd++;
        }

        return newLine + text[lineStart..indentEnd];
    }

    private static bool TryRewriteCollectionWithLambda(
        string text,
        GoqlCode code,
        AggregateCallSpan call,
        string paramName,
        int bodyStart,
        int bodyEnd,
        HashSet<string> scope,
        List<Note> notes,
        out string replacement
    )
    {
        var receiver = AggregateSyntax.Slice(text, code, call.ReceiverStart, call.ReceiverEnd);
        var rawBody = AggregateSyntax.Slice(text, code, bodyStart, bodyEnd);
        var alias = AggregateScope.ChooseFreshName(paramName, scope, rawBody);
        var bodyScope = new HashSet<string>(scope, StringComparer.Ordinal) { alias };
        var finalBody = RewriteLambdaBody(rawBody, paramName, alias, bodyScope, notes);
        var clause = call.FunctionName is "count" or "any" ? "where" : "select";
        replacement = $"{call.FunctionName}(from {alias} in {receiver} {clause} {finalBody})";

        return true;
    }

    // Rewrites nested aggregates and resolves inner declaration collisions BEFORE renaming the lambda parameter,
    // so an inner shadowed alias is never conflated with references to the lambda parameter.
    private static string RewriteLambdaBody(
        string rawBody,
        string paramName,
        string targetName,
        HashSet<string> targetScope,
        List<Note> notes
    )
    {
        var rewriteScope = new HashSet<string>(targetScope, StringComparer.Ordinal) { paramName };
        var rewrittenBody = RewriteFragmentWithScope(rawBody, rewriteScope, notes);

        var collisionFreeBody = AggregateScope.AvoidScopeCollisions(
            rewrittenBody,
            targetScope,
            reserve: paramName
        );

        return targetName != paramName
            ? AggregateScope.RenameFreeIdentifier(collisionFreeBody, paramName, targetName)
            : collisionFreeBody;
    }

    private static string RewriteFragmentWithScope(
        string fragment,
        HashSet<string> scope,
        List<Note> notes
    )
    {
        if (!AggregateSyntax.MayContainRemovedAggregate(fragment))
        {
            return fragment;
        }

        var code = new GoqlCode(fragment);
        var edits = new List<Edit>();
        ScanRange(fragment, code, 0, code.Count, scope, edits, notes);

        return Edit.Apply(fragment, edits);
    }
}

internal sealed record AggregateCallSpan(
    int ReceiverStart,
    int ReceiverEnd,
    int MethodIndex,
    int OpenParen,
    int CloseParen,
    string FunctionName
);

/// <summary>Lexical and syntactic inspection helpers for <see cref="AggregateRewriter"/>.</summary>
internal static class AggregateSyntax
{
    private static readonly Dictionary<string, string> Methods = new(StringComparer.Ordinal)
    {
        ["Count"] = "count",
        ["Any"] = "any",
        ["All"] = "all",
        ["Sum"] = "sum",
        ["Average"] = "average",
        ["Min"] = "min",
        ["Max"] = "max",
    };

    public static bool MayContainRemovedAggregate(string text) =>
        text.Contains(".Count(", StringComparison.Ordinal)
        || text.Contains(".Any(", StringComparison.Ordinal)
        || text.Contains(".All(", StringComparison.Ordinal)
        || text.Contains(".Sum(", StringComparison.Ordinal)
        || text.Contains(".Average(", StringComparison.Ordinal)
        || text.Contains(".Min(", StringComparison.Ordinal)
        || text.Contains(".Max(", StringComparison.Ordinal);

    public static bool LooksLikeGoodbql(string text)
    {
        var code = new GoqlCode(text);

        for (var i = 0; i + 2 < code.Count; i++)
        {
            if (
                code.Is(i, "query")
                || code.Is(i, "mutation")
                || (code.Is(i, "from") && code.Word(i + 1) && code.Is(i + 2, "in"))
            )
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsReadable(string text, List<Note>? notes)
    {
        var tokens = GoqlTokens.Of(text);

        if (
            tokens is [.., { Kind: Lexeme.Comment } lastComment]
            && lastComment.Value.StartsWith("/*", StringComparison.Ordinal)
            && (
                lastComment.Value.Length < 4
                || !lastComment.Value.EndsWith("*/", StringComparison.Ordinal)
            )
        )
        {
            return false;
        }

        var stack = new Stack<(char Open, int Start)>();

        foreach (var token in tokens)
        {
            if (token.Kind == Lexeme.Text && !IsClosedString(text, token))
            {
                notes?.Add(
                    new Note(
                        Lines.NumberOf(text, token.Start),
                        "left as it was: an unclosed string literal was found"
                    )
                );

                return false;
            }

            if (token.Kind != Lexeme.Punctuation || token.Value.Length != 1)
            {
                continue;
            }

            var ch = token.Value[0];

            if (ch is '(' or '{' or '[')
            {
                stack.Push((ch, token.Start));
            }
            else if (ch is ')' or '}' or ']')
            {
                if (stack.Count == 0 || !Matches(stack.Peek().Open, ch))
                {
                    notes?.Add(
                        new Note(
                            Lines.NumberOf(text, token.Start),
                            $"left as it was: unexpected '{ch}'"
                        )
                    );

                    return false;
                }

                stack.Pop();
            }
        }

        if (stack.Count > 0)
        {
            var (open, start) = stack.Peek();

            notes?.Add(new Note(Lines.NumberOf(text, start), $"left as it was: unclosed '{open}'"));

            return false;
        }

        return true;
    }

    public static bool HasUnits(GoqlCode code)
    {
        var depth = 0;

        for (var i = 0; i < code.Count; i++)
        {
            if (code.Is(i, "{"))
            {
                depth++;
            }
            else if (code.Is(i, "}"))
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (depth <= 1 && (code.Is(i, "query") || code.Is(i, "mutation")))
            {
                return true;
            }
        }

        return false;
    }

    // Finds every removed aggregate call in [start, end) that is NOT contained inside another removed aggregate call.
    public static List<AggregateCallSpan> FindOutermostCalls(GoqlCode code, int start, int end)
    {
        var all = new List<AggregateCallSpan>();

        for (var i = start; i + 2 < end; i++)
        {
            if (
                !code.Is(i, ".")
                || !code.Word(i + 1)
                || !Methods.TryGetValue(code[i + 1].Value, out var function)
                || !code.Is(i + 2, "(")
            )
            {
                continue;
            }

            if (i > start && code.Is(i - 1, "?") && code[i - 1].End == code[i].Start)
            {
                continue;
            }

            var closeParen = code.ClosingOf(i + 2);

            if (closeParen >= end || !code.Is(closeParen, ")"))
            {
                continue;
            }

            var receiverStart = FindReceiverStart(code, start, i - 1);

            if (receiverStart < 0)
            {
                continue;
            }

            all.Add(new AggregateCallSpan(receiverStart, i, i + 1, i + 2, closeParen, function));
        }

        var outermost = new List<AggregateCallSpan>();

        foreach (var candidate in all)
        {
            var isNested = all.Any(other =>
                !ReferenceEquals(other, candidate)
                && other.ReceiverStart <= candidate.ReceiverStart
                && other.CloseParen >= candidate.CloseParen
            );

            if (!isNested)
            {
                outermost.Add(candidate);
            }
        }

        return outermost;
    }

    public static bool IsParenthesizedQuery(GoqlCode code, int start, int end) =>
        end - start >= 5
        && code.Is(start, "(")
        && code.Is(end - 1, ")")
        && code.Is(start + 1, "from")
        && code.Word(start + 2)
        && code.Is(start + 3, "in");

    public static bool TryReadLambda(
        GoqlCode code,
        int start,
        int end,
        out int paramIndex,
        out int bodyStart
    )
    {
        paramIndex = -1;
        bodyStart = -1;

        if (
            end - start < 4
            || !code.Word(start)
            || !code.Is(start + 1, "=")
            || !code.Is(start + 2, ">")
            || code[start + 1].End != code[start + 2].Start
        )
        {
            return false;
        }

        var depth = 0;

        for (var i = start + 3; i < end; i++)
        {
            if (code.Is(i, "(") || code.Is(i, "{") || code.Is(i, "["))
            {
                depth++;
            }
            else if (code.Is(i, ")") || code.Is(i, "}") || code.Is(i, "]"))
            {
                depth--;
            }
            else if (depth == 0 && code.Is(i, ","))
            {
                return false;
            }
        }

        paramIndex = start;
        bodyStart = start + 3;

        return true;
    }

    public static int FindTopLevelSelect(GoqlCode code, int start, int end)
    {
        var depth = 0;

        for (var i = start; i < end; i++)
        {
            if (code.Is(i, "(") || code.Is(i, "{") || code.Is(i, "["))
            {
                depth++;
            }
            else if (code.Is(i, ")") || code.Is(i, "}") || code.Is(i, "]"))
            {
                depth--;
            }
            else if (depth == 0 && code.Is(i, "select"))
            {
                return i;
            }
        }

        return -1;
    }

    public static bool IsSelectDistinct(GoqlCode code, int selectIndex, int end) =>
        selectIndex + 1 < end && code.Is(selectIndex + 1, "distinct");

    public static bool SelectsBareAlias(GoqlCode code, int selectIndex, int end, string alias) =>
        selectIndex + 2 == end
        && code.Word(selectIndex + 1)
        && code[selectIndex + 1].Value == alias;

    public static bool SelectsCompositionOrShape(
        GoqlCode code,
        int selectIndex,
        int end,
        string alias
    ) =>
        (selectIndex + 1 < end && code.Is(selectIndex + 1, "{"))
        || (
            selectIndex + 2 < end
            && code.Word(selectIndex + 1)
            && code[selectIndex + 1].Value == alias
            && code.Is(selectIndex + 2, "{")
        );

    public static string StripTrailingSelect(
        string text,
        GoqlCode code,
        int openChar,
        int selectIndex,
        int closeChar
    )
    {
        var beforeSelect = text[openChar..code[selectIndex].Start];
        var lastLineBreak = beforeSelect.LastIndexOfAny(Lines.Breaks);

        if (lastLineBreak < 0)
        {
            return beforeSelect.TrimEnd();
        }

        var afterBreak = beforeSelect[(lastLineBreak + 1)..];

        if (string.IsNullOrWhiteSpace(afterBreak))
        {
            var trailing = text[code[selectIndex].End..closeChar];
            var closeBreak = trailing.LastIndexOfAny(Lines.Breaks);
            var indent = closeBreak >= 0 ? trailing[closeBreak..] : "\n";

            return beforeSelect[..lastLineBreak] + indent;
        }

        return beforeSelect.TrimEnd();
    }

    public static string Slice(string text, GoqlCode code, int startToken, int endTokenExclusive) =>
        text[code[startToken].Start..code[endTokenExclusive - 1].End];

    public static int ClosingBraceOf(GoqlCode code, int open)
    {
        var depth = 0;

        for (var i = open; i < code.Count; i++)
        {
            depth +=
                code.Is(i, "{") ? 1
                : code.Is(i, "}") ? -1
                : 0;

            if (depth == 0)
            {
                return i;
            }
        }

        return code.Count - 1;
    }

    private static bool IsClosedString(string text, Token token) =>
        token.End - token.Start >= 2 && text[token.End - 1] == '"';

    private static bool Matches(char open, char close) =>
        (open, close) is ('(', ')') or ('{', '}') or ('[', ']');

    private static int FindReceiverStart(GoqlCode code, int limit, int endToken)
    {
        if (endToken < limit)
        {
            return -1;
        }

        var cursor = endToken;

        if (code.Is(cursor, ")"))
        {
            var open = OpeningOf(code, limit, cursor);

            if (open < 0)
            {
                return -1;
            }

            if (IsParenthesizedQuery(code, open, cursor + 1))
            {
                return open;
            }

            var isCall =
                open > limit
                && code.Word(open - 1)
                && code[open - 1].Value
                    is not ("where" or "select" or "in" or "on" or "let" or "return");

            return isCall ? -1 : open;
        }

        if (!code.Word(cursor))
        {
            return -1;
        }

        while (cursor > limit)
        {
            if (cursor - 2 >= limit && code.Is(cursor - 1, ".") && code.Word(cursor - 2))
            {
                cursor -= 2;
            }
            else if (
                cursor - 3 >= limit
                && code.Is(cursor - 1, ".")
                && code.Is(cursor - 2, "?")
                && code[cursor - 2].End == code[cursor - 1].Start
                && code.Word(cursor - 3)
            )
            {
                cursor -= 3;
            }
            else
            {
                break;
            }
        }

        return cursor > limit && (code.Is(cursor - 1, ".") || code.Is(cursor - 1, "::"))
            ? -1
            : cursor;
    }

    private static int OpeningOf(GoqlCode code, int limit, int closeParen)
    {
        var depth = 0;

        for (var i = closeParen; i >= limit; i--)
        {
            depth +=
                code.Is(i, ")") ? 1
                : code.Is(i, "(") ? -1
                : 0;

            if (depth == 0)
            {
                return i;
            }
        }

        return -1;
    }
}

/// <summary>Scope tracking and collision-safe renaming for <see cref="AggregateRewriter"/>.</summary>
internal static class AggregateScope
{
    /// <summary>
    /// Builds the effective scope at <paramref name="targetIndex"/> by adding immediate declarations of every enclosing
    /// parenthesized query block between <paramref name="rangeStart"/> and <paramref name="targetIndex"/>.
    /// </summary>
    public static HashSet<string> ScopeAt(
        GoqlCode code,
        int rangeStart,
        int targetIndex,
        HashSet<string> baseScope
    )
    {
        var openParens = new Stack<int>();

        for (var i = rangeStart; i < targetIndex; i++)
        {
            if (code.Is(i, "("))
            {
                openParens.Push(i);
            }
            else if (code.Is(i, ")") && openParens.Count > 0)
            {
                openParens.Pop();
            }
        }

        if (openParens.Count == 0)
        {
            return baseScope;
        }

        var scope = new HashSet<string>(baseScope, StringComparer.Ordinal);

        foreach (var open in openParens)
        {
            var close = code.ClosingOf(open);
            CollectImmediateScope(code, open + 1, close, scope);
        }

        return scope;
    }

    public static HashSet<string> CollectImmediateScope(GoqlCode code, int start, int end)
    {
        var scope = new HashSet<string>(StringComparer.Ordinal);
        CollectImmediateScope(code, start, end, scope);

        return scope;
    }

    public static void CollectImmediateScope(
        GoqlCode code,
        int start,
        int end,
        HashSet<string> scope
    )
    {
        var depth = 0;

        for (var i = start; i < end; i++)
        {
            if (code.Is(i, "(") || code.Is(i, "{") || code.Is(i, "["))
            {
                depth++;

                continue;
            }

            if (code.Is(i, ")") || code.Is(i, "}") || code.Is(i, "]"))
            {
                depth = Math.Max(0, depth - 1);

                continue;
            }

            if (depth != 0)
            {
                continue;
            }

            if (
                (code.Is(i, "from") || code.Is(i, "join"))
                && i + 2 < end
                && code.Word(i + 1)
                && code.Is(i + 2, "in")
            )
            {
                scope.Add(code[i + 1].Value);
            }
            else if (
                (code.Is(i, "let") || code.Is(i, "with"))
                && i + 2 < end
                && code.Word(i + 1)
                && code.Is(i + 2, "=")
            )
            {
                scope.Add(code[i + 1].Value);
            }
        }
    }

    public static void CollectParameters(GoqlCode code, int start, int end, HashSet<string> scope)
    {
        var depth = 0;

        for (var i = start; i < end; i++)
        {
            if (code.Is(i, "(") || code.Is(i, "<"))
            {
                depth++;
            }
            else if (code.Is(i, ")") || code.Is(i, ">"))
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (depth == 0 && code.Word(i) && i + 1 < end && code.Is(i + 1, ":"))
            {
                scope.Add(code[i].Value);
            }
        }
    }

    // Keeps preferred when unused in scope; otherwise picks a fresh name avoiding both scope and every word in body.
    public static string ChooseFreshName(string preferred, HashSet<string> scope, string body)
    {
        if (!scope.Contains(preferred))
        {
            return preferred;
        }

        var used = new HashSet<string>(scope, StringComparer.Ordinal);
        CollectAllWords(new GoqlCode(body), used);

        return FreeName(preferred, used);
    }

    // Renames any 'from alias in', 'join alias in', or 'let name =' declared inside 'fragment'
    // whose name collides with 'outerScope', leaving the source after 'in' and RHS of 'let' untouched.
    public static string AvoidScopeCollisions(
        string fragment,
        HashSet<string> outerScope,
        string? reserve = null
    )
    {
        var current = fragment;

        for (var pass = 0; pass < 32; pass++)
        {
            var code = new GoqlCode(current);
            var changed = false;

            for (var i = 0; i + 2 < code.Count; i++)
            {
                if (
                    !TryReadCollision(
                        code,
                        i,
                        outerScope,
                        out var name,
                        out var scopeEnd,
                        out var bodyToken
                    )
                )
                {
                    continue;
                }

                var used = new HashSet<string>(outerScope, StringComparer.Ordinal);
                CollectAllWords(code, used);

                if (reserve is not null)
                {
                    used.Add(reserve);
                }

                var fresh = FreeName(name, used);
                var nameToken = code[i + 1];
                var sliceEnd = scopeEnd < code.Count ? code[scopeEnd].Start : current.Length;
                var bodyStart = bodyToken < scopeEnd ? code[bodyToken].Start : sliceEnd;

                var renamedBody =
                    bodyStart < sliceEnd
                        ? RenameFreeIdentifier(current[bodyStart..sliceEnd], name, fresh)
                        : string.Empty;

                current =
                    current[..nameToken.Start]
                    + fresh
                    + current[nameToken.End..bodyStart]
                    + renamedBody
                    + current[sliceEnd..];

                changed = true;
                break;
            }

            if (!changed)
            {
                break;
            }
        }

        return current;
    }

    public static string RenameFreeIdentifier(string text, string oldName, string newName)
    {
        var code = new GoqlCode(text);
        var edits = new List<Edit>();

        for (var i = 0; i < code.Count; i++)
        {
            if (!code.Word(i) || code[i].Value != oldName)
            {
                continue;
            }

            // Do not rename member names after '.' or '?.', qualified names after '::', function calls 'name(...)', or composition fields 'name = ...'.
            if (i > 0 && (code.Is(i - 1, ".") || code.Is(i - 1, "::")))
            {
                continue;
            }

            if (i + 1 < code.Count && code.Is(i + 1, "("))
            {
                continue;
            }

            if (
                i + 1 < code.Count
                && code.Is(i + 1, "=")
                && !(
                    i + 2 < code.Count
                    && code.Is(i + 2, ">")
                    && code[i + 1].End == code[i + 2].Start
                )
                && IsCompositionFieldName(code, i)
            )
            {
                continue;
            }

            if (IsShapeMemberName(text, code, i))
            {
                continue;
            }

            edits.Add(new Edit(code[i].Start, code[i].End, newName));
        }

        return Edit.Apply(text, edits);
    }

    private static bool TryReadCollision(
        GoqlCode code,
        int i,
        HashSet<string> outerScope,
        out string name,
        out int scopeEnd,
        out int bodyToken
    )
    {
        name = string.Empty;
        scopeEnd = 0;
        bodyToken = 0;

        var isRow =
            (code.Is(i, "from") || code.Is(i, "join")) && code.Word(i + 1) && code.Is(i + 2, "in");

        var isLet =
            code.Is(i, "let")
            && code.Word(i + 1)
            && code.Is(i + 2, "=")
            && !(i + 3 < code.Count && code.Is(i + 3, ">") && code[i + 2].End == code[i + 3].Start);

        if (!isRow && !isLet)
        {
            return false;
        }

        name = code[i + 1].Value;

        if (!outerScope.Contains(name))
        {
            return false;
        }

        scopeEnd = FindEnclosingParenEnd(code, i);

        bodyToken = isRow
            ? SkipSourcePath(code, i + 3, scopeEnd)
            : SkipLetValue(code, i + 3, scopeEnd);

        return true;
    }

    private static int SkipSourcePath(GoqlCode code, int start, int end)
    {
        if (start >= end || !code.Word(start))
        {
            return start;
        }

        var pos = start + 1;

        while (pos < end)
        {
            if (code.Is(pos, ".") && pos + 1 < end && code.Word(pos + 1))
            {
                pos += 2;
            }
            else if (
                code.Is(pos, "?")
                && pos + 2 < end
                && code.Is(pos + 1, ".")
                && code[pos].End == code[pos + 1].Start
                && code.Word(pos + 2)
            )
            {
                pos += 3;
            }
            else
            {
                break;
            }
        }

        return pos;
    }

    private static int SkipLetValue(GoqlCode code, int start, int end)
    {
        var depth = 0;

        for (var i = start; i < end; i++)
        {
            if (code.Is(i, "(") || code.Is(i, "{") || code.Is(i, "["))
            {
                depth++;
            }
            else if (code.Is(i, ")") || code.Is(i, "}") || code.Is(i, "]"))
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (
                depth == 0
                && i > start
                && !code.Is(i - 1, ".")
                && code.Word(i)
                && IsClauseStart(code[i].Value)
            )
            {
                return i;
            }
        }

        return end;
    }

    private static bool IsClauseStart(string word) =>
        word
            is "where"
                or "let"
                or "join"
                or "left"
                or "order"
                or "skip"
                or "take"
                or "select"
                or "lock"
                or "group";

    private static void CollectAllWords(GoqlCode code, HashSet<string> used)
    {
        for (var i = 0; i < code.Count; i++)
        {
            if (code.Word(i))
            {
                used.Add(code[i].Value);
            }
        }
    }

    private static int FindEnclosingParenEnd(GoqlCode code, int fromIndex)
    {
        var depth = 0;

        for (var i = fromIndex; i < code.Count; i++)
        {
            if (code.Is(i, "(") || code.Is(i, "{"))
            {
                depth++;
            }
            else if (code.Is(i, ")") || code.Is(i, "}"))
            {
                if (depth == 0)
                {
                    return i;
                }

                depth--;
            }
        }

        return code.Count;
    }

    private static string FreeName(string baseName, HashSet<string> used)
    {
        if (!used.Contains(baseName))
        {
            return baseName;
        }

        for (var n = 1; ; n++)
        {
            var candidate = baseName + n;

            if (!used.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    private static bool IsCompositionFieldName(GoqlCode code, int wordIndex)
    {
        if (wordIndex > 0 && (code.Is(wordIndex - 1, "let") || code.Is(wordIndex - 1, "with")))
        {
            return false;
        }

        var open = FindEnclosingBrace(code, wordIndex);

        if (open <= 0)
        {
            return false;
        }

        return code.Is(open - 1, ":") || (code.Word(open - 1) && code[open - 1].Value != "set");
    }

    // A bare or nested member name directly inside a shape block such as 'p { id, owner: { name } }' or
    // newline-separated 'p {\n title\n id\n }', excluding expressions inside calls, subqueries, or RHS of '='.
    private static bool IsShapeMemberName(string text, GoqlCode code, int wordIndex)
    {
        if (wordIndex == 0 || (wordIndex + 1 < code.Count && code.Is(wordIndex + 1, "=")))
        {
            return false;
        }

        var open = FindEnclosingBrace(code, wordIndex);

        if (open <= 0)
        {
            return false;
        }

        var isShapeBlock =
            code.Is(open - 1, ":")
            || (
                code.Word(open - 1)
                && code[open - 1].Value is not ("select" or "distinct" or "returning" or "set")
            );

        if (!isShapeBlock)
        {
            return false;
        }

        var separatedBefore =
            code.Is(wordIndex - 1, "{")
            || code.Is(wordIndex - 1, ",")
            || code.Is(wordIndex - 1, ";")
            || (
                !IsExpressionContinuationBefore(code, wordIndex - 1)
                && Lines.HasBreak(text[code[wordIndex - 1].End..code[wordIndex].Start])
            );

        if (!separatedBefore)
        {
            return false;
        }

        if (wordIndex + 1 >= code.Count)
        {
            return true;
        }

        return code.Is(wordIndex + 1, ",")
            || code.Is(wordIndex + 1, ";")
            || code.Is(wordIndex + 1, "}")
            || code.Is(wordIndex + 1, ":")
            || Lines.HasBreak(text[code[wordIndex].End..code[wordIndex + 1].Start]);
    }

    // Returns the index of the immediately enclosing '{' at paren/bracket depth 0, or -1 if enclosed by '(' or '['.
    private static int FindEnclosingBrace(GoqlCode code, int wordIndex)
    {
        var braceDepth = 0;
        var parenDepth = 0;
        var bracketDepth = 0;

        for (var i = wordIndex - 1; i >= 0; i--)
        {
            if (code.Is(i, ")"))
            {
                parenDepth++;
            }
            else if (code.Is(i, "("))
            {
                if (parenDepth == 0)
                {
                    return -1;
                }

                parenDepth--;
            }
            else if (code.Is(i, "]"))
            {
                bracketDepth++;
            }
            else if (code.Is(i, "["))
            {
                if (bracketDepth == 0)
                {
                    return -1;
                }

                bracketDepth--;
            }
            else if (code.Is(i, "}"))
            {
                braceDepth++;
            }
            else if (code.Is(i, "{"))
            {
                if (braceDepth == 0 && parenDepth == 0 && bracketDepth == 0)
                {
                    return i;
                }

                braceDepth--;
            }
        }

        return -1;
    }

    private static bool IsExpressionContinuationBefore(GoqlCode code, int index) =>
        code[index].Value
            is "="
                or "=="
                or "!="
                or "<"
                or "<="
                or ">"
                or ">="
                or "+"
                or "-"
                or "*"
                or "/"
                or "%"
                or "&&"
                or "||"
                or "??"
                or "?"
                or "!"
                or ":"
                or "+="
                or "-="
                or "??="
                or "in"
                or "is"
                or "like"
                or "not"
                or "when"
                or "where"
                or "on"
                or "by"
                or "from"
                or "join"
                or "let"
                or "select"
                or "returning"
                or "else"
                or "if"
                or "skip"
                or "take"
                or "into";
}

/// <summary>
/// Entity keys, members, aliases and inheritance collected from one or more GoodbQL/GOML files so
/// <see cref="SharedReferencesRewriter"/> can rewrite <c>Target(a: b)</c> into <c>Target by (…)</c> (086).
/// </summary>
internal sealed class EntityKeyCatalog
{
    private readonly Dictionary<(string Module, string Name), DeclaredEntityKeys> _entities = new();
    private readonly Dictionary<(string Module, string Name), DeclaredEntityKeys> _kept = new();
    private readonly Dictionary<(string Module, string Name), AliasTarget> _aliases = new();

    public EntityKeyCatalog Clone()
    {
        var copy = new EntityKeyCatalog();

        foreach (var (key, value) in _entities)
        {
            copy._entities[key] = value.Clone();
        }

        foreach (var (key, value) in _kept)
        {
            copy._kept[key] = value.Clone();
        }

        foreach (var (key, target) in _aliases)
        {
            copy._aliases[key] = target;
        }

        return copy;
    }

    public void AddFrom(string text) => EntityKeyCatalogReader.ReadInto(this, text);

    public void SetEntity(string module, string name, DeclaredEntityKeys keys) =>
        _entities[(module, name)] = keys;

    public bool TryGetEntity(string module, string name, out DeclaredEntityKeys keys) =>
        _entities.TryGetValue((module, name), out keys!);

    public void RenameEntity(string module, string from, string to)
    {
        if (TryRemoveFrom(_entities, module, from, out var removedKey, out var keys))
        {
            _entities[(removedKey.Module, to)] = keys;
            UpdateReferencesToEntity(removedKey.Module, from, to);
        }
    }

    public void KeepEntity(string module, string name)
    {
        if (TryRemoveFrom(_entities, module, name, out var removedKey, out var keys))
        {
            _kept[removedKey] = keys;
        }
    }

    public void RestoreEntity(string module, string name)
    {
        if (TryRemoveFrom(_kept, module, name, out var restoredKey, out var keys))
        {
            _entities[restoredKey] = keys;
        }
    }

    public void RemoveEntity(string module, string name)
    {
        TryRemoveFrom(_entities, module, name, out _, out _);
        TryRemoveFrom(_kept, module, name, out _, out _);
    }

    public void RenameModule(string from, string to)
    {
        MoveModuleEntries(_entities, from, to);
        MoveModuleEntries(_kept, from, to);
        UpdateReferencesToModule(from, to);
    }

    private void UpdateReferencesToEntity(string targetModule, string from, string to)
    {
        foreach (var ((ownerModule, _), keys) in _entities.Concat(_kept))
        {
            foreach (var refName in keys.References.Keys.ToList())
            {
                var reference = keys.References[refName];
                var (qualifier, name) = SplitQualified(reference.TargetType);

                if (!string.Equals(name, from, StringComparison.Ordinal))
                {
                    continue;
                }

                if (qualifier is not null)
                {
                    if (string.Equals(qualifier, targetModule, StringComparison.Ordinal))
                    {
                        keys.References[refName] = reference with
                        {
                            TargetType = $"{qualifier}.{to}",
                        };
                    }
                }
                else if (
                    string.Equals(ownerModule, targetModule, StringComparison.Ordinal)
                    || targetModule.Length == 0
                )
                {
                    keys.References[refName] = reference with { TargetType = to };
                }
            }
        }
    }

    private void UpdateReferencesToModule(string from, string to)
    {
        foreach (var (_, keys) in _entities.Concat(_kept))
        {
            foreach (var refName in keys.References.Keys.ToList())
            {
                var reference = keys.References[refName];
                var (qualifier, name) = SplitQualified(reference.TargetType);

                if (
                    qualifier is not null
                    && string.Equals(qualifier, from, StringComparison.Ordinal)
                )
                {
                    keys.References[refName] = reference with { TargetType = $"{to}.{name}" };
                }
            }
        }
    }

    public void SetAlias(string module, string name, string targetType, bool isGeneric) =>
        _aliases[(module, name)] = new AliasTarget(targetType, isGeneric);

    /// <summary>
    /// Whether <paramref name="writtenType"/> resolves to an alias whose target is a generic collection or non-entity
    /// type (as opposed to an alias for an entity, which still accepts shared-part conversion).
    /// </summary>
    public bool IsNonEntityAlias(string currentModule, string writtenType) =>
        ResolveAliasTarget(currentModule, writtenType).IsNonEntity;

    public ResolvedEntityKey? Resolve(string currentModule, string writtenType) =>
        ResolveWithModule(currentModule, writtenType)?.Key;

    public (string Module, ResolvedEntityKey Key)? ResolveWithModule(
        string currentModule,
        string writtenType
    )
    {
        var entry = Find(currentModule, writtenType);

        if (entry is null)
        {
            return null;
        }

        var accumulator = new KeyAccumulator();
        CollectEntity(entry.Value.Key, entry.Value.Keys, accumulator);

        return (entry.Value.Key.Module, accumulator.Build());
    }

    private void CollectEntity(
        (string Module, string Name) key,
        DeclaredEntityKeys keys,
        KeyAccumulator accumulator
    )
    {
        if (!accumulator.Visited.Add(key))
        {
            return;
        }

        foreach (var baseName in keys.Extends)
        {
            if (Find(key.Module, baseName) is { } parent)
            {
                CollectEntity(parent.Key, parent.Keys, accumulator);
            }
        }

        accumulator.Merge(keys);
    }

    private (string Module, string Written, bool IsNonEntity) ResolveAliasTarget(
        string currentModule,
        string writtenType
    )
    {
        var seen = new HashSet<(string Module, string Name)>();
        var module = currentModule;
        var current = writtenType;

        while (FindAlias(module, current) is { } found)
        {
            if (!seen.Add(found.Key) || found.Target.IsGeneric)
            {
                return (module, current, IsNonEntity: true);
            }

            var (qualifier, name) = SplitQualified(found.Target.TypeName);
            module = qualifier ?? found.Key.Module;
            current = name;
        }

        return (module, current, IsNonEntity: false);
    }

    private ((string Module, string Name) Key, AliasTarget Target)? FindAlias(
        string currentModule,
        string writtenType
    )
    {
        var (qualifier, name) = SplitQualified(writtenType);

        if (qualifier is not null)
        {
            return _aliases.TryGetValue((qualifier, name), out var qualified)
                ? ((qualifier, name), qualified)
                : null;
        }

        if (_aliases.TryGetValue((currentModule, name), out var local))
        {
            return ((currentModule, name), local);
        }

        var matches = _aliases
            .Where(x => string.Equals(x.Key.Name, name, StringComparison.Ordinal))
            .ToList();

        return matches.Count == 1 ? (matches[0].Key, matches[0].Value) : null;
    }

    private ((string Module, string Name) Key, DeclaredEntityKeys Keys)? Find(
        string currentModule,
        string writtenType
    )
    {
        var (module, current, isNonEntity) = ResolveAliasTarget(currentModule, writtenType);

        if (isNonEntity)
        {
            return null;
        }

        var (qualifier, name) = SplitQualified(current);

        if (qualifier is not null)
        {
            return _entities.TryGetValue((qualifier, name), out var qualified)
                ? ((qualifier, name), qualified)
                : null;
        }

        if (_entities.TryGetValue((module, name), out var local))
        {
            return ((module, name), local);
        }

        var matches = _entities
            .Where(x => string.Equals(x.Key.Name, name, StringComparison.Ordinal))
            .ToList();

        return matches.Count == 1 ? (matches[0].Key, matches[0].Value) : null;
    }

    private static void MoveModuleEntries(
        Dictionary<(string Module, string Name), DeclaredEntityKeys> entries,
        string from,
        string to
    )
    {
        var moved = entries
            .Where(x => string.Equals(x.Key.Module, from, StringComparison.Ordinal))
            .ToList();

        foreach (var (key, keys) in moved)
        {
            entries.Remove(key);
            entries[(to, key.Name)] = keys;
        }
    }

    private static bool TryRemoveFrom(
        Dictionary<(string Module, string Name), DeclaredEntityKeys> entries,
        string module,
        string name,
        out (string Module, string Name) removedKey,
        out DeclaredEntityKeys keys
    )
    {
        if (entries.Remove((module, name), out keys!))
        {
            removedKey = (module, name);

            return true;
        }

        var matches = entries
            .Where(x => string.Equals(x.Key.Name, name, StringComparison.Ordinal))
            .ToList();

        if (matches.Count == 1)
        {
            removedKey = matches[0].Key;
            keys = matches[0].Value;
            entries.Remove(removedKey);

            return true;
        }

        removedKey = default;
        keys = null!;

        return false;
    }

    private static (string? Qualifier, string Name) SplitQualified(string written)
    {
        var dot = written.IndexOf('.');

        return dot < 0 ? (null, written) : (written[..dot], written[(dot + 1)..]);
    }

    private readonly record struct AliasTarget(string TypeName, bool IsGeneric);

    private sealed class KeyAccumulator
    {
        public HashSet<(string Module, string Name)> Visited { get; } = [];
        public HashSet<string> Members { get; } = new(StringComparer.Ordinal);
        public List<string> Primary { get; } = [];
        public List<List<string>> Uniques { get; } = [];

        public Dictionary<string, HashSet<string>> SharedByRef { get; } =
            new(StringComparer.Ordinal);

        public Dictionary<string, DeclaredReference> References { get; } =
            new(StringComparer.Ordinal);

        public void Merge(DeclaredEntityKeys keys)
        {
            foreach (var member in keys.Members)
            {
                Members.Add(member);
            }

            foreach (var (refName, sharedParts) in keys.SharedByRef)
            {
                if (!SharedByRef.TryGetValue(refName, out var set))
                {
                    set = new HashSet<string>(StringComparer.Ordinal);
                    SharedByRef[refName] = set;
                }

                foreach (var part in sharedParts)
                {
                    set.Add(part);
                }
            }

            foreach (var (refName, reference) in keys.References)
            {
                References[refName] = reference;
            }

            if (keys.ExplicitPrimary.Count > 0)
            {
                Primary.Clear();
                Primary.AddRange(keys.ExplicitPrimary);
            }
            else if (keys.MarkedPrimary.Count > 0)
            {
                foreach (var part in keys.MarkedPrimary)
                {
                    if (!Primary.Contains(part, StringComparer.Ordinal))
                    {
                        Primary.Add(part);
                    }
                }
            }

            foreach (var unique in keys.Uniques)
            {
                Uniques.Add(unique);
            }
        }

        public ResolvedEntityKey Build() => new(Members, Primary, Uniques, SharedByRef, References);
    }

    internal sealed record ResolvedEntityKey(
        HashSet<string> Members,
        List<string> Primary,
        List<List<string>> Uniques,
        Dictionary<string, HashSet<string>> SharedByRef,
        Dictionary<string, DeclaredReference> References
    )
    {
        public List<string>? SingleMatchingUnique(IReadOnlyList<string> sharedNames)
        {
            var candidates = Uniques
                .Where(u => sharedNames.All(x => u.Contains(x, StringComparer.Ordinal)))
                .ToList();

            return candidates.Count == 1 ? candidates[0] : null;
        }
    }
}

/// <summary>One part listed inside a <c>by (…)</c> clause on a reference member (086).</summary>
internal readonly record struct DeclaredKeyPart(string Part, bool IsShared);

/// <summary>A to-one reference member declared on an entity (086).</summary>
internal sealed record DeclaredReference(
    string TargetType,
    List<DeclaredKeyPart> KeyParts,
    List<string> OldSharedParts
)
{
    public DeclaredReference Copy() => new(TargetType, [.. KeyParts], [.. OldSharedParts]);
}

/// <summary>Key declarations accumulated for one entity or trait while scanning GoodbQL/GOML files (086).</summary>
internal sealed class DeclaredEntityKeys
{
    public List<string> Extends { get; } = [];
    public HashSet<string> Members { get; } = new(StringComparer.Ordinal);
    public List<string> MarkedPrimary { get; } = [];
    public List<string> ExplicitPrimary { get; } = [];
    public List<List<string>> Uniques { get; } = [];

    public Dictionary<string, HashSet<string>> SharedByRef { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, DeclaredReference> References { get; } = new(StringComparer.Ordinal);

    public void AddSharedPart(string refName, string holder)
    {
        if (!SharedByRef.TryGetValue(refName, out var set))
        {
            set = new HashSet<string>(StringComparer.Ordinal);
            SharedByRef[refName] = set;
        }

        set.Add(holder);
    }

    public void RenameMember(string from, string to)
    {
        if (Members.Remove(from))
        {
            Members.Add(to);
        }

        if (SharedByRef.Remove(from, out var shared))
        {
            SharedByRef[to] = shared;
        }

        if (References.Remove(from, out var reference))
        {
            References[to] = reference;
        }

        RenameInList(MarkedPrimary, from, to);
        RenameInList(ExplicitPrimary, from, to);

        foreach (var unique in Uniques)
        {
            RenameInList(unique, from, to);
        }
    }

    public void RemoveMember(string member)
    {
        Members.Remove(member);
        SharedByRef.Remove(member);
        References.Remove(member);
        MarkedPrimary.Remove(member);
        ExplicitPrimary.Remove(member);

        Uniques.RemoveAll(u =>
            u.Any(x => x == member || x.StartsWith(member + ".", StringComparison.Ordinal))
        );
    }

    public DeclaredEntityKeys Clone()
    {
        var copy = new DeclaredEntityKeys();
        copy.Extends.AddRange(Extends);

        foreach (var member in Members)
        {
            copy.Members.Add(member);
        }

        copy.MarkedPrimary.AddRange(MarkedPrimary);
        copy.ExplicitPrimary.AddRange(ExplicitPrimary);

        foreach (var unique in Uniques)
        {
            copy.Uniques.Add([.. unique]);
        }

        foreach (var (k, v) in SharedByRef)
        {
            copy.SharedByRef[k] = new HashSet<string>(v, StringComparer.Ordinal);
        }

        foreach (var (k, v) in References)
        {
            copy.References[k] = v.Copy();
        }

        return copy;
    }

    private static void RenameInList(List<string> list, string from, string to)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i] == from)
            {
                list[i] = to;
            }
            else if (list[i].StartsWith(from + ".", StringComparison.Ordinal))
            {
                list[i] = to + list[i][from.Length..];
            }
        }
    }
}

/// <summary>
/// Scans GoodbQL and GOML declarations (modules, aliases, entities, traits, and <c>alter entity</c> blocks) into an
/// <see cref="EntityKeyCatalog"/> (086).
/// </summary>
internal static class EntityKeyCatalogReader
{
    // Keep in sync with TypeMap.ValueTypes and collection keywords in Goodb.Language (verified by
    // AnnotationConverterTests.Built_in_value_types_are_not_treated_as_references_in_migrations).
    public static readonly HashSet<string> NonReferenceTypes = new(StringComparer.Ordinal)
    {
        "String",
        "Char",
        "Byte",
        "Short",
        "Int",
        "Long",
        "Float",
        "Double",
        "Decimal",
        "Bool",
        "Uuid",
        "DateTime",
        "LocalDateTime",
        "Date",
        "Time",
        "Json",
        "JsonText",
        "Bytes",
        "Set",
        "List",
        "Bag",
        "Map",
    };

    public static void ReadInto(EntityKeyCatalog catalog, string text, bool applyAlters = true)
    {
        var code = new GoqlCode(text);
        var module = string.Empty;

        for (var i = 0; i < code.Count; i++)
        {
            if (code.IsModuleDirective(i))
            {
                module = code[i + 1].Value;
                i++;

                continue;
            }

            if (TryApplySchemaChange(catalog, code, i, module, applyAlters, out var next))
            {
                i = next;
            }
        }
    }

    public static bool TryApplyStep(
        EntityKeyCatalog catalog,
        GoqlCode code,
        int start,
        string module,
        out int after
    ) => TryApplySchemaChange(catalog, code, start, module, applyAlters: true, out after);

    public static void ApplyAlter(EntityKeyCatalog catalog, GoqlCode code, int start, string module)
    {
        TryReadAlterEntity(catalog, code, start, module, applyBody: true, out _);
    }

    private static bool TryApplySchemaChange(
        EntityKeyCatalog catalog,
        GoqlCode code,
        int i,
        string module,
        bool applyAlters,
        out int after
    )
    {
        after = i;

        if (code.Is(i, "alias") && code.Word(i + 1) && code.Is(i + 2, "="))
        {
            after = ReadAlias(catalog, code, i, module);

            return true;
        }

        if (TryReadEntityOrTrait(catalog, code, i, module, out after))
        {
            return true;
        }

        if (TryReadAlterEntity(catalog, code, i, module, applyAlters, out after))
        {
            return true;
        }

        if (applyAlters && TryApplyEntityLifecycle(catalog, code, i, module, out after))
        {
            return true;
        }

        return false;
    }

    private static bool TryApplyEntityLifecycle(
        EntityKeyCatalog catalog,
        GoqlCode code,
        int i,
        string module,
        out int after
    )
    {
        after = i;

        if (code.Is(i, "rename") && code.Is(i + 1, "entity"))
        {
            var (entityMod, entityName, next) = code.ReadQualifiedName(i + 2, module);

            if (entityName is not null && code.Is(next, "to") && code.Word(next + 1))
            {
                catalog.RenameEntity(entityMod, entityName, code[next + 1].Value);
                after = next + 1;

                return true;
            }
        }

        if (
            (code.Is(i, "drop") || code.Is(i, "keep") || code.Is(i, "restore"))
            && code.Is(i + 1, "entity")
        )
        {
            var (entityMod, entityName, next) = code.ReadQualifiedName(i + 2, module);

            if (entityName is not null)
            {
                if (code.Is(i, "keep"))
                {
                    catalog.KeepEntity(entityMod, entityName);
                }
                else if (code.Is(i, "restore"))
                {
                    catalog.RestoreEntity(entityMod, entityName);
                }
                else
                {
                    catalog.RemoveEntity(entityMod, entityName);
                }

                after = next - 1;

                return true;
            }
        }

        if (
            code.Is(i, "rename")
            && code.Is(i + 1, "module")
            && code.Word(i + 2)
            && code.Is(i + 3, "to")
            && code.Word(i + 4)
        )
        {
            catalog.RenameModule(code[i + 2].Value, code[i + 4].Value);
            after = i + 4;

            return true;
        }

        return false;
    }

    private static int ReadAlias(EntityKeyCatalog catalog, GoqlCode code, int start, string module)
    {
        var aliasName = code[start + 1].Value;
        var (targetMod, targetName, next) = code.ReadQualifiedName(start + 3, null);

        if (targetName is null)
        {
            return start + 2;
        }

        var isGeneric = code.Is(next, "<");
        var writtenTarget = targetMod.Length > 0 ? $"{targetMod}.{targetName}" : targetName;
        catalog.SetAlias(module, aliasName, writtenTarget, isGeneric);

        return next - 1;
    }

    private static bool TryReadEntityOrTrait(
        EntityKeyCatalog catalog,
        GoqlCode code,
        int start,
        string currentModule,
        out int after
    )
    {
        after = start;

        if (
            code.TryReadEntityHeader(start, currentModule)
            is not var (module, name, extends, annotationStarts, openBrace)
        )
        {
            return false;
        }

        var close = code.ClosingBraceOf(openBrace);

        if (close < 0)
        {
            return false;
        }

        var keys = new DeclaredEntityKeys();
        keys.Extends.AddRange(extends);
        ApplyHeaderAnnotations(code, annotationStarts, keys);
        ParseEntityBody(code, openBrace + 1, close, keys);
        catalog.SetEntity(module, name, keys);
        after = close;

        return true;
    }

    private static bool TryReadAlterEntity(
        EntityKeyCatalog catalog,
        GoqlCode code,
        int start,
        string currentModule,
        bool applyBody,
        out int after
    )
    {
        after = start;

        if (
            code.TryReadAlterEntityHeader(start, currentModule)
            is not var (entityModule, entityName, openBrace)
        )
        {
            return false;
        }

        var close = code.ClosingBraceOf(openBrace);

        if (close < 0)
        {
            return false;
        }

        if (applyBody && catalog.TryGetEntity(entityModule, entityName, out var keys))
        {
            ApplyAlterBody(code, openBrace + 1, close, keys);
        }

        after = close;

        return true;
    }

    private static void ApplyHeaderAnnotations(
        GoqlCode code,
        List<int> annotationStarts,
        DeclaredEntityKeys keys
    )
    {
        foreach (var annStart in annotationStarts)
        {
            ReadAnnotation(code, annStart, out var annName, out var annArgs);

            if (annName == "primary" && annArgs is not null)
            {
                keys.ExplicitPrimary.Clear();
                keys.ExplicitPrimary.AddRange(annArgs);
            }
            else if (annName == "unique" && annArgs is not null)
            {
                keys.Uniques.Add(annArgs);
            }
        }
    }

    private static void ParseEntityBody(
        GoqlCode code,
        int first,
        int close,
        DeclaredEntityKeys keys
    )
    {
        for (var i = first; i < close; )
        {
            if (code.Is(i, "rules") && code.Is(i + 1, "{"))
            {
                var rulesClose = code.ClosingBraceOf(i + 1);

                if (rulesClose < 0 || rulesClose >= close)
                {
                    break;
                }

                ParseRulesBlock(code, i + 2, rulesClose, keys);
                i = rulesClose + 1;

                continue;
            }

            if (code.Word(i) && code.Is(i + 1, ":"))
            {
                i = ReadMember(code, i, close, keys);

                continue;
            }

            if (code.Is(i, "{"))
            {
                var nested = code.ClosingBraceOf(i);
                i = nested < 0 ? close : nested + 1;

                continue;
            }

            i++;
        }
    }

    private static void ApplyAlterBody(GoqlCode code, int first, int close, DeclaredEntityKeys keys)
    {
        for (var i = first; i < close; )
        {
            if (code.Is(i, "add") || code.Is(i, "alter") || code.Is(i, "restore"))
            {
                if (code.Word(i + 1) && code.Is(i + 2, ":"))
                {
                    i = ReadMember(code, i + 1, close, keys);

                    continue;
                }

                if (code.Is(i, "add") && TryApplyAddedRule(code, i + 1, keys, out var afterRule))
                {
                    i = afterRule;

                    continue;
                }
            }
            else if (
                code.Is(i, "remove") && TryApplyRemovedRule(code, i + 1, keys, out var afterRemove)
            )
            {
                i = afterRemove;

                continue;
            }
            else if (
                code.Is(i, "rename")
                && code.Word(i + 1)
                && code.Is(i + 2, "to")
                && code.Word(i + 3)
            )
            {
                keys.RenameMember(code[i + 1].Value, code[i + 3].Value);
                i += 4;

                continue;
            }
            else if ((code.Is(i, "drop") || code.Is(i, "keep")) && code.Word(i + 1))
            {
                keys.RemoveMember(code[i + 1].Value);
                i += 2;

                continue;
            }

            if (code.Is(i, "{"))
            {
                var nested = code.ClosingBraceOf(i);
                i = nested < 0 ? close : nested + 1;

                continue;
            }

            i++;
        }
    }

    private static bool TryApplyAddedRule(
        GoqlCode code,
        int start,
        DeclaredEntityKeys keys,
        out int after
    )
    {
        after = start;
        var ruleIndex = code.Is(start, "@") ? start + 1 : start;

        if (
            (!code.Is(ruleIndex, "primary") && !code.Is(ruleIndex, "unique"))
            || !code.Is(ruleIndex + 1, "(")
        )
        {
            return false;
        }

        var ruleEnd = code.ClosingOf(ruleIndex + 1);
        var args = ReadRuleTargets(code, ruleIndex + 1, ruleEnd);

        if (args is not null)
        {
            if (code.Is(ruleIndex, "primary"))
            {
                keys.ExplicitPrimary.Clear();
                keys.ExplicitPrimary.AddRange(args);
            }
            else
            {
                keys.Uniques.Add(args);
            }
        }

        after = ruleEnd + 1;

        return true;
    }

    private static bool TryApplyRemovedRule(
        GoqlCode code,
        int start,
        DeclaredEntityKeys keys,
        out int after
    )
    {
        after = start;
        var ruleIndex = code.Is(start, "@") ? start + 1 : start;

        if (code.Is(ruleIndex, "primary") && code.Is(ruleIndex + 1, "("))
        {
            keys.ExplicitPrimary.Clear();
            keys.MarkedPrimary.Clear();
            after = code.ClosingOf(ruleIndex + 1) + 1;

            return true;
        }

        if (code.Is(ruleIndex, "unique") && code.Is(ruleIndex + 1, "("))
        {
            var ruleEnd = code.ClosingOf(ruleIndex + 1);
            var args = ReadRuleTargets(code, ruleIndex + 1, ruleEnd);

            if (args is not null)
            {
                var targetSet = new HashSet<string>(args, StringComparer.Ordinal);
                keys.Uniques.RemoveAll(u => targetSet.SetEquals(u));
            }

            after = ruleEnd + 1;

            return true;
        }

        return false;
    }

    private static int ReadMember(GoqlCode code, int nameIndex, int limit, DeclaredEntityKeys keys)
    {
        var memberName = code[nameIndex].Value;
        keys.Members.Add(memberName);
        var cursor = nameIndex + 2;

        if (cursor >= limit)
        {
            return limit;
        }

        var (writtenType, isGeneric, afterType) = ReadTypeExpression(code, cursor, limit);
        cursor = afterType;

        var keyParts = new List<DeclaredKeyPart>();
        var oldSharedParts = new List<string>();

        cursor = ReadMemberSharedClause(
            code,
            cursor,
            limit,
            memberName,
            keys,
            keyParts,
            oldSharedParts
        );

        if (writtenType is not null && !isGeneric && !NonReferenceTypes.Contains(writtenType))
        {
            keys.References[memberName] = new DeclaredReference(
                writtenType,
                keyParts,
                oldSharedParts
            );
        }
        else
        {
            keys.References.Remove(memberName);
        }

        var end = Math.Min(code.EndOfMember(nameIndex), limit);
        cursor = ReadMemberAnnotations(code, cursor, end, memberName, keys);

        return cursor < limit && code.Is(cursor, ";") ? cursor + 1 : cursor;
    }

    private static (string? WrittenType, bool IsGeneric, int Next) ReadTypeExpression(
        GoqlCode code,
        int cursor,
        int limit
    )
    {
        var typeParts = new List<string>();

        while (cursor < limit && code.Word(cursor))
        {
            typeParts.Add(code[cursor].Value);
            cursor++;

            if (cursor < limit && code.Is(cursor, "."))
            {
                cursor++;

                continue;
            }

            break;
        }

        var isGeneric = cursor < limit && code.Is(cursor, "<");

        if (isGeneric)
        {
            var depth = 1;
            cursor++;

            while (cursor < limit && depth > 0)
            {
                if (code.Is(cursor, "<"))
                {
                    depth++;
                }
                else if (code.Is(cursor, ">"))
                {
                    depth--;
                }
                else if (code.Is(cursor, "{"))
                {
                    var nested = code.ClosingBraceOf(cursor);
                    cursor = nested < 0 ? limit - 1 : nested;
                }

                cursor++;
            }
        }

        if (cursor < limit && code.Is(cursor, "?"))
        {
            cursor++;
        }

        var writtenType = typeParts.Count > 0 ? string.Join(".", typeParts) : null;

        return (writtenType, isGeneric, cursor);
    }

    private static int ReadMemberSharedClause(
        GoqlCode code,
        int cursor,
        int limit,
        string memberName,
        DeclaredEntityKeys keys,
        List<DeclaredKeyPart> keyParts,
        List<string> oldSharedParts
    )
    {
        if (cursor < limit && code.Is(cursor, "("))
        {
            var closeParen = code.ClosingOf(cursor);
            CollectOldSharedParts(code, cursor + 1, closeParen, memberName, keys, oldSharedParts);
            cursor = closeParen + 1;
        }
        else if (cursor + 1 < limit && code.Is(cursor, "by") && code.Is(cursor + 1, "("))
        {
            var closeParen = code.ClosingOf(cursor + 1);
            CollectNewSharedParts(code, cursor + 2, closeParen, memberName, keys, keyParts);
            cursor = closeParen + 1;
        }

        return cursor < limit && code.Is(cursor, "?") ? cursor + 1 : cursor;
    }

    private static int ReadMemberAnnotations(
        GoqlCode code,
        int cursor,
        int end,
        string memberName,
        DeclaredEntityKeys keys
    )
    {
        while (cursor < end)
        {
            if (code.Is(cursor, "@") && code.Word(cursor + 1))
            {
                var next = ReadAnnotation(code, cursor, out var annName, out var annArgs);

                if (annName == "primary" && (annArgs is null || annArgs.Count == 0))
                {
                    if (!keys.MarkedPrimary.Contains(memberName, StringComparer.Ordinal))
                    {
                        keys.MarkedPrimary.Add(memberName);
                    }
                }
                else if (annName == "unique" && (annArgs is null || annArgs.Count == 0))
                {
                    keys.Uniques.Add([memberName]);
                }

                cursor = next;

                continue;
            }

            cursor++;
        }

        return cursor;
    }

    private static void CollectOldSharedParts(
        GoqlCode code,
        int first,
        int closeParen,
        string memberName,
        DeclaredEntityKeys keys,
        List<string> oldSharedParts
    )
    {
        for (var i = first; i < closeParen; i++)
        {
            if (code.Word(i) && code.Is(i + 1, ":") && code.Word(i + 2))
            {
                oldSharedParts.Add(code[i].Value);
                keys.AddSharedPart(memberName, code[i + 2].Value);
                i += 2;
            }
        }
    }

    private static void CollectNewSharedParts(
        GoqlCode code,
        int first,
        int closeParen,
        string memberName,
        DeclaredEntityKeys keys,
        List<DeclaredKeyPart> keyParts
    )
    {
        for (var i = first; i < closeParen; )
        {
            if (!code.Word(i))
            {
                i++;

                continue;
            }

            var part = code[i].Value;
            i++;

            while (i + 1 < closeParen && code.Is(i, ".") && code.Word(i + 1))
            {
                part = $"{part}.{code[i + 1].Value}";
                i += 2;
            }

            var isShared = i < closeParen && code.Is(i, "shared");

            if (isShared)
            {
                i++;

                if (i + 1 < closeParen && code.Is(i, "with") && code.Word(i + 1))
                {
                    keys.AddSharedPart(memberName, code[i + 1].Value);
                    i += 2;
                }
                else
                {
                    keys.AddSharedPart(memberName, part);
                }
            }

            keyParts.Add(new DeclaredKeyPart(part, isShared));

            while (i < closeParen && !code.Is(i, ","))
            {
                i++;
            }

            if (i < closeParen && code.Is(i, ","))
            {
                i++;
            }
        }
    }

    private static void ParseRulesBlock(
        GoqlCode code,
        int first,
        int close,
        DeclaredEntityKeys keys
    )
    {
        for (var i = first; i < close; )
        {
            if (code.Is(i, "@"))
            {
                i++;
            }

            if ((code.Is(i, "primary") || code.Is(i, "unique")) && code.Is(i + 1, "("))
            {
                var closeParen = code.ClosingOf(i + 1);
                var targets = ReadRuleTargets(code, i + 1, closeParen);

                if (targets is not null)
                {
                    if (code.Is(i, "primary"))
                    {
                        keys.ExplicitPrimary.Clear();
                        keys.ExplicitPrimary.AddRange(targets);
                    }
                    else
                    {
                        keys.Uniques.Add(targets);
                    }
                }

                i = closeParen + 1;

                continue;
            }

            i++;
        }
    }

    // Reads positional target names from `primary(...)` or `unique(...)`; returns null for partial uniques (`where:`).
    private static List<string>? ReadRuleTargets(GoqlCode code, int openParen, int closeParen)
    {
        var targets = new List<string>();

        for (var i = openParen + 1; i < closeParen; )
        {
            if (code.Is(i, ","))
            {
                i++;

                continue;
            }

            if (code.Word(i) && code.Is(i + 1, ":"))
            {
                if (code.Is(i, "where"))
                {
                    return null;
                }

                // Skip named option like `name: "…"`
                i += 2;

                while (i < closeParen && !code.Is(i, ","))
                {
                    if (code.Is(i, "("))
                    {
                        i = code.ClosingOf(i) + 1;
                    }
                    else
                    {
                        i++;
                    }
                }

                continue;
            }

            if (code.Word(i))
            {
                var name = code[i].Value;
                i++;

                while (i + 1 < closeParen && code.Is(i, ".") && code.Word(i + 1))
                {
                    name = $"{name}.{code[i + 1].Value}";
                    i += 2;
                }

                targets.Add(name);

                continue;
            }

            i++;
        }

        return targets.Count > 0 ? targets : null;
    }

    private static int ReadAnnotation(
        GoqlCode code,
        int atIndex,
        out string? name,
        out List<string>? targets
    )
    {
        name = null;
        targets = null;
        var i = atIndex + 1;

        if (!code.Word(i))
        {
            return i;
        }

        if (code.Is(i + 1, "::") && code.Word(i + 2))
        {
            i += 3;
        }
        else
        {
            name = code[i].Value;
            i++;
        }

        if (i < code.Count && code.Is(i, "("))
        {
            var closeParen = code.ClosingOf(i);

            if (name is "primary" or "unique")
            {
                targets = ReadRuleTargets(code, i, closeParen);
            }

            return closeParen + 1;
        }

        return i;
    }
}

/// <summary>
/// Rewrites removed shared-part references <c>Target(a: b)</c> and <c>Target(a: b)?</c> into
/// <c>Target by (a shared with b, …)</c> and <c>Target? by (…)</c> (086).
/// </summary>
internal sealed class SharedReferencesRewriter
{
    private static readonly HashSet<string> CollectionOptionNames = new(StringComparer.Ordinal)
    {
        "order",
        "key",
        "owner",
        "index",
        "start",
        "from",
        "value",
        "table",
        "schema",
    };

    private static readonly HashSet<string> ValueTypes = new(StringComparer.Ordinal)
    {
        "String",
        "Char",
        "Byte",
        "Short",
        "Int",
        "Long",
        "Float",
        "Double",
        "Decimal",
        "Bool",
        "Uuid",
        "DateTime",
        "LocalDateTime",
        "Date",
        "Time",
        "Json",
        "JsonText",
        "Bytes",
    };

    private readonly string _text;
    private readonly GoqlCode _code;
    private readonly EntityKeyCatalog _catalog;
    private readonly List<Note> _notes;
    private readonly List<Edit> _edits = [];
    private string _module = string.Empty;

    private SharedReferencesRewriter(string text, EntityKeyCatalog? external, List<Note> notes)
    {
        _text = text;
        _code = new GoqlCode(text);
        _catalog = external?.Clone() ?? new EntityKeyCatalog();
        EntityKeyCatalogReader.ReadInto(_catalog, text, applyAlters: false);
        _notes = notes;
    }

    private void Scan()
    {
        for (var i = 0; i < _code.Count; i++)
        {
            if (_code.IsModuleDirective(i))
            {
                _module = _code[i + 1].Value;
                i++;

                continue;
            }

            if (_code.Is(i, "alter"))
            {
                if (TryScanAlterEntity(i, out var next))
                {
                    EntityKeyCatalogReader.ApplyAlter(_catalog, _code, i, _module);
                    i = next;
                }

                continue;
            }

            if (TryScanEntityOrTrait(i, out var after))
            {
                i = after;
            }
        }
    }

    private bool TryScanAlterEntity(int start, out int after)
    {
        after = start;

        if (_code.TryReadAlterEntityHeader(start, _module) is not var (_, _, openBrace))
        {
            return false;
        }

        var close = _code.ClosingBraceOf(openBrace);

        if (close < 0)
        {
            return false;
        }

        for (var j = openBrace + 1; j < close; )
        {
            if (
                (_code.Is(j, "add") || _code.Is(j, "alter") || _code.Is(j, "restore"))
                && _code.Word(j + 1)
                && _code.Is(j + 2, ":")
            )
            {
                j = ScanMember(j + 1, close);

                continue;
            }

            if (_code.Is(j, "{"))
            {
                var nested = _code.ClosingBraceOf(j);
                j = nested < 0 ? close : nested + 1;

                continue;
            }

            j++;
        }

        after = close;

        return true;
    }

    private bool TryScanEntityOrTrait(int start, out int after)
    {
        after = start;

        if (_code.TryReadEntityHeader(start, _module) is not var (_, _, _, _, openBrace))
        {
            return false;
        }

        var close = _code.ClosingBraceOf(openBrace);

        if (close < 0)
        {
            return false;
        }

        for (var j = openBrace + 1; j < close; )
        {
            if (_code.Is(j, "rules") && _code.Is(j + 1, "{"))
            {
                var rulesClose = _code.ClosingBraceOf(j + 1);
                j = rulesClose < 0 ? close : rulesClose + 1;

                continue;
            }

            if (_code.Word(j) && _code.Is(j + 1, ":"))
            {
                j = ScanMember(j, close);

                continue;
            }

            if (_code.Is(j, "{"))
            {
                var nested = _code.ClosingBraceOf(j);
                j = nested < 0 ? close : nested + 1;

                continue;
            }

            j++;
        }

        after = close;

        return true;
    }

    private int ScanMember(int nameIndex, int limit)
    {
        var typeStart = nameIndex + 2;

        if (typeStart >= limit || !_code.Word(typeStart))
        {
            return typeStart;
        }

        var (typeText, cursor) = ReadWrittenType(typeStart, limit);

        if (
            cursor >= limit
            || !_code.Is(cursor, "(")
            || ValueTypes.Contains(typeText)
            || _catalog.IsNonEntityAlias(_module, typeText)
        )
        {
            return NextAfterMember(nameIndex, limit);
        }

        var openParen = cursor;
        var closeParen = _code.ClosingOf(openParen);

        if (closeParen >= limit)
        {
            return NextAfterMember(nameIndex, limit);
        }

        var pairs = TryReadPairs(openParen, closeParen);

        if (pairs is null || pairs.Count == 0)
        {
            return NextAfterMember(nameIndex, limit);
        }

        var hasQuestion = closeParen + 1 < limit && _code.Is(closeParen + 1, "?");

        if (TryBuildReplacement(typeText, openParen, pairs, hasQuestion) is { } replacement)
        {
            var replaceEnd = hasQuestion ? _code[closeParen + 1].End : _code[closeParen].End;

            // The parts are written anew, which would take the comments between them away.
            if (_code.Comments(_code[openParen].Start, replaceEnd, []).Any())
            {
                AddNote(
                    openParen,
                    $"shared-part reference '{typeText}(…)' left as it is: it holds a comment; write 'by (…)' by hand"
                );
            }
            else
            {
                _edits.Add(new Edit(_code[openParen].Start, replaceEnd, replacement));
            }
        }

        return NextAfterMember(nameIndex, limit);
    }

    private (string TypeText, int Next) ReadWrittenType(int start, int limit)
    {
        var name = _code[start].Value;

        return start + 2 < limit && _code.Is(start + 1, ".") && _code.Word(start + 2)
            ? ($"{name}.{_code[start + 2].Value}", start + 3)
            : (name, start + 1);
    }

    private string? TryBuildReplacement(
        string typeText,
        int openParen,
        List<(string Part, string Holder)> pairs,
        bool hasQuestion
    )
    {
        var target = _catalog.Resolve(_module, typeText);

        if (target is null)
        {
            if (!pairs.All(x => CollectionOptionNames.Contains(x.Part)))
            {
                AddNote(
                    openParen,
                    $"shared-part reference '{typeText}(…)' left as it is: target entity '{typeText}' is not declared here"
                );
            }

            return null;
        }

        // Collection options on a non-collection target without any matching target member stay untouched (ORM300).
        if (
            pairs.All(x => CollectionOptionNames.Contains(x.Part))
            && !pairs.Any(x => target.Members.Contains(x.Part))
        )
        {
            return null;
        }

        var sharedMap = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var (part, holder) in pairs)
        {
            if (!sharedMap.TryAdd(part, holder))
            {
                AddNote(
                    openParen,
                    $"shared-part reference '{typeText}(…)' repeats '{part}' and was left as it is"
                );

                return null;
            }
        }

        var keyParts = ChooseKeyParts(target, pairs);

        if (keyParts is null)
        {
            AddNote(
                openParen,
                $"shared-part reference '{typeText}(…)' left as it is: key of '{typeText}' could not be determined"
            );

            return null;
        }

        return FormatByClause(keyParts, sharedMap, hasQuestion);
    }

    private void AddNote(int tokenIndex, string message) =>
        _notes.Add(new Note(Lines.NumberOf(_text, _code[tokenIndex].Start), message));

    private List<(string Part, string Holder)>? TryReadPairs(int openParen, int closeParen)
    {
        var pairs = new List<(string Part, string Holder)>();
        var i = openParen + 1;

        if (i >= closeParen)
        {
            return null;
        }

        while (i < closeParen)
        {
            var (part, afterPart) = ReadDottedName(i, closeParen);

            if (
                part is null
                || afterPart + 1 >= closeParen
                || !_code.Is(afterPart, ":")
                || !_code.Word(afterPart + 1)
            )
            {
                return null;
            }

            var value = _code[afterPart + 1].Value;

            if (value is "true" or "false" or "null")
            {
                return null;
            }

            pairs.Add((part, value));
            i = afterPart + 2;

            if (i == closeParen)
            {
                break;
            }

            if (!_code.Is(i, ","))
            {
                return null;
            }

            i++;

            if (i == closeParen)
            {
                return null;
            }
        }

        return pairs;
    }

    private (string? Name, int Next) ReadDottedName(int start, int limit)
    {
        if (start >= limit || !_code.Word(start))
        {
            return (null, start);
        }

        var parts = new List<string> { _code[start].Value };
        var i = start + 1;

        while (i + 1 < limit && _code.Is(i, ".") && _code.Word(i + 1))
        {
            parts.Add(_code[i + 1].Value);
            i += 2;
        }

        return (string.Join(".", parts), i);
    }

    private int NextAfterMember(int name, int limit)
    {
        var end = Math.Min(_code.EndOfMember(name), limit);

        return end < limit && _code.Is(end, ";") ? end + 1 : end;
    }

    public static List<Edit> Edits(string text, List<Note> notes, EntityKeyCatalog? external = null)
    {
        var rewriter = new SharedReferencesRewriter(text, external, notes);
        rewriter.Scan();

        return rewriter._edits;
    }

    private static string FormatByClause(
        List<string> keyParts,
        Dictionary<string, string> sharedMap,
        bool hasQuestion
    )
    {
        var formatted = keyParts.Select(part =>
            sharedMap.TryGetValue(part, out var holder)
                ? holder == part
                    ? $"{part} shared"
                    : $"{part} shared with {holder}"
                : part
        );

        var joined = string.Join(", ", formatted);

        return hasQuestion ? $"? by ({joined})" : $" by ({joined})";
    }

    private static List<string>? ChooseKeyParts(
        EntityKeyCatalog.ResolvedEntityKey target,
        List<(string Part, string Holder)> pairs
    )
    {
        var sharedNames = pairs.Select(x => x.Part).ToList();

        return target.Primary.Count > 0
            ? ChooseKeyPartsWithPrimary(target, sharedNames)
            : ChooseKeyPartsFromUniques(target, sharedNames);
    }

    private static List<string>? ChooseKeyPartsWithPrimary(
        EntityKeyCatalog.ResolvedEntityKey target,
        List<string> sharedNames
    )
    {
        if (sharedNames.All(x => target.Primary.Contains(x, StringComparer.Ordinal)))
        {
            return target.Primary;
        }

        var wanted = new HashSet<string>(target.Primary, StringComparer.Ordinal);
        wanted.UnionWith(sharedNames);

        if (target.Uniques.FirstOrDefault(u => wanted.SetEquals(u)) is { } exactUnique)
        {
            return exactUnique;
        }

        if (MatchUniqueCoveredByReferences(target, wanted) is { } covered)
        {
            return covered;
        }

        return sharedNames.All(target.Members.Contains)
            ?
            [
                .. sharedNames,
                .. target.Primary.Where(x => !sharedNames.Contains(x, StringComparer.Ordinal)),
            ]
            : null;
    }

    // A composite reference in `wanted` (like `venue` in `Shift`) may cover an extra shared member in `unique`.
    private static List<string>? MatchUniqueCoveredByReferences(
        EntityKeyCatalog.ResolvedEntityKey target,
        HashSet<string> wanted
    )
    {
        var coveredByRefs = new HashSet<string>(StringComparer.Ordinal);

        foreach (var name in wanted)
        {
            if (target.SharedByRef.TryGetValue(name, out var covered))
            {
                coveredByRefs.UnionWith(covered);
            }
        }

        if (coveredByRefs.Count == 0)
        {
            return null;
        }

        var matching = target.Uniques.FirstOrDefault(u =>
            wanted.IsSubsetOf(u) && u.All(x => wanted.Contains(x) || coveredByRefs.Contains(x))
        );

        return matching is null ? null : [.. matching.Where(wanted.Contains)];
    }

    // Target has no primary key: match an unambiguous unique containing all shared parts.
    private static List<string>? ChooseKeyPartsFromUniques(
        EntityKeyCatalog.ResolvedEntityKey target,
        List<string> sharedNames
    ) => target.SingleMatchingUnique(sharedNames);
}

/// <summary>
/// Rewrites removed literal reference assignments (<c>t.boss = 1</c>) and comparisons (<c>t.boss == 1</c>) in GOML
/// data statements into explicit part form (<c>t.boss.id = 1</c>, <c>t.boss.id == 1</c>) when the reference has a
/// single own key part, leaving <c>t.boss = null</c> and reference-to-reference copies/comparisons intact (086).
/// </summary>
internal sealed class MigrationDataReferencesRewriter
{
    private static readonly HashSet<string> StatementStarters = new(StringComparer.Ordinal)
    {
        "module",
        "create",
        "external",
        "adopt",
        "alter",
        "rename",
        "keep",
        "restore",
        "drop",
        "declare",
        "run",
        "sql",
        "postgres",
        "sqlite",
        "todo",
        "without",
        "insert",
        "update",
        "delete",
    };

    private static readonly HashSet<string> ContinuationOperators = new(StringComparer.Ordinal)
    {
        "+",
        "-",
        "*",
        "/",
        "%",
        "&&",
        "||",
        "==",
        "!=",
        "<",
        "<=",
        ">",
        ">=",
        "?",
        ":",
        ",",
        "=",
        "(",
        "[",
        "is",
        "in",
        "not",
        "and",
        "or",
    };

    private static readonly HashSet<string> ComparisonOperators = new(StringComparer.Ordinal)
    {
        "==",
        "!=",
        "<",
        "<=",
        ">",
        ">=",
    };

    private readonly string _text;
    private readonly GoqlCode _code;
    private readonly EntityKeyCatalog _catalog;
    private readonly List<Note> _notes;
    private readonly List<Edit> _edits = [];
    private string _module = string.Empty;

    private MigrationDataReferencesRewriter(
        string text,
        EntityKeyCatalog? external,
        List<Note> notes
    )
    {
        _text = text;
        _code = new GoqlCode(text);
        _catalog = external?.Clone() ?? new EntityKeyCatalog();
        _notes = notes;
    }

    private void Scan()
    {
        for (var i = 0; i < _code.Count; i++)
        {
            if (_code.IsModuleDirective(i))
            {
                _module = _code[i + 1].Value;
                i++;

                continue;
            }

            if (_code.Is(i, "run") && _code.Is(i + 1, "{"))
            {
                var close = _code.ClosingBraceOf(i + 1);
                i = close < 0 ? _code.Count - 1 : close;

                continue;
            }

            if (_code.Is(i, "declare") && _code.Is(i + 1, "{"))
            {
                i++;

                continue;
            }

            if (EntityKeyCatalogReader.TryApplyStep(_catalog, _code, i, _module, out var afterStep))
            {
                i = afterStep;

                continue;
            }

            if (_code.Is(i, "insert") && TryScanInsert(i, out var afterInsert))
            {
                i = afterInsert;

                continue;
            }

            if (_code.Is(i, "update") && TryScanUpdate(i, out var afterUpdate))
            {
                i = afterUpdate;

                continue;
            }

            if (_code.Is(i, "delete") && TryScanDelete(i, out var afterDelete))
            {
                i = afterDelete;
            }
        }
    }

    private bool TryScanInsert(int start, out int after)
    {
        after = start;

        if (
            !TryScanBlockStatement(
                start,
                scanMatchedBy: false,
                out var alias,
                out var entity,
                out var closeBrace
            )
        )
        {
            return false;
        }

        after = TryScanElseClause(closeBrace + 1, "update", alias, entity, closeBrace);

        return true;
    }

    private bool TryScanUpdate(int start, out int after)
    {
        after = start;

        if (
            !TryScanBlockStatement(
                start,
                scanMatchedBy: true,
                out var alias,
                out var entity,
                out var closeBrace
            )
        )
        {
            return false;
        }

        after = TryScanElseClause(closeBrace + 1, "insert", alias, entity, closeBrace);

        return true;
    }

    private bool TryScanBlockStatement(
        int start,
        bool scanMatchedBy,
        out string alias,
        out (string Module, EntityKeyCatalog.ResolvedEntityKey Key)? entity,
        out int closeBrace
    )
    {
        closeBrace = start;

        if (!TryReadDataHeader(start + 1, out entity, out alias, out var cursor))
        {
            return false;
        }

        var openBrace = FindOpenBrace(cursor);

        if (openBrace < 0)
        {
            return false;
        }

        closeBrace = _code.ClosingBraceOf(openBrace);

        if (closeBrace < 0)
        {
            return false;
        }

        if (entity is { } resolved)
        {
            if (scanMatchedBy && _code.Is(cursor, "matched") && _code.Is(cursor + 1, "by"))
            {
                ScanUpdateMatchedBy(cursor + 2, openBrace, alias, resolved);
            }

            ScanConditionClauses(cursor, openBrace, alias, resolved);
            ScanAssignmentBlock(openBrace, closeBrace, alias, resolved);
        }

        return true;
    }

    private int TryScanElseClause(
        int next,
        string action,
        string alias,
        (string Module, EntityKeyCatalog.ResolvedEntityKey Key)? entity,
        int fallback
    )
    {
        if (!_code.Is(next, "else") || !_code.Is(next + 1, action))
        {
            return fallback;
        }

        var clauseStart = next + 2;
        var clauseEnd = FindElseClauseEnd(clauseStart, out var openBrace);

        if (entity is { } resolved)
        {
            ScanConditionClauses(clauseStart, clauseEnd, alias, resolved);
        }

        if (openBrace < 0)
        {
            return Math.Max(fallback, clauseEnd - 1);
        }

        var closeBrace = _code.ClosingBraceOf(openBrace);

        if (closeBrace < 0)
        {
            return fallback;
        }

        if (entity is { } resolvedBlock)
        {
            ScanAssignmentBlock(openBrace, closeBrace, alias, resolvedBlock);
        }

        return closeBrace;
    }

    private void ScanUpdateMatchedBy(
        int start,
        int limit,
        string alias,
        (string Module, EntityKeyCatalog.ResolvedEntityKey Key) entity
    )
    {
        var end = FindConditionClauseEnd(start, limit);
        var depth = 0;
        var itemStart = start;

        for (var i = start; i <= end; i++)
        {
            var isBoundary = i == end;

            if (!isBoundary)
            {
                if (_code.Is(i, "(") || _code.Is(i, "["))
                {
                    depth++;
                }
                else if (_code.Is(i, ")") || _code.Is(i, "]"))
                {
                    depth--;
                }
                else if (depth == 0 && _code.Is(i, ","))
                {
                    isBoundary = true;
                }
            }

            if (!isBoundary)
            {
                continue;
            }

            ScanUpdateMatchedByItem(itemStart, i, alias, entity);
            itemStart = i + 1;
        }
    }

    private void ScanUpdateMatchedByItem(
        int itemStart,
        int itemEnd,
        string alias,
        (string Module, EntityKeyCatalog.ResolvedEntityKey Key) entity
    )
    {
        if (
            itemStart + 4 > itemEnd
            || !_code.Is(itemStart, alias)
            || !_code.Is(itemStart + 1, ".")
            || !_code.Word(itemStart + 2)
            || !_code.Is(itemStart + 3, "==")
        )
        {
            return;
        }

        var memberIndex = itemStart + 2;
        var memberName = _code[memberIndex].Value;
        var rhsStart = itemStart + 4;

        if (entity.Key.References.ContainsKey(memberName))
        {
            var trimmedStart = rhsStart;
            var trimmedEnd = itemEnd;
            StripOuterParens(ref trimmedStart, ref trimmedEnd);

            var isBypassed =
                trimmedStart >= trimmedEnd
                || (trimmedStart + 1 == trimmedEnd && _code.Is(trimmedStart, "null"))
                || IsReferenceChain(trimmedStart, trimmedEnd, alias, entity);

            if (!isBypassed)
            {
                var line = Lines.NumberOf(_text, _code[memberIndex].Start);

                _notes.Add(
                    new Note(
                        line,
                        $"'{alias}.{memberName}' in 'update … matched by' was not rewritten; "
                            + $"compare it by the parts of its key, as '{alias}.{memberName}.<part> == …'"
                    )
                );
            }
        }

        ScanExpressionTokens(rhsStart, itemEnd, alias, entity);
    }

    private bool TryScanDelete(int start, out int after)
    {
        after = start;

        if (!TryReadDataHeader(start + 1, out var entity, out var alias, out var cursor))
        {
            return false;
        }

        var end = FindDeleteEnd(cursor);

        if (entity is { } resolved)
        {
            ScanConditionClauses(cursor, end, alias, resolved);
        }

        after = Math.Max(start, end - 1);

        return true;
    }

    private bool TryReadDataHeader(
        int start,
        out (string Module, EntityKeyCatalog.ResolvedEntityKey Key)? entity,
        out string alias,
        out int next
    )
    {
        entity = null;
        alias = string.Empty;
        next = start;

        var (entityMod, entityName, afterName) = _code.ReadQualifiedName(start, _module);

        if (entityName is null || !_code.Word(afterName))
        {
            return false;
        }

        alias = _code[afterName].Value;
        entity = _catalog.ResolveWithModule(entityMod, entityName);
        next = afterName + 1;

        return true;
    }

    private int FindOpenBrace(int start)
    {
        var depth = 0;

        for (var i = start; i < _code.Count; i++)
        {
            if (_code.Is(i, "(") || _code.Is(i, "["))
            {
                depth++;
            }
            else if (_code.Is(i, ")") || _code.Is(i, "]"))
            {
                depth--;
            }
            else if (depth == 0)
            {
                if (_code.Is(i, "{"))
                {
                    return i;
                }

                if (_code.Is(i, ";") || _code.Is(i, "}"))
                {
                    return -1;
                }
            }
        }

        return -1;
    }

    private int FindElseClauseEnd(int start, out int openBrace)
    {
        openBrace = -1;
        var depth = 0;

        for (var i = start; i < _code.Count; i++)
        {
            if (_code.Is(i, "(") || _code.Is(i, "["))
            {
                depth++;
            }
            else if (_code.Is(i, ")") || _code.Is(i, "]"))
            {
                depth--;
            }
            else if (depth == 0)
            {
                if (_code.Is(i, "{"))
                {
                    openBrace = i;

                    return i;
                }

                if (_code.Is(i, ";") || _code.Is(i, "}") || _code.Is(i, "else"))
                {
                    return i;
                }

                if (StartsNextStatement(i))
                {
                    return i;
                }
            }
        }

        return _code.Count;
    }

    private int FindDeleteEnd(int start)
    {
        var depth = 0;

        for (var i = start; i < _code.Count; i++)
        {
            if (_code.Is(i, "(") || _code.Is(i, "["))
            {
                depth++;
            }
            else if (_code.Is(i, ")") || _code.Is(i, "]"))
            {
                depth--;
            }
            else if (depth == 0)
            {
                if (_code.Is(i, ";") || _code.Is(i, "}"))
                {
                    return i;
                }

                if (StartsNextStatement(i))
                {
                    return i;
                }
            }
        }

        return _code.Count;
    }

    private bool StartsNextStatement(int i) =>
        i > 0
        && !_code.Is(i - 1, ".")
        && HasLineBreakBetween(i - 1, i)
        && StatementStarters.Contains(_code[i].Value);

    private void ScanAssignmentBlock(
        int openBrace,
        int closeBrace,
        string alias,
        (string Module, EntityKeyCatalog.ResolvedEntityKey Key) entity
    )
    {
        var i = openBrace + 1;

        while (i < closeBrace)
        {
            if (_code.Is(i, ";") || _code.Is(i, "overwrite"))
            {
                i++;

                continue;
            }

            if (
                _code.Is(i, alias)
                && _code.Is(i + 1, ".")
                && _code.Word(i + 2)
                && i + 2 < closeBrace
            )
            {
                var memberIndex = i + 2;
                var memberName = _code[memberIndex].Value;
                var opStart = SkipAssignmentTargetSuffix(memberIndex + 1, closeBrace);
                var isDirectMember = opStart == memberIndex + 1;

                if (
                    TryReadAssignmentOperator(
                        opStart,
                        closeBrace,
                        out var isReplace,
                        out var rhsStart
                    )
                )
                {
                    var rhsEnd = FindAssignmentEnd(rhsStart, closeBrace, alias);

                    if (
                        isDirectMember
                        && isReplace
                        && entity.Key.References.TryGetValue(memberName, out var reference)
                    )
                    {
                        RewriteReferenceAssignment(
                            alias,
                            memberIndex,
                            memberName,
                            entity,
                            reference,
                            rhsStart,
                            rhsEnd
                        );
                    }

                    ScanExpressionTokens(rhsStart, rhsEnd, alias, entity);
                    i = rhsEnd;

                    continue;
                }
            }

            i++;
        }
    }

    private int SkipAssignmentTargetSuffix(int start, int limit)
    {
        var cursor = start;

        while (cursor + 1 < limit && _code.Is(cursor, ".") && _code.Word(cursor + 1))
        {
            cursor += 2;
        }

        while (cursor < limit && _code.Is(cursor, "["))
        {
            cursor = SkipBracketGroup(cursor, limit);
        }

        return cursor;
    }

    private int SkipBracketGroup(int openBracket, int limit)
    {
        var depth = 0;

        for (var i = openBracket; i < limit; i++)
        {
            if (_code.Is(i, "["))
            {
                depth++;
            }
            else if (_code.Is(i, "]"))
            {
                depth--;

                if (depth == 0)
                {
                    return i + 1;
                }
            }
        }

        return limit;
    }

    private bool TryReadAssignmentOperator(
        int start,
        int limit,
        out bool isReplace,
        out int rhsStart
    )
    {
        isReplace = false;
        rhsStart = start;

        if (start < limit && _code.Is(start, "="))
        {
            isReplace = true;
            rhsStart = start + 1;

            return true;
        }

        if (
            start + 2 < limit
            && _code.Is(start, "?")
            && _code.Is(start + 1, "?")
            && _code.Is(start + 2, "=")
        )
        {
            isReplace = true;
            rhsStart = start + 3;

            return true;
        }

        if (
            start + 1 < limit
            && (_code.Is(start, "+") || _code.Is(start, "-"))
            && _code.Is(start + 1, "=")
        )
        {
            rhsStart = start + 2;

            return true;
        }

        return false;
    }

    private int FindAssignmentEnd(int rhsStart, int closeBrace, string alias)
    {
        var depth = 0;

        for (var i = rhsStart; i < closeBrace; i++)
        {
            if (_code.Is(i, "(") || _code.Is(i, "["))
            {
                depth++;
            }
            else if (_code.Is(i, ")") || _code.Is(i, "]"))
            {
                depth--;
            }
            else if (depth == 0)
            {
                if (_code.Is(i, ";"))
                {
                    return i;
                }

                if (
                    i > rhsStart
                    && HasLineBreakBetween(i - 1, i)
                    && !ContinuationOperators.Contains(_code[i - 1].Value)
                    && StartsAssignment(i, closeBrace, alias)
                )
                {
                    return i;
                }
            }
        }

        return closeBrace;
    }

    private bool StartsAssignment(int index, int closeBrace, string alias) =>
        _code.Is(index, "overwrite")
        || (
            index + 2 < closeBrace
            && _code.Is(index, alias)
            && _code.Is(index + 1, ".")
            && _code.Word(index + 2)
        );

    private void RewriteReferenceAssignment(
        string alias,
        int memberIndex,
        string memberName,
        (string Module, EntityKeyCatalog.ResolvedEntityKey Key) entity,
        DeclaredReference reference,
        int rhsStart,
        int rhsEnd
    )
    {
        StripOuterParens(ref rhsStart, ref rhsEnd);

        if (rhsStart >= rhsEnd)
        {
            return;
        }

        if (rhsStart + 1 == rhsEnd && _code.Is(rhsStart, "null"))
        {
            return;
        }

        if (IsReferenceChain(rhsStart, rhsEnd, alias, entity))
        {
            return;
        }

        ApplyReferencePartRewrite(alias, memberIndex, memberName, entity.Module, reference, "= …");
    }

    private void ScanConditionClauses(
        int start,
        int end,
        string alias,
        (string Module, EntityKeyCatalog.ResolvedEntityKey Key) entity
    )
    {
        for (var i = start; i < end; i++)
        {
            if (!_code.Is(i, "where") && !_code.Is(i, "if"))
            {
                continue;
            }

            var clauseEnd = FindConditionClauseEnd(i + 1, end);
            ScanExpressionTokens(i + 1, clauseEnd, alias, entity);
            i = clauseEnd - 1;
        }
    }

    private int FindConditionClauseEnd(int start, int limit)
    {
        var depth = 0;

        for (var i = start; i < limit; i++)
        {
            if (_code.Is(i, "(") || _code.Is(i, "["))
            {
                depth++;
            }
            else if (_code.Is(i, ")") || _code.Is(i, "]"))
            {
                depth--;
            }
            else if (
                depth == 0
                && (_code.Is(i, "set") || _code.Is(i, "where") || _code.Is(i, "if"))
            )
            {
                return i;
            }
        }

        return limit;
    }

    private void ScanExpressionTokens(
        int start,
        int end,
        string alias,
        (string Module, EntityKeyCatalog.ResolvedEntityKey Key) entity
    )
    {
        for (var i = start; i + 2 < end; i++)
        {
            if (
                (i > start && _code.Is(i - 1, "."))
                || !_code.Is(i, alias)
                || !_code.Is(i + 1, ".")
                || !_code.Word(i + 2)
            )
            {
                continue;
            }

            var isReference = TryResolveReferenceChain(
                i,
                end,
                alias,
                entity,
                out var chainEnd,
                out var memberPath,
                out var ownerModule,
                out var reference
            );

            if (!isReference || reference is null)
            {
                i = chainEnd;

                continue;
            }

            RewriteExpressionReference(
                start,
                end,
                i,
                chainEnd,
                alias,
                memberPath,
                ownerModule,
                entity,
                reference
            );

            i = chainEnd;
        }
    }

    private void RewriteExpressionReference(
        int start,
        int end,
        int aliasIndex,
        int memberIndex,
        string alias,
        string memberPath,
        string ownerModule,
        (string Module, EntityKeyCatalog.ResolvedEntityKey Key) entity,
        DeclaredReference reference
    )
    {
        var (exprStart, exprEnd) = ExpandBalancedParens(start, end, aliasIndex, memberIndex);
        var rightOp = exprEnd + 1;

        if (
            rightOp < end
            && (
                _code.Is(rightOp, "in")
                || (_code.Is(rightOp, "not") && rightOp + 1 < end && _code.Is(rightOp + 1, "in"))
            )
        )
        {
            ApplyReferencePartRewrite(
                alias,
                memberIndex,
                memberPath,
                ownerModule,
                reference,
                "in […]"
            );

            return;
        }

        if (rightOp < end && ComparisonOperators.Contains(_code[rightOp].Value))
        {
            var allowReferencePeer = _code[rightOp].Value is "==" or "!=";

            if (
                PrecedesOperand(start, exprStart - 1)
                || !IsBypassedComparisonOperand(rightOp + 1, end, alias, entity, allowReferencePeer)
            )
            {
                ApplyReferencePartRewrite(
                    alias,
                    memberIndex,
                    memberPath,
                    ownerModule,
                    reference,
                    $"{_code[rightOp].Value} …"
                );

                return;
            }
        }

        var leftOp = exprStart - 1;

        if (leftOp >= start && ComparisonOperators.Contains(_code[leftOp].Value))
        {
            var allowReferencePeer = _code[leftOp].Value is "==" or "!=";

            if (
                ContinuesOperand(exprEnd + 1, end)
                || !IsBypassedComparisonBefore(start, leftOp, alias, entity, allowReferencePeer)
            )
            {
                ApplyReferencePartRewrite(
                    alias,
                    memberIndex,
                    memberPath,
                    ownerModule,
                    reference,
                    $"{_code[leftOp].Value} …"
                );
            }
        }
    }

    // Expands [exprStart, exprEnd] only across balanced parentheses that wrap exclusively this reference.
    private (int Start, int End) ExpandBalancedParens(
        int limitStart,
        int limitEnd,
        int exprStart,
        int exprEnd
    )
    {
        while (
            exprStart > limitStart
            && exprEnd + 1 < limitEnd
            && _code.Is(exprStart - 1, "(")
            && _code.ClosingOf(exprStart - 1) == exprEnd + 1
        )
        {
            exprStart--;
            exprEnd++;
        }

        return (exprStart, exprEnd);
    }

    private bool IsBypassedComparisonOperand(
        int start,
        int limit,
        string alias,
        (string Module, EntityKeyCatalog.ResolvedEntityKey Key) entity,
        bool allowReferencePeer
    )
    {
        if (start >= limit)
        {
            return false;
        }

        if (_code.Is(start, "("))
        {
            var close = _code.ClosingOf(start);

            return close < limit
                && !ContinuesOperand(close + 1, limit)
                && IsExactNullOrReference(start + 1, close, alias, entity, allowReferencePeer);
        }

        if (_code.Is(start, "null") && !ContinuesOperand(start + 1, limit))
        {
            return true;
        }

        return allowReferencePeer
            && TryResolveReferenceChain(
                start,
                limit,
                alias,
                entity,
                out var refEnd,
                out _,
                out _,
                out _
            )
            && !ContinuesOperand(refEnd + 1, limit);
    }

    private bool IsBypassedComparisonBefore(
        int start,
        int opIndex,
        string alias,
        (string Module, EntityKeyCatalog.ResolvedEntityKey Key) entity,
        bool allowReferencePeer
    )
    {
        var last = opIndex - 1;

        if (last < start)
        {
            return false;
        }

        if (_code.Is(last, ")"))
        {
            var open = FindOpeningParen(start, last);

            return open >= start
                && !PrecedesOperand(start, open - 1)
                && IsExactNullOrReference(open + 1, last, alias, entity, allowReferencePeer);
        }

        if (_code.Is(last, "null") && !PrecedesOperand(start, last - 1))
        {
            return true;
        }

        return allowReferencePeer
            && TryFindTrailingReferenceChain(start, last, alias, entity, out var chainStart)
            && !PrecedesOperand(start, chainStart - 1);
    }

    private bool IsExactNullOrReference(
        int start,
        int end,
        string alias,
        (string Module, EntityKeyCatalog.ResolvedEntityKey Key) entity,
        bool allowReferencePeer
    )
    {
        StripOuterParens(ref start, ref end);

        if (start + 1 == end && _code.Is(start, "null"))
        {
            return true;
        }

        return allowReferencePeer && IsReferenceChain(start, end, alias, entity);
    }

    private bool ContinuesOperand(int index, int limit) =>
        index < limit
        && (
            _code.Is(index, ".")
            || (_code.Is(index, "?") && index + 1 < limit && _code.Is(index + 1, "?"))
            || _code.Is(index, "is")
            || _code.Is(index, "in")
            || _code.Is(index, "+")
            || _code.Is(index, "-")
            || _code.Is(index, "*")
            || _code.Is(index, "/")
            || _code.Is(index, "%")
        );

    private bool PrecedesOperand(int start, int index) =>
        index >= start
        && (
            _code.Is(index, ".")
            || (index > start && _code.Is(index - 1, "?") && _code.Is(index, "?"))
            || _code.Is(index, "+")
            || _code.Is(index, "-")
            || _code.Is(index, "*")
            || _code.Is(index, "/")
            || _code.Is(index, "%")
        );

    private int FindOpeningParen(int start, int closeParen)
    {
        var depth = 0;

        for (var i = closeParen; i >= start; i--)
        {
            if (_code.Is(i, ")"))
            {
                depth++;
            }
            else if (_code.Is(i, "("))
            {
                depth--;

                if (depth == 0)
                {
                    return i;
                }
            }
        }

        return -1;
    }

    private bool IsReferenceChain(
        int start,
        int end,
        string alias,
        (string Module, EntityKeyCatalog.ResolvedEntityKey Key) entity
    ) =>
        TryResolveReferenceChain(start, end, alias, entity, out var refEnd, out _, out _, out _)
        && refEnd + 1 == end;

    private bool TryFindTrailingReferenceChain(
        int start,
        int last,
        string alias,
        (string Module, EntityKeyCatalog.ResolvedEntityKey Key) entity,
        out int chainStart
    )
    {
        chainStart = last;

        if (!_code.Word(last))
        {
            return false;
        }

        var cursor = last;

        while (cursor - 2 >= start && _code.Is(cursor - 1, ".") && _code.Word(cursor - 2))
        {
            cursor -= 2;
        }

        chainStart = cursor;

        return TryResolveReferenceChain(
                chainStart,
                last + 1,
                alias,
                entity,
                out var refEnd,
                out _,
                out _,
                out _
            )
            && refEnd == last;
    }

    private bool TryResolveReferenceChain(
        int start,
        int limit,
        string alias,
        (string Module, EntityKeyCatalog.ResolvedEntityKey Key) entity,
        out int endIndex,
        out string memberPath,
        out string ownerModule,
        out DeclaredReference? reference
    )
    {
        endIndex = start;
        memberPath = string.Empty;
        ownerModule = entity.Module;
        reference = null;

        if (
            start + 2 >= limit
            || !_code.Is(start, alias)
            || !_code.Is(start + 1, ".")
            || !_code.Word(start + 2)
        )
        {
            return false;
        }

        var segments = new List<string> { _code[start + 2].Value };
        var cursor = start + 2;

        while (cursor + 2 < limit && _code.Is(cursor + 1, ".") && _code.Word(cursor + 2))
        {
            cursor += 2;
            segments.Add(_code[cursor].Value);
        }

        endIndex = cursor;
        var current = entity;

        for (var j = 0; j < segments.Count - 1; j++)
        {
            if (
                !current.Key.References.TryGetValue(segments[j], out var hop)
                || _catalog.ResolveWithModule(current.Module, hop.TargetType) is not { } target
            )
            {
                return false;
            }

            current = target;
        }

        if (!current.Key.References.TryGetValue(segments[^1], out var leaf))
        {
            return false;
        }

        ownerModule = current.Module;
        memberPath = string.Join(".", segments);
        reference = leaf;

        return true;
    }

    private void StripOuterParens(ref int start, ref int end)
    {
        while (start + 1 < end && _code.Is(start, "(") && _code.ClosingOf(start) == end - 1)
        {
            start++;
            end--;
        }
    }

    private void ApplyReferencePartRewrite(
        string alias,
        int memberIndex,
        string memberName,
        string entityModule,
        DeclaredReference reference,
        string exampleSuffix
    )
    {
        var resolution = ResolveSingleOwnPart(entityModule, reference, []);

        if (resolution.PartPath is { } partPath)
        {
            var token = _code[memberIndex];
            _edits.Add(new Edit(token.End, token.End, "." + partPath));

            return;
        }

        var line = Lines.NumberOf(_text, _code[memberIndex].Start);

        _notes.Add(
            new Note(
                line,
                $"'{alias}.{memberName}' could not be rewritten ({resolution.Reason}); "
                    + $"rewrite it by hand as '{alias}.{memberName}.<part> {exampleSuffix}'"
            )
        );
    }

    private (string? PartPath, string? Reason) ResolveSingleOwnPart(
        string entityModule,
        DeclaredReference reference,
        HashSet<(string Module, string Target)> visited
    )
    {
        var ownParts = OwnPartsFromByClause(reference);

        if (ownParts is null)
        {
            if (
                _catalog.ResolveWithModule(entityModule, reference.TargetType)
                is not var (targetModule, target)
            )
            {
                return (null, $"target '{reference.TargetType}' is not declared here");
            }

            if (!visited.Add((targetModule, reference.TargetType)))
            {
                return (null, $"circular key reference through '{reference.TargetType}'");
            }

            var targetOwnParts = OwnPartsFromTarget(target, reference.OldSharedParts);

            if (targetOwnParts is null || targetOwnParts.Count == 0)
            {
                return (null, $"'{reference.TargetType}' has no single own key part");
            }

            return ExpandSinglePart(targetModule, target, targetOwnParts, visited);
        }

        if (ownParts.Count == 0)
        {
            return (null, "all key parts are shared");
        }

        if (ownParts.Count > 1)
        {
            return (null, $"it has several own key parts ({string.Join(", ", ownParts)})");
        }

        if (
            _catalog.ResolveWithModule(entityModule, reference.TargetType)
            is var (mod, resolvedTarget)
        )
        {
            if (visited.Add((mod, reference.TargetType)))
            {
                return ExpandSinglePart(mod, resolvedTarget, ownParts, visited);
            }
        }

        return (ownParts[0], null);
    }

    private (string? PartPath, string? Reason) ExpandSinglePart(
        string targetModule,
        EntityKeyCatalog.ResolvedEntityKey target,
        List<string> ownParts,
        HashSet<(string Module, string Target)> visited
    )
    {
        if (ownParts.Count > 1)
        {
            return (null, $"it has several own key parts ({string.Join(", ", ownParts)})");
        }

        var part = ownParts[0];

        if (
            !part.Contains('.', StringComparison.Ordinal)
            && target.References.TryGetValue(part, out var nested)
        )
        {
            var inner = ResolveSingleOwnPart(targetModule, nested, visited);

            return inner.PartPath is { } innerPath
                ? ($"{part}.{innerPath}", null)
                : (null, inner.Reason);
        }

        return (part, null);
    }

    private bool HasLineBreakBetween(int first, int second) =>
        _text[_code[first].End.._code[second].Start].Any(GoqlTokens.IsLineEnd);

    public static List<Edit> Edits(string text, List<Note> notes, EntityKeyCatalog? external = null)
    {
        var rewriter = new MigrationDataReferencesRewriter(text, external, notes);
        rewriter.Scan();

        return rewriter._edits;
    }

    private static List<string>? OwnPartsFromByClause(DeclaredReference reference) =>
        reference.KeyParts.Count == 0
            ? null
            : [.. reference.KeyParts.Where(x => !x.IsShared).Select(x => x.Part)];

    private static List<string>? OwnPartsFromTarget(
        EntityKeyCatalog.ResolvedEntityKey target,
        List<string> oldSharedParts
    )
    {
        if (oldSharedParts.Count == 0)
        {
            return target.Primary.Count > 0 ? [.. target.Primary] : null;
        }

        var sharedSet = new HashSet<string>(oldSharedParts, StringComparer.Ordinal);

        if (
            target.Primary.Count > 0
            && oldSharedParts.All(x => target.Primary.Contains(x, StringComparer.Ordinal))
        )
        {
            return [.. target.Primary.Where(x => !sharedSet.Contains(x))];
        }

        if (target.Primary.Count > 0)
        {
            var combined = new HashSet<string>(target.Primary, StringComparer.Ordinal);
            combined.UnionWith(sharedSet);

            if (target.Uniques.Any(u => u.Count == combined.Count && combined.SetEquals(u)))
            {
                return [.. target.Primary.Where(x => !sharedSet.Contains(x))];
            }
        }

        return target.SingleMatchingUnique(oldSharedParts) is { } matching
            ? [.. matching.Where(x => !sharedSet.Contains(x))]
            : null;
    }
}

/// <summary>
/// Rewrites GoodbQL and GOML to line-ended items (090): inserts missing <c>;</c> between two items on one line,
/// replaces commas between items inside <c>{ … }</c> with <c>;</c> or deletes them at line ends, moves Rule 7
/// top-level annotations onto their declaration line, and removes trailing <c>;</c> at ends of lines and before
/// <c>}</c>. Runs over <see cref="SqlBlocks.Blanked"/> so <c>sql</c> block bodies and comments stay byte-for-byte.
/// </summary>
internal sealed class LineEndsRewriter
{
    private static readonly HashSet<string> RefusedEntityRules = new(StringComparer.Ordinal)
    {
        "primary",
        "unique",
        "check",
        "index",
        "policy",
    };

    private static readonly HashSet<string> BinaryContinuationWords = new(StringComparer.Ordinal)
    {
        "is",
        "in",
        "not",
        "like",
        "as",
    };

    private static readonly HashSet<string> MigrationCommandStarters = new(StringComparer.Ordinal)
    {
        "module",
        "create",
        "external",
        "adopt",
        "alter",
        "rename",
        "keep",
        "restore",
        "drop",
        "declare",
        "sql",
        "todo",
        "insert",
        "update",
        "delete",
        "without",
    };

    private static readonly HashSet<string> QueryClauseStarters = new(StringComparer.Ordinal)
    {
        "where",
        "join",
        "select",
        "skip",
        "take",
    };

    private readonly string _text;
    private readonly List<Token> _all;
    private readonly GoqlCode _code;
    private readonly bool _isWholeFile;
    private readonly bool _isMigration;
    private readonly bool _allowValueMember;
    private readonly bool _keepTrailingSemicolon;
    private readonly List<Edit> _edits = [];
    private readonly HashSet<int> _editedPositions = [];

    private LineEndsRewriter(
        string text,
        bool isWholeFile,
        bool isMigration,
        bool allowValueMember,
        bool keepTrailingSemicolon
    )
    {
        _text = text;
        _all = GoqlTokens.Of(text);
        _code = new GoqlCode(text);
        _isWholeFile = isWholeFile;
        _isMigration = isMigration;
        _allowValueMember = allowValueMember;
        _keepTrailingSemicolon = keepTrailingSemicolon;
    }

    public static List<Edit> Edits(
        string text,
        bool inline,
        List<Note> notes,
        bool isWholeFile = false,
        bool isMigration = false,
        bool allowValueMember = false,
        bool keepTrailingSemicolon = false
    )
    {
        _ = inline;
        _ = notes;

        var rewriter = new LineEndsRewriter(
            text,
            isWholeFile,
            isMigration,
            allowValueMember,
            keepTrailingSemicolon
        );

        if (!rewriter.HasIntactLexing())
        {
            return [];
        }

        rewriter.ScanTopLevel(0, rewriter._code.Count, inBlock: false);

        return rewriter._edits;
    }

    private bool HasIntactLexing()
    {
        foreach (var token in _all)
        {
            if (
                token.Kind == Lexeme.Comment
                && token.Value.StartsWith("/*", StringComparison.Ordinal)
                && (token.Value.Length < 4 || !token.Value.EndsWith("*/", StringComparison.Ordinal))
            )
            {
                return false;
            }

            if (
                token.Kind == Lexeme.Text
                && (token.End <= token.Start + 1 || _text[token.End - 1] != '"')
            )
            {
                return false;
            }
        }

        return true;
    }

    private void ScanTopLevel(int start, int end, bool inBlock)
    {
        var i = start;

        while (i < end)
        {
            if (_code.Is(i, ";"))
            {
                if (_isWholeFile || inBlock)
                {
                    RemoveToken(_code[i]);
                }

                i++;

                continue;
            }

            // Leading annotations before a declaration (e.g. `@table("t") entity E { ... }`).
            var annStart = i;
            var hasRefusedRule = false;
            var afterAnns = SkipAnnotations(i, end, ref hasRefusedRule);

            if (afterAnns > i)
            {
                if (afterAnns >= end)
                {
                    break;
                }

                if (StartsEntityLike(afterAnns, end))
                {
                    i = ScanEntityLike(afterAnns, end, hasRefusedRule, isMigration: _isMigration);

                    continue;
                }

                if (StartsMigrationEntityLike(afterAnns, end))
                {
                    i = ScanMigrationStatement(afterAnns, end);

                    continue;
                }

                // Unconverted leading annotation on a member or bodyless declaration — leave untouched.
                i = SkipToStatementBoundary(afterAnns, end);

                continue;
            }

            if (_code.Is(i, "without") && _code.Is(i + 1, "transaction"))
            {
                i = EndItem(i + 1, i + 2, end, isBlockItem: inBlock, isDeclaration: true);

                continue;
            }

            if (_code.Is(i, "module") && _code.Word(i + 1) && !_code.Is(i + 2, ":"))
            {
                i = ScanBodylessDeclaration(i + 1, end, inBlock, beforeEquals: false);

                continue;
            }

            if (_code.Is(i, "scalar") && _code.Word(i + 1) && _code.Is(i + 2, "extending"))
            {
                i = ScanScalar(i, end, inBlock);

                continue;
            }

            if (_code.Is(i, "session") && _code.Word(i + 1) && _code.Is(i + 2, ":"))
            {
                i = ScanSession(i + 1, end, inBlock);

                continue;
            }

            if (_code.Is(i, "alias") && _code.Word(i + 1) && _code.Is(i + 2, "="))
            {
                i = ScanAlias(i, end, inBlock);

                continue;
            }

            if (_code.Is(i, "function") && _code.Word(i + 1) && _code.Is(i + 2, "("))
            {
                i = ScanFunction(i, end, inBlock);

                continue;
            }

            if (StartsExtension(i, end))
            {
                i = ScanBodylessDeclaration(i + 3, end, inBlock, beforeEquals: false);

                continue;
            }

            if (StartsEntityLike(i, end))
            {
                i = ScanEntityLike(i, end, hasRefusedRule: false, isMigration: _isMigration);

                continue;
            }

            if (_code.Is(i, "group") && _code.Word(i + 1) && _code.Is(i + 2, "{"))
            {
                var close = ClosingBrace(i + 2, end);

                if (close < 0)
                {
                    break;
                }

                ScanTopLevel(i + 3, close, inBlock: true);
                i = ConsumeOptionalTopLevelSemicolon(close + 1, end);

                continue;
            }

            if (StartsUnit(i, end))
            {
                i = ScanUnit(i, end);

                continue;
            }

            if (StartsMigrationStatement(i, end))
            {
                i = ScanMigrationStatement(i, end);

                continue;
            }

            if ((_isWholeFile || _allowValueMember) && StartsStandaloneMember(i, end))
            {
                i = ScanMember(i, end, isBlockItem: false, isMigration: _isMigration);

                continue;
            }

            if (
                _code.Is(i, "from")
                && _code.Word(i + 1)
                && _code.Is(i + 2, "in")
                && _code.Word(i + 3)
            )
            {
                ScanQueryBody(i, end);

                break;
            }

            if (
                _code.Is(i, "let")
                && _code.Word(i + 1)
                && _code.Is(i + 2, "=")
                && !_code.Is(i + 3, ">")
            )
            {
                ScanQueryBody(i, end);

                break;
            }

            // Unknown or non-GoodbQL token (e.g., plain text in C# string): stop scanning if uncertain, else advance.
            if (!_isWholeFile && !inBlock)
            {
                break;
            }

            i++;
        }
    }

    private int ScanScalar(int start, int end, bool inBlock)
    {
        var cursor = start + 3; // after 'extending'

        if (cursor >= end || !_code.Word(cursor))
        {
            return SkipToStatementBoundary(start + 1, end);
        }

        cursor = SkipTypeName(cursor, end);

        if (cursor < end && _code.Is(cursor, "("))
        {
            var close = ClosingParen(cursor, end);

            if (close < 0)
            {
                return end;
            }

            cursor = close + 1;
        }

        // Old 028 refused scalar with '{ … }': leave untouched.
        if (cursor < end && _code.Is(cursor, "{"))
        {
            var close = ClosingBrace(cursor, end);

            return close < 0 ? end : close + 1;
        }

        return ScanBodylessDeclaration(cursor - 1, end, inBlock, beforeEquals: false);
    }

    private int ScanSession(int nameIndex, int end, bool inBlock)
    {
        var cursor = nameIndex + 2; // after 'name:'

        if (cursor >= end || !_code.Word(cursor))
        {
            return SkipToStatementBoundary(nameIndex, end);
        }

        cursor = SkipTypeExpression(cursor, end);

        if (cursor < end && _code.Is(cursor, "?"))
        {
            cursor++;
        }

        return ScanBodylessDeclaration(cursor - 1, end, inBlock, beforeEquals: false);
    }

    private int ScanAlias(int start, int end, bool inBlock)
    {
        var cursor = start + 3; // after 'alias Name ='

        if (cursor >= end || !_code.Word(cursor))
        {
            return SkipToStatementBoundary(start + 1, end);
        }

        cursor = SkipTypeExpression(cursor, end);

        return ScanBodylessDeclaration(cursor - 1, end, inBlock, beforeEquals: false);
    }

    private int ScanFunction(int start, int end, bool inBlock)
    {
        var openParen = start + 2;
        var closeParen = ClosingParen(openParen, end);

        if (closeParen < 0 || closeParen + 1 >= end || !_code.Is(closeParen + 1, ":"))
        {
            return SkipToStatementBoundary(start + 1, end);
        }

        var cursor = SkipTypeExpression(closeParen + 2, end);

        if (cursor < end && _code.Is(cursor, "?"))
        {
            cursor++;
        }

        // Rule 7 on function result annotations before '='.
        var (lastBeforeEquals, next) = PullRule7Annotations(cursor - 1, end, beforeEquals: true);
        cursor = next;

        if (cursor >= end || !_code.Is(cursor, "="))
        {
            return SkipToStatementBoundary(Math.Max(cursor, lastBeforeEquals + 1), end);
        }

        cursor++; // '='

        // Read comma-separated targets: [db::]"name", ...
        while (cursor < end)
        {
            if (_code.Word(cursor) && _code.Is(cursor + 1, "::"))
            {
                cursor += 2;
            }

            if (cursor < end && _code[cursor].Kind == Lexeme.Text)
            {
                cursor++;
            }
            else
            {
                break;
            }

            if (cursor < end && _code.Is(cursor, ","))
            {
                cursor++;

                continue;
            }

            break;
        }

        return EndItem(cursor - 1, cursor, end, isBlockItem: inBlock, isDeclaration: true);
    }

    private int ScanBodylessDeclaration(int lastToken, int end, bool inBlock, bool beforeEquals)
    {
        var (last, next) = PullRule7Annotations(lastToken, end, beforeEquals);

        return EndItem(last, next, end, isBlockItem: inBlock, isDeclaration: true);
    }

    // Consumes same-line annotations and pulls cross-line Rule-7 annotations that end in ';' (or '=') onto the
    // declaration's line.
    private (int LastToken, int NextIndex) PullRule7Annotations(
        int lastToken,
        int end,
        bool beforeEquals
    )
    {
        var cursor = lastToken + 1;
        var last = lastToken;

        // First consume any annotations already starting on the same line.
        while (
            cursor < end
            && _code.Is(cursor, "@")
            && !HasLineBreakBetween(_code[last], _code[cursor])
        )
        {
            var next = SkipOneAnnotation(cursor, end);

            if (next <= cursor)
            {
                break;
            }

            last = next - 1;
            cursor = next;
        }

        // Check whether cross-line annotations belong to this declaration (followed by ';' or '=').
        if (
            cursor < end
            && _code.Is(cursor, "@")
            && HasLineBreakBetween(_code[last], _code[cursor])
        )
        {
            var probe = cursor;
            var groupStarts = new List<int>();

            while (probe < end && _code.Is(probe, "@"))
            {
                groupStarts.Add(probe);
                var after = SkipOneAnnotation(probe, end);

                if (after <= probe)
                {
                    break;
                }

                probe = after;
            }

            var endsAsOwn =
                probe < end && (beforeEquals ? _code.Is(probe, "=") : _code.Is(probe, ";"));

            if (endsAsOwn && groupStarts.Count > 0)
            {
                var prev = last;

                foreach (var atIndex in groupStarts)
                {
                    if (
                        HasLineBreakBetween(_code[prev], _code[atIndex])
                        && !HasCommentBetween(_code[prev], _code[atIndex])
                    )
                    {
                        ReplaceSpan(_code[prev].End, _code[atIndex].Start, " ");
                    }

                    prev = SkipOneAnnotation(atIndex, end) - 1;
                }

                last = prev;
                cursor = probe;
            }
        }

        return (last, cursor);
    }

    private int ScanEntityLike(int start, int end, bool hasRefusedRule, bool isMigration)
    {
        var cursor = start;

        if (
            _code.Is(cursor, "abstract")
            || _code.Is(cursor, "external")
            || _code.Is(cursor, "adopt")
        )
        {
            cursor++;
        }

        if (
            cursor >= end
            || !_code[cursor].Is("entity")
                && !_code[cursor].Is("trait")
                && !_code[cursor].Is("record")
        )
        {
            return start + 1;
        }

        cursor++; // entity/trait/record
        cursor = SkipTypeName(cursor, end);

        // Old 028 'db(...)' left behind: leave untouched.
        if (cursor < end && _code.Is(cursor, "db") && _code.Is(cursor + 1, "("))
        {
            var open = FindBraceOnHeader(cursor, end);

            if (open >= 0)
            {
                var closeOld = ClosingBrace(open, end);

                return closeOld < 0 ? end : closeOld + 1;
            }

            return SkipToStatementBoundary(cursor, end);
        }

        if (cursor < end && _code.Is(cursor, "extending"))
        {
            cursor++;

            while (cursor < end && _code.Word(cursor))
            {
                cursor = SkipTypeName(cursor, end);

                if (cursor < end && _code.Is(cursor, ","))
                {
                    cursor++;

                    continue;
                }

                break;
            }
        }

        if (cursor >= end || !_code.Is(cursor, "{"))
        {
            return cursor;
        }

        var close = ClosingBrace(cursor, end);

        if (close < 0)
        {
            return end;
        }

        if (!hasRefusedRule)
        {
            ScanEntityBody(cursor, close, isMigration);
        }

        return isMigration
            ? EndItem(close, close + 1, end, isBlockItem: false, isDeclaration: true)
            : ConsumeOptionalTopLevelSemicolon(close + 1, end);
    }

    private void ScanEntityBody(int openBrace, int closeBrace, bool isMigration)
    {
        var i = openBrace + 1;

        while (i < closeBrace)
        {
            if (_code.Is(i, ";"))
            {
                RemoveToken(_code[i]);
                i++;

                continue;
            }

            if (_code.Is(i, ","))
            {
                RemoveToken(_code[i]);
                i++;

                continue;
            }

            if (_code.Is(i, "rules") && _code.Is(i + 1, "{"))
            {
                var closeRules = ClosingBrace(i + 1, closeBrace);

                if (closeRules < 0)
                {
                    return;
                }

                ScanRulesBlock(i + 1, closeRules);
                i = ConsumeOptionalTopLevelSemicolon(closeRules + 1, closeBrace);

                continue;
            }

            // Old 028 'constraint ...;' / 'annotation ...;' or leading '@...' left behind: skip safely.
            if (
                _code.Is(i, "@")
                || (
                    (_code.Is(i, "constraint") || _code.Is(i, "annotation"))
                    && !_code.Is(i + 1, ":")
                )
            )
            {
                i = SkipToStatementBoundary(i, closeBrace);

                continue;
            }

            if (_code.Word(i) && _code.Is(i + 1, ":"))
            {
                i = ScanMember(i, closeBrace, isBlockItem: true, isMigration);

                continue;
            }

            i++;
        }
    }

    private void ScanRulesBlock(int openBrace, int closeBrace)
    {
        var i = openBrace + 1;

        while (i < closeBrace)
        {
            if (_code.Is(i, ";") || _code.Is(i, ","))
            {
                RemoveToken(_code[i]);
                i++;

                continue;
            }

            // Unconverted '@rule(...)' inside rules block: skip safely without touching.
            if (_code.Is(i, "@"))
            {
                i = SkipToStatementBoundary(i, closeBrace);

                continue;
            }

            if (!_code.Word(i))
            {
                i++;

                continue;
            }

            var cursor = i + 1;

            if (cursor + 1 < closeBrace && _code.Is(cursor, "::") && _code.Word(cursor + 1))
            {
                cursor += 2;
            }

            if (cursor < closeBrace && _code.Is(cursor, "("))
            {
                var close = ClosingParen(cursor, closeBrace);

                if (close < 0)
                {
                    return;
                }

                cursor = close + 1;
            }

            i = EndItem(cursor - 1, cursor, closeBrace, isBlockItem: true);
        }
    }

    private int ScanMember(int nameIndex, int end, bool isBlockItem, bool isMigration)
    {
        var cursor = nameIndex + 2; // after 'name:'

        if (cursor >= end || !_code.Word(cursor))
        {
            return SkipToStatementBoundary(nameIndex + 1, end);
        }

        // Check for inline record inside a collection type (048): `List<record { ... }>`.
        cursor = SkipTypeExpressionScanningInlineRecords(cursor, end, isMigration);

        if (cursor < end && _code.Is(cursor, "("))
        {
            var close = ClosingParen(cursor, end);

            if (close < 0)
            {
                return end;
            }

            cursor = close + 1;
        }

        if (cursor < end && _code.Is(cursor, "?"))
        {
            cursor++;
        }

        // Future-proof for #59 relations: `by (...)`.
        if (cursor + 1 < end && _code.Is(cursor, "by") && _code.Is(cursor + 1, "("))
        {
            var close = ClosingParen(cursor + 1, end);

            if (close < 0)
            {
                return end;
            }

            cursor = close + 1;

            if (cursor < end && _code.Is(cursor, "?"))
            {
                cursor++;
            }
        }

        // Old 028 member block `{ constraint ...; }`: leave untouched.
        if (cursor < end && _code.Is(cursor, "{"))
        {
            var close = ClosingBrace(cursor, end);

            return close < 0 ? end : close + 1;
        }

        // Member annotations continue across lines (Rule 5).
        while (cursor < end && _code.Is(cursor, "@"))
        {
            var next = SkipOneAnnotation(cursor, end);

            if (next <= cursor)
            {
                break;
            }

            cursor = next;
        }

        // Optional migration fill: `= literal | now() | todo`.
        if (cursor < end && _code.Is(cursor, "="))
        {
            cursor = Math.Min(_code.EndOfFill(cursor + 1), end);
        }

        return EndItem(cursor - 1, cursor, end, isBlockItem, isMember: true, isDeclaration: true);
    }

    private int ScanUnit(int start, int end)
    {
        var cursor = start;

        if (_code.Is(cursor, "stream"))
        {
            cursor++;
        }

        var isQuery = _code.Is(cursor, "query");
        cursor++; // query | mutation

        if (cursor >= end || !_code.Word(cursor))
        {
            return start + 1;
        }

        cursor++; // unit name

        if (cursor < end && _code.Is(cursor, "("))
        {
            var closeParen = ClosingParen(cursor, end);

            if (closeParen < 0)
            {
                return end;
            }

            cursor = closeParen + 1;
        }

        if (cursor >= end || !_code.Is(cursor, "{"))
        {
            return cursor;
        }

        var closeBrace = ClosingBrace(cursor, end);

        if (closeBrace < 0)
        {
            return end;
        }

        if (isQuery)
        {
            ScanQueryBody(cursor + 1, closeBrace);
        }
        else
        {
            ScanMutationBody(cursor + 1, closeBrace, isMigration: false);
        }

        return ConsumeOptionalTopLevelSemicolon(closeBrace + 1, end);
    }

    private void ScanQueryBody(int start, int end)
    {
        var i = start;

        while (i < end)
        {
            if (_code.Is(i, ";"))
            {
                var next = i + 1;

                if (next >= end || HasLineBreakBetween(_code[i], _code[next]))
                {
                    RemoveToken(_code[i]);
                }

                i++;

                continue;
            }

            if (_code.Is(i, "from") && _code.Word(i + 1) && _code.Is(i + 2, "in"))
            {
                i = SkipSourcePath(i + 3, end);

                continue;
            }

            if (_code.Is(i, "let") && _code.Word(i + 1) && _code.Is(i + 2, "="))
            {
                var exprEnd = ScanQueryExpression(i + 3, end, stopAtNewLine: true);

                // Any other clause follows a 'let' on the same line as it is.
                i =
                    exprEnd >= end
                    || (_isWholeFile && _code.Is(exprEnd, ";"))
                    || (_code.Is(exprEnd, "let") && StartsQueryClause(exprEnd, end))
                        ? EndItem(exprEnd - 1, exprEnd, end, isBlockItem: false)
                        : exprEnd;

                continue;
            }

            if (_code.Is(i, "where"))
            {
                i = ScanQueryExpression(i + 1, end);

                if (i < end && _code.Is(i, "when"))
                {
                    i = SkipWhenClause(i, end);
                }

                continue;
            }

            if ((_code.Is(i, "left") && _code.Is(i + 1, "join")) || _code.Is(i, "join"))
            {
                var cursor = _code.Is(i, "left") ? i + 2 : i + 1;
                cursor += 2; // alias 'in'
                cursor = SkipTypeName(cursor, end);

                if (cursor < end && _code.Is(cursor, "on"))
                {
                    cursor = ScanQueryExpression(cursor + 1, end);
                }

                i = cursor;

                continue;
            }

            if (_code.Is(i, "order") && _code.Is(i + 1, "by"))
            {
                i = ScanOrderByTerms(i + 2, end);

                continue;
            }

            if (_code.Is(i, "skip") || _code.Is(i, "take"))
            {
                i = i + 2 <= end ? i + 2 : end;

                if (i < end && _code.Is(i, "when"))
                {
                    i = SkipWhenClause(i, end);
                }

                continue;
            }

            if (StartsRowLock(i, end))
            {
                i = SkipRowLock(i, end);

                continue;
            }

            if (_code.Is(i, "select"))
            {
                i = ScanSelectClause(i, end);

                continue;
            }

            i++;
        }
    }

    private int ScanSelectClause(int start, int end)
    {
        var cursor = start + 1;

        if (cursor < end && _code.Is(cursor, "distinct"))
        {
            cursor++;
        }

        if (cursor >= end)
        {
            return end;
        }

        if (_code.Is(cursor, "{"))
        {
            var close = ClosingBrace(cursor, end);

            if (close < 0)
            {
                return end;
            }

            ScanShapeBlock(cursor, close);
            cursor = close + 1;
        }
        else if (_code.Word(cursor) && cursor + 1 < end && _code.Is(cursor + 1, "{"))
        {
            var close = ClosingBrace(cursor + 1, end);

            if (close < 0)
            {
                return end;
            }

            ScanShapeBlock(cursor + 1, close);
            cursor = close + 1;
        }
        else
        {
            cursor = ScanQueryExpression(cursor, end);
        }

        if (cursor + 1 < end && _code.Is(cursor, "into") && _code.Word(cursor + 1))
        {
            cursor = SkipQualifiedName(cursor + 1, end);
        }

        if (cursor < end && _code.Is(cursor, ";"))
        {
            var next = cursor + 1;

            if (next >= end || HasLineBreakBetween(_code[cursor], _code[next]))
            {
                RemoveToken(_code[cursor]);
            }

            cursor++;
        }

        return cursor;
    }

    private void ScanShapeBlock(int openBrace, int closeBrace)
    {
        var i = openBrace + 1;

        while (i < closeBrace)
        {
            if (_code.Is(i, ";") || _code.Is(i, ","))
            {
                RemoveToken(_code[i]);
                i++;

                continue;
            }

            if (!_code.Word(i))
            {
                i++;

                continue;
            }

            int afterField;

            // Named computed field: `name = expr [ { ... } [into Type] ]`.
            if (i + 1 < closeBrace && _code.Is(i + 1, "=") && !_code.Is(i + 2, ">"))
            {
                var cursor = ScanShapeValueExpression(i + 2, closeBrace);

                if (cursor < closeBrace && _code.Is(cursor, "{"))
                {
                    var nestedClose = ClosingBrace(cursor, closeBrace);

                    if (nestedClose < 0)
                    {
                        return;
                    }

                    ScanShapeBlock(cursor, nestedClose);
                    cursor = nestedClose + 1;

                    if (
                        cursor + 1 < closeBrace
                        && _code.Is(cursor, "into")
                        && _code.Word(cursor + 1)
                        && !HasLineBreakBetween(_code[cursor], _code[cursor + 1])
                    )
                    {
                        cursor = SkipQualifiedName(cursor + 1, closeBrace);
                    }
                }

                afterField = cursor;
            }
            // Nested shape or element member: `name: { ... } [into Type]` or `name: path`.
            else if (i + 1 < closeBrace && _code.Is(i + 1, ":"))
            {
                var cursor = i + 2;

                if (cursor < closeBrace && _code.Is(cursor, "{"))
                {
                    var nestedClose = ClosingBrace(cursor, closeBrace);

                    if (nestedClose < 0)
                    {
                        return;
                    }

                    ScanShapeBlock(cursor, nestedClose);
                    cursor = nestedClose + 1;

                    if (
                        cursor + 1 < closeBrace
                        && _code.Is(cursor, "into")
                        && _code.Word(cursor + 1)
                        && !HasLineBreakBetween(_code[cursor], _code[cursor + 1])
                    )
                    {
                        cursor = SkipQualifiedName(cursor + 1, closeBrace);
                    }
                }
                else
                {
                    cursor = SkipQualifiedName(cursor, closeBrace);

                    if (
                        cursor + 1 < closeBrace
                        && _code.Is(cursor, "into")
                        && _code.Word(cursor + 1)
                        && !HasLineBreakBetween(_code[cursor], _code[cursor + 1])
                    )
                    {
                        cursor = SkipQualifiedName(cursor + 1, closeBrace);
                    }
                }

                afterField = cursor;
            }
            // Bare field or member path: `id` or `u.id` or `u.buyer.name`.
            else
            {
                afterField = SkipSourcePath(i, closeBrace);
            }

            if (afterField <= i)
            {
                i++;

                continue;
            }

            i = EndItem(
                afterField - 1,
                afterField,
                closeBrace,
                isBlockItem: true,
                isShapeField: true
            );
        }
    }

    private void ScanMutationBody(int start, int end, bool isMigration)
    {
        var i = start;

        while (i < end)
        {
            if (_code.Is(i, ";"))
            {
                // It may part two commands of one line that are not read here, as the call of a function (110).
                if (_code.Is(i - 1, ";") || CanRemoveTrailingSemicolon(_code[i], i + 1, end))
                {
                    RemoveToken(_code[i]);
                }

                i++;

                continue;
            }

            if (_code.Is(i, "with") && _code.Word(i + 1) && _code.Is(i + 2, "="))
            {
                i = ScanWithStatement(i, end);

                continue;
            }

            if (StartsAtomicBlock(i, end))
            {
                i = ScanAtomicBlock(i, end, needsEnd: true);

                continue;
            }

            if (_code.Is(i, "insert") || _code.Is(i, "update") || _code.Is(i, "delete"))
            {
                i = ScanCommand(i, end, isMigration);

                continue;
            }

            i++;
        }
    }

    private int ScanWithStatement(int start, int end)
    {
        var cursor = start + 3; // after 'with name ='

        if (StartsAtomicBlock(cursor, end))
        {
            var afterBlock = ScanAtomicBlock(cursor, end, needsEnd: false);

            return EndItem(afterBlock - 1, afterBlock, end, isBlockItem: false);
        }

        if (cursor < end && _code.Is(cursor, "("))
        {
            var close = ClosingParen(cursor, end);

            if (close < 0)
            {
                return end;
            }

            ScanMutationBody(cursor + 1, close, isMigration: false);

            return EndItem(close, close + 1, end, isBlockItem: false);
        }

        return start + 1;
    }

    private int ScanAtomicBlock(int start, int end, bool needsEnd)
    {
        var cursor = start + 1; // after 'atomic'

        if (cursor < end && _code.Is(cursor, "("))
        {
            var closeParen = ClosingParen(cursor, end);

            if (closeParen < 0)
            {
                return end;
            }

            cursor = closeParen + 1;
        }

        if (cursor >= end || !_code.Is(cursor, "{"))
        {
            return cursor;
        }

        var close = ClosingBrace(cursor, end);

        if (close < 0)
        {
            return end;
        }

        ScanMutationBody(cursor + 1, close, isMigration: false);

        return needsEnd ? EndItem(close, close + 1, end, isBlockItem: false) : close + 1;
    }

    private int ScanCommand(int start, int end, bool isMigration)
    {
        var kind = _code[start].Value;
        var cursor = start + 1;
        cursor = SkipTypeName(cursor, end);

        if (cursor < end && _code.Word(cursor))
        {
            cursor++; // alias
        }

        if (kind == "insert")
        {
            if (cursor + 3 < end && _code.Is(cursor, "from") && _code.Is(cursor + 2, "in"))
            {
                cursor += 4;
            }

            if (cursor + 1 < end && _code.Is(cursor, "matched") && _code.Is(cursor + 1, "by"))
            {
                cursor = ScanMatchedBy(cursor + 2, end);
            }

            if (cursor < end && _code.Is(cursor, "{"))
            {
                var close = ClosingBrace(cursor, end);

                if (close < 0)
                {
                    return end;
                }

                ScanAssignmentBlock(cursor, close);
                cursor = close + 1;
            }

            if (cursor < end && _code.Is(cursor, "else"))
            {
                cursor = ScanInsertElse(cursor, end);
            }
        }
        else if (kind == "update")
        {
            if (cursor + 1 < end && _code.Is(cursor, "matched") && _code.Is(cursor + 1, "by"))
            {
                cursor = ScanUpdateMatchedBy(cursor + 2, end);

                if (cursor < end && _code.Is(cursor, "{"))
                {
                    var close = ClosingBrace(cursor, end);

                    if (close < 0)
                    {
                        return end;
                    }

                    ScanAssignmentBlock(cursor, close);
                    cursor = close + 1;
                }

                if (cursor + 1 < end && _code.Is(cursor, "else") && _code.Is(cursor + 1, "insert"))
                {
                    cursor = ScanElseInsert(cursor + 2, end);
                }
            }
            else
            {
                while (cursor < end && _code.Is(cursor, "where"))
                {
                    cursor = ScanCommandClauseExpression(cursor + 1, end);

                    if (cursor < end && _code.Is(cursor, "when"))
                    {
                        cursor = SkipWhenClause(cursor, end);
                    }
                }

                if (cursor + 1 < end && _code.Is(cursor, "order") && _code.Is(cursor + 1, "by"))
                {
                    cursor = ScanOrderByTerms(cursor + 2, end);
                }

                if (cursor < end && _code.Is(cursor, "take"))
                {
                    cursor = cursor + 2 <= end ? cursor + 2 : end;
                }

                if (cursor + 1 < end && _code.Is(cursor, "skip") && _code.Is(cursor + 1, "locked"))
                {
                    cursor += 2;
                }

                if (cursor < end && _code.Is(cursor, "set"))
                {
                    cursor++;
                }

                if (cursor < end && _code.Is(cursor, "{"))
                {
                    var close = ClosingBrace(cursor, end);

                    if (close < 0)
                    {
                        return end;
                    }

                    ScanAssignmentBlock(cursor, close);
                    cursor = close + 1;
                }
            }
        }
        else if (kind == "delete")
        {
            while (cursor < end && _code.Is(cursor, "where"))
            {
                cursor = ScanCommandClauseExpression(cursor + 1, end);

                if (cursor < end && _code.Is(cursor, "when"))
                {
                    cursor = SkipWhenClause(cursor, end);
                }
            }
        }

        if (!isMigration && cursor < end && _code.Is(cursor, "returning"))
        {
            cursor++;

            if (cursor < end && _code.Is(cursor, "{"))
            {
                var close = ClosingBrace(cursor, end);

                if (close < 0)
                {
                    return end;
                }

                ScanShapeBlock(cursor, close);
                cursor = close + 1;
            }
            else if (cursor < end && _code.Word(cursor))
            {
                cursor = SkipQualifiedName(cursor, end);
            }

            if (cursor + 1 < end && _code.Is(cursor, "order") && _code.Is(cursor + 1, "by"))
            {
                cursor = ScanOrderByTerms(cursor + 2, end);
            }
        }

        return EndItem(cursor - 1, cursor, end, isBlockItem: false, isCommand: true);
    }

    private int ScanMatchedBy(int start, int end)
    {
        var cursor = start;

        while (cursor < end)
        {
            cursor = SkipQualifiedName(cursor, end);

            if (cursor < end && _code.Is(cursor, ","))
            {
                cursor++;

                continue;
            }

            break;
        }

        if (cursor < end && _code.Is(cursor, "where"))
        {
            cursor = ScanCommandClauseExpression(cursor + 1, end);
        }

        return cursor;
    }

    private int ScanUpdateMatchedBy(int start, int end)
    {
        var cursor = start;

        while (cursor < end && !_code.Is(cursor, "{") && !_code.Is(cursor, "where"))
        {
            if (_code.Is(cursor, "("))
            {
                var close = ClosingParen(cursor, end);

                if (close < 0)
                {
                    return end;
                }

                ScanBalancedExpression(cursor + 1, close);
                cursor = close + 1;

                continue;
            }

            cursor++;
        }

        if (cursor < end && _code.Is(cursor, "where"))
        {
            cursor = ScanCommandClauseExpression(cursor + 1, end);
        }

        return cursor;
    }

    private int ScanInsertElse(int start, int end)
    {
        var cursor = start + 1; // after 'else'

        if (cursor >= end)
        {
            return end;
        }

        if (_code.Is(cursor, "keep") || _code.Is(cursor, "discard"))
        {
            return cursor + 1;
        }

        if (!_code.Is(cursor, "update"))
        {
            return cursor;
        }

        cursor++; // 'update'

        if (cursor < end && _code.Is(cursor, "same"))
        {
            cursor++;

            if (cursor < end && _code.Is(cursor, "except"))
            {
                cursor = SkipCommaSeparatedPaths(cursor + 1, end);
            }
        }

        if (cursor < end && _code.Is(cursor, "if"))
        {
            cursor = ScanCommandClauseExpression(cursor + 1, end);
        }

        if (cursor < end && _code.Is(cursor, "{"))
        {
            var close = ClosingBrace(cursor, end);

            if (close < 0)
            {
                return end;
            }

            ScanAssignmentBlock(cursor, close);
            cursor = close + 1;
        }

        if (
            cursor + 1 < end
            && _code.Is(cursor, "else")
            && (_code.Is(cursor + 1, "keep") || _code.Is(cursor + 1, "discard"))
        )
        {
            cursor += 2;
        }

        return cursor;
    }

    private int ScanElseInsert(int start, int end)
    {
        var cursor = start;

        if (cursor < end && _code.Is(cursor, "same"))
        {
            cursor++;

            if (cursor < end && _code.Is(cursor, "except"))
            {
                cursor = SkipCommaSeparatedPaths(cursor + 1, end);
            }
        }

        if (cursor < end && _code.Is(cursor, "{"))
        {
            var close = ClosingBrace(cursor, end);

            if (close < 0)
            {
                return end;
            }

            ScanAssignmentBlock(cursor, close);
            cursor = close + 1;
        }

        return cursor;
    }

    private void ScanAssignmentBlock(int openBrace, int closeBrace)
    {
        var i = openBrace + 1;

        while (i < closeBrace)
        {
            if (_code.Is(i, ";") || _code.Is(i, ","))
            {
                RemoveToken(_code[i]);
                i++;

                continue;
            }

            var cursor = i;

            if (_code.Is(cursor, "overwrite") && cursor + 1 < closeBrace && _code.Word(cursor + 1))
            {
                var afterTarget = SkipAssignmentTarget(cursor + 1, closeBrace);

                if (AssignmentOperatorLength(afterTarget, closeBrace) > 0)
                {
                    cursor++;
                }
            }

            var opAt = SkipAssignmentTarget(cursor, closeBrace);
            var opLen = AssignmentOperatorLength(opAt, closeBrace);

            if (opLen == 0)
            {
                i++;

                continue;
            }

            var rhsStart = opAt + opLen;
            var rhsEnd = ScanAssignmentValue(rhsStart, closeBrace);

            if (rhsEnd <= rhsStart)
            {
                i = rhsStart;

                continue;
            }

            i = EndItem(rhsEnd - 1, rhsEnd, closeBrace, isBlockItem: true);
        }
    }

    private int ScanAssignmentValue(int start, int end)
    {
        var cursor = start;
        var parenDepth = 0;
        var bracketDepth = 0;
        var braceDepth = 0;
        var ternaryDepth = 0;

        while (cursor < end)
        {
            var token = _code[cursor];

            if (parenDepth == 0 && bracketDepth == 0 && braceDepth == 0)
            {
                if (token.Is(",") || token.Is(";"))
                {
                    return cursor;
                }

                if (
                    cursor > start
                    && ternaryDepth == 0
                    && !IsPendingExpressionToken(cursor - 1)
                    && StartsAssignment(cursor, end)
                )
                {
                    return cursor;
                }

                if (
                    token.Is("?")
                    && !(cursor > 0 && _code.Is(cursor - 1, "?"))
                    && !(_code.Is(cursor + 1, "?") || _code.Is(cursor + 1, "."))
                )
                {
                    ternaryDepth++;
                }
                else if (token.Is(":") && ternaryDepth > 0)
                {
                    ternaryDepth--;
                }
            }

            if (token.Is("("))
            {
                if (
                    cursor + 3 < end
                    && _code.Is(cursor + 1, "from")
                    && _code.Word(cursor + 2)
                    && _code.Is(cursor + 3, "in")
                )
                {
                    var close = ClosingParen(cursor, end);

                    if (close >= 0)
                    {
                        ScanQueryBody(cursor + 1, close);
                        cursor = close + 1;

                        continue;
                    }
                }

                parenDepth++;
            }
            else if (token.Is(")") && parenDepth > 0)
            {
                parenDepth--;
            }
            else if (token.Is("["))
            {
                bracketDepth++;
            }
            else if (token.Is("]") && bracketDepth > 0)
            {
                bracketDepth--;
            }
            else if (token.Is("{"))
            {
                braceDepth++;
            }
            else if (token.Is("}") && braceDepth > 0)
            {
                braceDepth--;
            }

            cursor++;
        }

        return cursor;
    }

    private int ScanMigrationStatement(int start, int end)
    {
        var word = _code[start].Value;

        if (word is "create" or "external" or "adopt")
        {
            var cursor = start + 1;
            var ignored = false;
            cursor = SkipAnnotations(cursor, end, ref ignored);

            if (StartsExtension(cursor, end))
            {
                return ScanBodylessDeclaration(
                    cursor + 3,
                    end,
                    inBlock: false,
                    beforeEquals: false
                );
            }

            if (_code.Is(cursor, "module") && _code.Word(cursor + 1))
            {
                return ScanBodylessDeclaration(
                    cursor + 1,
                    end,
                    inBlock: false,
                    beforeEquals: false
                );
            }

            if (_code.Is(cursor, "entity"))
            {
                return ScanEntityLike(cursor, end, hasRefusedRule: false, isMigration: true);
            }

            if (_code.Is(cursor, "session") && _code.Word(cursor + 1) && _code.Is(cursor + 2, ":"))
            {
                return ScanSession(cursor + 1, end, inBlock: false);
            }

            if (_code.Is(cursor, "function") && _code.Word(cursor + 1) && _code.Is(cursor + 2, "("))
            {
                return ScanFunction(cursor, end, inBlock: false);
            }

            return SkipToStatementBoundary(start + 1, end);
        }

        if (word == "alter")
        {
            var cursor = start + 1;
            var ignored = false;
            cursor = SkipAnnotations(cursor, end, ref ignored);

            if (StartsExtension(cursor, end))
            {
                return ScanBodylessDeclaration(
                    cursor + 3,
                    end,
                    inBlock: false,
                    beforeEquals: false
                );
            }

            if (_code.Is(cursor, "module") && _code.Word(cursor + 1))
            {
                var (last, next) = PullRule7Annotations(cursor + 1, end, beforeEquals: false);

                if (next < end && _code.Is(next, "{"))
                {
                    var close = ClosingBrace(next, end);

                    if (close < 0)
                    {
                        return end;
                    }

                    ScanAlterModuleBody(next, close);

                    return EndItem(close, close + 1, end, isBlockItem: false, isDeclaration: true);
                }

                return EndItem(last, next, end, isBlockItem: false, isDeclaration: true);
            }

            if (_code.Is(cursor, "entity"))
            {
                var afterName = SkipTypeName(cursor + 1, end);

                if (afterName < end && _code.Is(afterName, "{"))
                {
                    var close = ClosingBrace(afterName, end);

                    if (close < 0)
                    {
                        return end;
                    }

                    ScanAlterEntityBody(afterName, close);

                    return EndItem(close, close + 1, end, isBlockItem: false, isDeclaration: true);
                }

                return EndItem(
                    afterName - 1,
                    afterName,
                    end,
                    isBlockItem: false,
                    isDeclaration: true
                );
            }

            if (_code.Is(cursor, "session") && _code.Word(cursor + 1) && _code.Is(cursor + 2, ":"))
            {
                return ScanSession(cursor + 1, end, inBlock: false);
            }

            if (_code.Is(cursor, "function") && _code.Word(cursor + 1) && _code.Is(cursor + 2, "("))
            {
                return ScanFunction(cursor, end, inBlock: false);
            }

            return SkipToStatementBoundary(start + 1, end);
        }

        if (word == "rename")
        {
            var cursor = start + 1;

            if (_code.Is(cursor, "module") || _code.Is(cursor, "entity"))
            {
                cursor = SkipTypeName(cursor + 1, end);

                if (cursor < end && _code.Is(cursor, "to"))
                {
                    cursor = SkipTypeName(cursor + 1, end);

                    return EndItem(
                        cursor - 1,
                        cursor,
                        end,
                        isBlockItem: false,
                        isDeclaration: true
                    );
                }
            }

            return SkipToStatementBoundary(start + 1, end);
        }

        if (word is "keep" or "restore" or "drop")
        {
            var cursor = start + 1;

            if (StartsExtension(cursor, end))
            {
                return EndItem(
                    cursor + 3,
                    cursor + 4,
                    end,
                    isBlockItem: false,
                    isDeclaration: true
                );
            }

            if (
                _code.Is(cursor, "module")
                || _code.Is(cursor, "entity")
                || _code.Is(cursor, "session")
                || _code.Is(cursor, "function")
            )
            {
                var afterName = SkipTypeName(cursor + 1, end);

                return EndItem(
                    afterName - 1,
                    afterName,
                    end,
                    isBlockItem: false,
                    isDeclaration: true
                );
            }

            return SkipToStatementBoundary(start + 1, end);
        }

        if (word == "declare" && _code.Is(start + 1, "{"))
        {
            var closeDeclare = ClosingBrace(start + 1, end);

            if (closeDeclare < 0)
            {
                return end;
            }

            ScanTopLevel(start + 2, closeDeclare, inBlock: true);
            var run = closeDeclare + 1;

            if (run + 1 < end && _code.Is(run, "run") && _code.Is(run + 1, "{"))
            {
                var closeRun = ClosingBrace(run + 1, end);

                if (closeRun < 0)
                {
                    return end;
                }

                ScanTopLevel(run + 2, closeRun, inBlock: true);

                return EndItem(
                    closeRun,
                    closeRun + 1,
                    end,
                    isBlockItem: false,
                    isDeclaration: true
                );
            }

            return closeDeclare + 1;
        }

        if (StartsSqlBlock(start, end, out var sqlBrace))
        {
            var closeSql = ClosingBrace(sqlBrace, end);

            if (closeSql < 0)
            {
                return end;
            }

            return EndItem(closeSql, closeSql + 1, end, isBlockItem: false, isDeclaration: true);
        }

        if (word == "todo")
        {
            return EndItem(start, start + 1, end, isBlockItem: false, isDeclaration: true);
        }

        if (word is "insert" or "update" or "delete")
        {
            return ScanCommand(start, end, isMigration: _isMigration);
        }

        return start + 1;
    }

    private void ScanAlterModuleBody(int openBrace, int closeBrace)
    {
        var i = openBrace + 1;

        while (i < closeBrace)
        {
            if (_code.Is(i, ";") || _code.Is(i, ","))
            {
                RemoveToken(_code[i]);
                i++;

                continue;
            }

            if (_code.Is(i, "remove") && _code.Is(i + 1, "@"))
            {
                var after = SkipOneAnnotation(i + 1, closeBrace);
                i = EndItem(after - 1, after, closeBrace, isBlockItem: true);

                continue;
            }

            i++;
        }
    }

    private void ScanAlterEntityBody(int openBrace, int closeBrace)
    {
        var i = openBrace + 1;

        while (i < closeBrace)
        {
            if (_code.Is(i, ";") || _code.Is(i, ","))
            {
                RemoveToken(_code[i]);
                i++;

                continue;
            }

            var word = _code[i].Value;

            if (word is "add" or "adopt")
            {
                var cursor = i + 1;

                if (cursor >= closeBrace)
                {
                    break;
                }

                // Unconverted `@rule` in alter entity: leave untouched.
                if (_code.Is(cursor, "@"))
                {
                    i = SkipToStatementBoundary(cursor, closeBrace);

                    continue;
                }

                // Member: `add name: Type ...`.
                if (_code.Word(cursor) && cursor + 1 < closeBrace && _code.Is(cursor + 1, ":"))
                {
                    i = ScanMember(cursor, closeBrace, isBlockItem: true, isMigration: true);

                    continue;
                }

                // Rule: `add [db::]name(...)`.
                var afterRule = SkipRuleCall(cursor, closeBrace);
                i = EndItem(afterRule - 1, afterRule, closeBrace, isBlockItem: true);

                continue;
            }

            if (word is "alter" or "restore")
            {
                var cursor = i + 1;

                if (cursor + 1 < closeBrace && _code.Word(cursor) && _code.Is(cursor + 1, ":"))
                {
                    i = ScanMember(cursor, closeBrace, isBlockItem: true, isMigration: true);

                    continue;
                }

                i = SkipToStatementBoundary(cursor, closeBrace);

                continue;
            }

            if (
                word == "rename"
                && i + 3 < closeBrace
                && _code.Word(i + 1)
                && _code.Is(i + 2, "to")
                && _code.Word(i + 3)
            )
            {
                i = EndItem(i + 3, i + 4, closeBrace, isBlockItem: true);

                continue;
            }

            if ((word is "keep" or "drop") && i + 1 < closeBrace && _code.Word(i + 1))
            {
                i = EndItem(i + 1, i + 2, closeBrace, isBlockItem: true);

                continue;
            }

            if (word == "remove")
            {
                var cursor = i + 1;

                if (
                    cursor + 1 < closeBrace
                    && _code.Is(cursor, "constraint")
                    && _code[cursor + 1].Kind == Lexeme.Text
                )
                {
                    i = EndItem(cursor + 1, cursor + 2, closeBrace, isBlockItem: true);

                    continue;
                }

                if (cursor < closeBrace && _code.Is(cursor, "@"))
                {
                    var afterAnn = SkipOneAnnotation(cursor, closeBrace);
                    i = EndItem(afterAnn - 1, afterAnn, closeBrace, isBlockItem: true);

                    continue;
                }

                var afterRule = SkipRuleCall(cursor, closeBrace);
                i = EndItem(afterRule - 1, afterRule, closeBrace, isBlockItem: true);

                continue;
            }

            i++;
        }
    }

    private int EndItem(
        int lastTokenIndex,
        int nextIndex,
        int limit,
        bool isBlockItem,
        bool isShapeField = false,
        bool isMember = false,
        bool isCommand = false,
        bool isDeclaration = false
    )
    {
        if (lastTokenIndex < 0 || lastTokenIndex >= _code.Count)
        {
            return nextIndex;
        }

        var lastToken = _code[lastTokenIndex];

        if (nextIndex < limit && _code.Is(nextIndex, ";"))
        {
            var semi = _code[nextIndex];
            var after = nextIndex + 1;

            if (CanRemoveTrailingSemicolon(semi, after, limit))
            {
                RemoveToken(semi);
            }

            return after;
        }

        if (isBlockItem && nextIndex < limit && _code.Is(nextIndex, ","))
        {
            var comma = _code[nextIndex];
            var after = nextIndex + 1;

            if (after >= limit || HasLineBreakBetween(comma, _code[after]))
            {
                RemoveToken(comma);
            }
            else
            {
                ReplaceToken(comma, ";");
            }

            return after;
        }

        if (nextIndex >= limit || HasLineBreakBetween(lastToken, _code[nextIndex]))
        {
            return nextIndex;
        }

        // Outside braces a text may be no GoodbQL at all, a message of C# say: what follows the name of a module there
        // need not be an item.
        if (
            isDeclaration
            && !isBlockItem
            && !BeginsItem(nextIndex, limit)
            && !(isMember && _code.StartsMember(nextIndex))
        )
        {
            return nextIndex;
        }

        // Another item starts on the same line without ';'.
        if (
            ShouldInsertSemicolonBetween(
                lastTokenIndex,
                nextIndex,
                limit,
                isShapeField,
                isMember,
                isCommand
            )
        )
        {
            InsertAfter(lastToken, ";");
        }

        return nextIndex;
    }

    // Whether a declaration, an annotation or a statement of a migration begins there.
    private bool BeginsItem(int index, int limit)
    {
        var named = index + 1 < limit && _code.Word(index + 1);
        var kind = _code[index].Value;
        var header = kind is "abstract" or "external" ? index + 1 : index;

        if (
            header + 1 < limit
            && (
                _code.Is(header, "entity")
                || _code.Is(header, "trait")
                || _code.Is(header, "record")
            )
            && _code.Word(header + 1)
        )
        {
            var after = _code.EndOfTypeExpression(header + 1);

            return after < limit && (_code.Is(after, "{") || _code.Is(after, "extending"));
        }

        return kind switch
            {
                "@" or "module" => named,
                "scalar" => named && _code.Is(index + 2, "extending"),
                "session" => named && _code.Is(index + 2, ":"),
                "alias" => named && _code.Is(index + 2, "="),
                "function" => named && _code.Is(index + 2, "("),
                "group" => named && _code.Is(index + 2, "{"),
                "create" or "adopt" when _code.Is(index + 1, "external") => true,
                "external" => _code.Is(index + 1, "@") || _code.Is(index + 1, "entity"),
                "without" => _code.Is(index + 1, "transaction"),
                _ => false,
            }
            || StartsExtension(index, limit)
            || StartsUnit(index, limit)
            || StartsMigrationStatement(index, limit);
    }

    private bool CanRemoveTrailingSemicolon(Token semi, int after, int limit)
    {
        if (after < limit)
        {
            return HasLineBreakBetween(semi, _code[after]);
        }

        if (limit < _code.Count)
        {
            return true;
        }

        return !_keepTrailingSemicolon || HasTrailingLineBreakAfter(semi);
    }

    private bool HasTrailingLineBreakAfter(Token token)
    {
        for (var p = token.End; p < _text.Length; p++)
        {
            if (_text[p] is '\n' or '\r')
            {
                return true;
            }
        }

        return false;
    }

    private bool ShouldInsertSemicolonBetween(
        int lastTokenIndex,
        int nextIndex,
        int limit,
        bool isShapeField,
        bool isMember,
        bool isCommand
    )
    {
        if (IsHole(_code[lastTokenIndex]) || IsHole(_code[nextIndex]))
        {
            return false;
        }

        if (isCommand)
        {
            return StartsNextCommandOrMigration(nextIndex, limit);
        }

        var next = _code[nextIndex];

        if (next.Kind == Lexeme.Word)
        {
            if (isShapeField && next.Is("into"))
            {
                return false;
            }

            if (
                isMember
                && next.Is("by")
                && !(nextIndex + 1 < limit && _code.Is(nextIndex + 1, ":"))
            )
            {
                return false;
            }

            return true;
        }

        return next.Is("@") && nextIndex + 1 < limit && _code.Word(nextIndex + 1);
    }

    private bool StartsNextCommandOrMigration(int index, int limit)
    {
        if (index >= limit)
        {
            return false;
        }

        if (
            _code.Is(index, "with")
            && index + 2 < limit
            && _code.Word(index + 1)
            && _code.Is(index + 2, "=")
        )
        {
            return true;
        }

        if (StartsAtomicBlock(index, limit))
        {
            return true;
        }

        if (_code.Is(index, "module") && index + 1 < limit && _code.Word(index + 1))
        {
            return true;
        }

        return StartsMigrationStatement(index, limit);
    }

    private static bool IsHole(Token token) =>
        token.Value.Length > 0 && token.Value[0] is >= '\uE000' and <= '\uF8FF';

    private int ConsumeOptionalTopLevelSemicolon(int index, int limit)
    {
        if (index < limit && _code.Is(index, ";"))
        {
            var semi = _code[index];
            var after = index + 1;

            if (CanRemoveTrailingSemicolon(semi, after, limit))
            {
                RemoveToken(semi);
            }

            return after;
        }

        return index;
    }

    private int ScanQueryExpression(int start, int end, bool stopAtNewLine = false)
    {
        var cursor = start;
        var parenDepth = 0;
        var bracketDepth = 0;
        var braceDepth = 0;

        while (cursor < end)
        {
            var token = _code[cursor];

            if (parenDepth == 0 && bracketDepth == 0 && braceDepth == 0)
            {
                if (token.Is(";"))
                {
                    return cursor;
                }

                if (
                    cursor > start
                    && !IsPendingExpressionToken(cursor - 1)
                    && (
                        StartsQueryClause(cursor, end)
                        || (
                            stopAtNewLine
                            && HasLineBreakBetween(_code[cursor - 1], token)
                            && !ContinuesExpressionAt(cursor, end)
                        )
                    )
                )
                {
                    return cursor;
                }
            }

            if (token.Is("("))
            {
                if (
                    cursor + 3 < end
                    && _code.Is(cursor + 1, "from")
                    && _code.Word(cursor + 2)
                    && _code.Is(cursor + 3, "in")
                )
                {
                    var close = ClosingParen(cursor, end);

                    if (close >= 0)
                    {
                        ScanQueryBody(cursor + 1, close);
                        cursor = close + 1;

                        continue;
                    }
                }

                parenDepth++;
            }
            else if (token.Is(")") && parenDepth > 0)
            {
                parenDepth--;
            }
            else if (token.Is("["))
            {
                bracketDepth++;
            }
            else if (token.Is("]") && bracketDepth > 0)
            {
                bracketDepth--;
            }
            else if (token.Is("{"))
            {
                braceDepth++;
            }
            else if (token.Is("}") && braceDepth > 0)
            {
                braceDepth--;
            }

            cursor++;
        }

        return cursor;
    }

    private int ScanShapeValueExpression(int start, int end)
    {
        var cursor = start;
        var parenDepth = 0;
        var bracketDepth = 0;
        var braceDepth = 0;
        var ternaryDepth = 0;

        while (cursor < end)
        {
            var token = _code[cursor];

            if (parenDepth == 0 && bracketDepth == 0 && braceDepth == 0)
            {
                if (token.Is(",") || token.Is(";") || token.Is("{"))
                {
                    return cursor;
                }

                if (
                    cursor > start
                    && ternaryDepth == 0
                    && !IsPendingExpressionToken(cursor - 1)
                    && !ContinuesExpressionAt(cursor, end)
                )
                {
                    return cursor;
                }

                if (
                    token.Is("?")
                    && !(cursor > 0 && _code.Is(cursor - 1, "?"))
                    && !(_code.Is(cursor + 1, "?") || _code.Is(cursor + 1, "."))
                )
                {
                    ternaryDepth++;
                }
                else if (token.Is(":") && ternaryDepth > 0)
                {
                    ternaryDepth--;
                }
            }

            if (token.Is("("))
            {
                if (
                    cursor + 3 < end
                    && _code.Is(cursor + 1, "from")
                    && _code.Word(cursor + 2)
                    && _code.Is(cursor + 3, "in")
                )
                {
                    var close = ClosingParen(cursor, end);

                    if (close >= 0)
                    {
                        ScanQueryBody(cursor + 1, close);
                        cursor = close + 1;

                        continue;
                    }
                }

                parenDepth++;
            }
            else if (token.Is(")") && parenDepth > 0)
            {
                parenDepth--;
            }
            else if (token.Is("["))
            {
                bracketDepth++;
            }
            else if (token.Is("]") && bracketDepth > 0)
            {
                bracketDepth--;
            }
            else if (token.Is("{"))
            {
                braceDepth++;
            }
            else if (token.Is("}") && braceDepth > 0)
            {
                braceDepth--;
            }

            cursor++;
        }

        return cursor;
    }

    private int ScanCommandClauseExpression(int start, int end)
    {
        var cursor = start;
        var parenDepth = 0;
        var bracketDepth = 0;
        var braceDepth = 0;

        while (cursor < end)
        {
            var token = _code[cursor];

            if (parenDepth == 0 && bracketDepth == 0 && braceDepth == 0)
            {
                if (token.Is(";") || token.Is("{"))
                {
                    return cursor;
                }

                if (
                    cursor > start
                    && !IsPendingExpressionToken(cursor - 1)
                    && StartsCommandBoundary(cursor, end)
                )
                {
                    return cursor;
                }
            }

            if (token.Is("("))
            {
                if (
                    cursor + 3 < end
                    && _code.Is(cursor + 1, "from")
                    && _code.Word(cursor + 2)
                    && _code.Is(cursor + 3, "in")
                )
                {
                    var close = ClosingParen(cursor, end);

                    if (close >= 0)
                    {
                        ScanQueryBody(cursor + 1, close);
                        cursor = close + 1;

                        continue;
                    }
                }

                parenDepth++;
            }
            else if (token.Is(")") && parenDepth > 0)
            {
                parenDepth--;
            }
            else if (token.Is("["))
            {
                bracketDepth++;
            }
            else if (token.Is("]") && bracketDepth > 0)
            {
                bracketDepth--;
            }
            else if (token.Is("{"))
            {
                braceDepth++;
            }
            else if (token.Is("}") && braceDepth > 0)
            {
                braceDepth--;
            }

            cursor++;
        }

        return cursor;
    }

    private void ScanBalancedExpression(int start, int end)
    {
        for (var cursor = start; cursor < end; cursor++)
        {
            if (
                _code.Is(cursor, "(")
                && cursor + 3 < end
                && _code.Is(cursor + 1, "from")
                && _code.Word(cursor + 2)
                && _code.Is(cursor + 3, "in")
            )
            {
                var close = ClosingParen(cursor, end);

                if (close >= 0)
                {
                    ScanQueryBody(cursor + 1, close);
                    cursor = close;
                }
            }
        }
    }

    private int ScanOrderByTerms(int start, int end)
    {
        var cursor = start;

        while (cursor < end)
        {
            cursor = ScanOrderTermExpression(cursor, end);

            if (cursor < end && (_code.Is(cursor, "ascending") || _code.Is(cursor, "descending")))
            {
                cursor++;
            }

            if (cursor < end && _code.Is(cursor, ","))
            {
                cursor++;

                continue;
            }

            break;
        }

        return cursor;
    }

    private int ScanOrderTermExpression(int start, int end)
    {
        var cursor = start;
        var parenDepth = 0;
        var bracketDepth = 0;

        while (cursor < end)
        {
            var token = _code[cursor];

            if (parenDepth == 0 && bracketDepth == 0)
            {
                if (token.Is(",") || token.Is(";") || token.Is("{"))
                {
                    return cursor;
                }

                if (
                    cursor > start
                    && !IsPendingExpressionToken(cursor - 1)
                    && (
                        token.Is("ascending")
                        || token.Is("descending")
                        || StartsQueryClause(cursor, end)
                        || StartsCommandBoundary(cursor, end)
                    )
                )
                {
                    return cursor;
                }
            }

            if (token.Is("("))
            {
                parenDepth++;
            }
            else if (token.Is(")") && parenDepth > 0)
            {
                parenDepth--;
            }
            else if (token.Is("["))
            {
                bracketDepth++;
            }
            else if (token.Is("]") && bracketDepth > 0)
            {
                bracketDepth--;
            }

            cursor++;
        }

        return cursor;
    }

    private bool StartsAssignment(int index, int limit)
    {
        var cursor = index;

        if (_code.Is(cursor, "overwrite") && cursor + 1 < limit && _code.Word(cursor + 1))
        {
            cursor++;
        }

        if (cursor >= limit || !_code.Word(cursor))
        {
            return false;
        }

        var opAt = SkipAssignmentTarget(cursor, limit);

        return AssignmentOperatorLength(opAt, limit) > 0;
    }

    private int SkipAssignmentTarget(int index, int limit)
    {
        if (index >= limit || !_code.Word(index))
        {
            return index;
        }

        var cursor = index + 1;

        while (cursor + 1 < limit && _code.Is(cursor, ".") && _code.Word(cursor + 1))
        {
            cursor += 2;
        }

        if (cursor < limit && _code.Is(cursor, "["))
        {
            var close = ClosingBracket(cursor, limit);

            if (close < 0)
            {
                return limit;
            }

            cursor = close + 1;
        }

        return cursor;
    }

    private int AssignmentOperatorLength(int index, int limit)
    {
        if (index >= limit)
        {
            return 0;
        }

        if (_code.Is(index, "=") && (index + 1 >= limit || !_code.Is(index + 1, ">")))
        {
            return 1;
        }

        if (
            (_code.Is(index, "+") || _code.Is(index, "-"))
            && index + 1 < limit
            && _code.Is(index + 1, "=")
        )
        {
            return 2;
        }

        if (
            _code.Is(index, "?")
            && index + 2 < limit
            && _code.Is(index + 1, "?")
            && _code.Is(index + 2, "=")
        )
        {
            return 3;
        }

        return 0;
    }

    private bool IsPendingExpressionToken(int index)
    {
        var token = _code[index];

        if (token.Kind == Lexeme.Word)
        {
            return BinaryContinuationWords.Contains(token.Value);
        }

        if (token.Kind != Lexeme.Punctuation)
        {
            return false;
        }

        return token.Value
            is "+"
                or "-"
                or "*"
                or "/"
                or "%"
                or "&"
                or "|"
                or "=="
                or "!="
                or "<="
                or ">="
                or "<"
                or ">"
                or "&&"
                or "||"
                or "="
                or "?"
                or ":"
                or "."
                or "!"
                or "~"
                or "::";
    }

    // What follows `in zone` on its line (093): a text, or a name that opens no clause and is given no value. A list may
    // be called `zone` too.
    private bool IsTimeZone(int index, int limit) =>
        index >= 2
        && _code.Is(index - 1, "zone")
        && _code.Is(index - 2, "in")
        && !HasLineBreakBetween(_code[index - 1], _code[index])
        && (
            _code[index].Kind == Lexeme.Text
            || (
                _code[index].Kind == Lexeme.Word
                && !StartsQueryClause(index, limit)
                && !(index + 1 < limit && (_code.Is(index + 1, "=") || _code.Is(index + 1, ":")))
            )
        );

    private bool ContinuesExpressionAt(int index, int limit)
    {
        var token = _code[index];

        if (IsTimeZone(index, limit))
        {
            return true;
        }

        if (token.Kind == Lexeme.Punctuation)
        {
            return token.Value
                is "+"
                    or "-"
                    or "*"
                    or "/"
                    or "%"
                    or "&"
                    or "|"
                    or "=="
                    or "!="
                    or "<="
                    or ">="
                    or "<"
                    or ">"
                    or "&&"
                    or "||"
                    or "?"
                    or "."
                    or "("
                    or "["
                    or "::";
        }

        if (token.Kind == Lexeme.Word)
        {
            if (token.Value == "is")
            {
                return index + 1 < limit
                    && (
                        _code.Is(index + 1, "null")
                        || (_code.Is(index + 1, "not") && _code.Is(index + 2, "null"))
                    );
            }

            if (token.Value == "not")
            {
                return index + 1 < limit
                    && (_code.Is(index + 1, "in") || _code.Is(index + 1, "like"));
            }

            if (token.Value is "in" or "like" or "as")
            {
                // On a new line, `in` / `like` / `as` may be a field named after the keyword if followed by EOL or `:`/`=`.
                if (
                    index > 0
                    && HasLineBreakBetween(_code[index - 1], token)
                    && (
                        index + 1 >= limit
                        || HasLineBreakBetween(token, _code[index + 1])
                        || _code.Is(index + 1, ":")
                        || _code.Is(index + 1, "=")
                        || _code.Is(index + 1, ";")
                        || _code.Is(index + 1, ",")
                    )
                )
                {
                    return false;
                }

                return true;
            }
        }

        return false;
    }

    private bool StartsQueryClause(int index, int limit)
    {
        var token = _code[index];

        if (token.Kind != Lexeme.Word)
        {
            return false;
        }

        if (QueryClauseStarters.Contains(token.Value))
        {
            return true;
        }

        if (
            token.Value == "let"
            && index + 2 < limit
            && _code.Word(index + 1)
            && _code.Is(index + 2, "=")
            && !(index + 3 < limit && _code.Is(index + 3, ">"))
        )
        {
            return true;
        }

        if (token.Value == "left" && index + 1 < limit && _code.Is(index + 1, "join"))
        {
            return true;
        }

        if (token.Value == "order" && index + 1 < limit && _code.Is(index + 1, "by"))
        {
            return true;
        }

        if (StartsRowLock(index, limit))
        {
            return true;
        }

        if (token.Value == "when" || token.Value == "into")
        {
            return true;
        }

        return false;
    }

    private bool StartsCommandBoundary(int index, int limit)
    {
        var token = _code[index];

        if (token.Kind != Lexeme.Word)
        {
            return false;
        }

        if (
            token.Value
            is "where"
                or "when"
                or "set"
                or "returning"
                or "else"
                or "insert"
                or "update"
                or "delete"
                or "with"
                or "take"
        )
        {
            return true;
        }

        if (StartsAtomicBlock(index, limit))
        {
            return true;
        }

        if (token.Value == "order" && index + 1 < limit && _code.Is(index + 1, "by"))
        {
            return true;
        }

        if (token.Value == "skip" && index + 1 < limit && _code.Is(index + 1, "locked"))
        {
            return true;
        }

        if (
            MigrationCommandStarters.Contains(token.Value) && StartsMigrationStatement(index, limit)
        )
        {
            return true;
        }

        return false;
    }

    private bool StartsRowLock(int index, int limit) =>
        EndOfRowLock(index) is { } end && end <= limit;

    private int SkipRowLock(int start, int limit) => Math.Min(EndOfRowLock(start) ?? limit, limit);

    // Of the form of before too, which is written anew once everything else is (121).
    private int? EndOfRowLock(int start) =>
        RowLock.At(_code, start)?.End ?? OldRowLock.At(_code, start)?.End;

    private int SkipWhenClause(int start, int limit)
    {
        var cursor = start + 1;

        while (cursor < limit && _code.Word(cursor))
        {
            cursor++;

            if (cursor < limit && _code.Is(cursor, "&&"))
            {
                cursor++;

                continue;
            }

            break;
        }

        return cursor;
    }

    private int SkipCommaSeparatedPaths(int start, int limit)
    {
        var cursor = start;

        while (cursor < limit && _code.Word(cursor))
        {
            cursor = SkipQualifiedName(cursor, limit);

            if (cursor < limit && _code.Is(cursor, ","))
            {
                cursor++;

                continue;
            }

            break;
        }

        return cursor;
    }

    private int SkipSourcePath(int start, int limit)
    {
        if (start >= limit || !_code.Word(start))
        {
            return start;
        }

        var cursor = start + 1;

        while (cursor < limit)
        {
            if (_code.Is(cursor, ".") && cursor + 1 < limit && _code.Word(cursor + 1))
            {
                cursor += 2;

                continue;
            }

            if (
                _code.Is(cursor, "?")
                && cursor + 2 < limit
                && _code.Is(cursor + 1, ".")
                && _code.Word(cursor + 2)
            )
            {
                cursor += 3;

                continue;
            }

            break;
        }

        return cursor;
    }

    private int SkipQualifiedName(int start, int limit)
    {
        if (start >= limit || !_code.Word(start))
        {
            return start;
        }

        var cursor = start + 1;

        while (cursor + 1 < limit && _code.Is(cursor, ".") && _code.Word(cursor + 1))
        {
            cursor += 2;
        }

        return cursor;
    }

    private int SkipTypeName(int start, int limit)
    {
        if (start >= limit || !_code.Word(start))
        {
            return start;
        }

        return start + 2 < limit && _code.Is(start + 1, ".") && _code.Word(start + 2)
            ? start + 3
            : start + 1;
    }

    private int SkipTypeExpression(int start, int limit) =>
        SkipTypeExpressionScanningInlineRecords(start, limit, isMigration: false);

    private int SkipTypeExpressionScanningInlineRecords(int start, int limit, bool isMigration)
    {
        if (start >= limit || !_code.Word(start))
        {
            return start;
        }

        if (_code.Is(start, "record") && start + 1 < limit && _code.Is(start + 1, "{"))
        {
            var close = ClosingBrace(start + 1, limit);

            if (close < 0)
            {
                return limit;
            }

            ScanEntityBody(start + 1, close, isMigration);

            return close + 1;
        }

        var cursor = SkipTypeName(start, limit);

        if (cursor < limit && _code.Is(cursor, "<"))
        {
            cursor++;

            while (cursor < limit && !_code.Is(cursor, ">"))
            {
                var beforeArg = cursor;
                cursor = SkipTypeExpressionScanningInlineRecords(cursor, limit, isMigration);

                if (cursor == beforeArg && !_code.Is(cursor, ","))
                {
                    if (_code.Is(cursor, "|") || _code.Is(cursor, "~"))
                    {
                        cursor++;
                    }
                    else
                    {
                        break;
                    }
                }

                if (cursor < limit && _code.Is(cursor, "?"))
                {
                    cursor++;
                }

                if (cursor < limit && _code.Is(cursor, ","))
                {
                    cursor++;
                }
                else
                {
                    break;
                }
            }

            if (cursor < limit && _code.Is(cursor, ">"))
            {
                cursor++;
            }
        }

        if (cursor < limit && _code.Is(cursor, "("))
        {
            var close = ClosingParen(cursor, limit);

            if (close >= 0)
            {
                cursor = close + 1;
            }
        }

        return cursor;
    }

    private int SkipRuleCall(int start, int limit)
    {
        var cursor = start;

        if (cursor < limit && _code.Word(cursor))
        {
            cursor++;

            if (cursor + 1 < limit && _code.Is(cursor, "::") && _code.Word(cursor + 1))
            {
                cursor += 2;
            }
        }

        if (cursor < limit && _code.Is(cursor, "("))
        {
            var close = ClosingParen(cursor, limit);

            if (close >= 0)
            {
                cursor = close + 1;
            }
        }

        return cursor;
    }

    private int SkipAnnotations(int start, int limit, ref bool hasRefusedRule)
    {
        var cursor = start;

        while (cursor < limit && _code.Is(cursor, "@"))
        {
            var nameIdx = cursor + 1;

            if (
                nameIdx + 2 < limit
                && _code.Word(nameIdx)
                && _code.Is(nameIdx + 1, "::")
                && _code.Word(nameIdx + 2)
            )
            {
                nameIdx += 2;
            }

            if (
                nameIdx < limit
                && _code.Word(nameIdx)
                && RefusedEntityRules.Contains(_code[nameIdx].Value)
            )
            {
                hasRefusedRule = true;
            }

            var next = SkipOneAnnotation(cursor, limit);

            if (next <= cursor)
            {
                break;
            }

            cursor = next;
        }

        return cursor;
    }

    private int SkipOneAnnotation(int atIndex, int limit)
    {
        if (atIndex >= limit || !_code.Is(atIndex, "@"))
        {
            return atIndex;
        }

        var cursor = atIndex + 1;

        if (cursor < limit && _code.Word(cursor))
        {
            cursor++;

            if (cursor + 1 < limit && _code.Is(cursor, "::") && _code.Word(cursor + 1))
            {
                cursor += 2;
            }
        }

        if (cursor < limit && _code.Is(cursor, "("))
        {
            var close = ClosingParen(cursor, limit);

            if (close < 0)
            {
                return limit;
            }

            cursor = close + 1;
        }

        return cursor;
    }

    private bool StartsExtension(int index, int limit) =>
        index + 3 < limit
        && _code.Word(index)
        && _code.Is(index + 1, "::")
        && _code.Is(index + 2, "extension")
        && (_code.Word(index + 3) || _code[index + 3].Kind == Lexeme.Text);

    private bool StartsEntityLike(int index, int limit)
    {
        if (index >= limit)
        {
            return false;
        }

        if (
            (_code.Is(index, "abstract") || _code.Is(index, "external"))
            && _code.Is(index + 1, "entity")
        )
        {
            return index + 2 < limit && _code.Word(index + 2);
        }

        return (_code.Is(index, "entity") || _code.Is(index, "trait") || _code.Is(index, "record"))
            && index + 1 < limit
            && _code.Word(index + 1);
    }

    private bool StartsMigrationEntityLike(int index, int limit) =>
        (_code.Is(index, "create") || _code.Is(index, "adopt") || _code.Is(index, "alter"))
        && index + 1 < limit;

    private bool StartsUnit(int index, int limit)
    {
        if (
            _code.Is(index, "stream")
            && _code.Is(index + 1, "query")
            && index + 2 < limit
            && _code.Word(index + 2)
        )
        {
            return true;
        }

        return (_code.Is(index, "query") || _code.Is(index, "mutation"))
            && index + 2 < limit
            && _code.Word(index + 1)
            && (_code.Is(index + 2, "(") || _code.Is(index + 2, "{"));
    }

    private bool StartsAtomicBlock(int index, int limit) =>
        _code.Is(index, "atomic")
        && index + 1 < limit
        && (_code.Is(index + 1, "{") || _code.Is(index + 1, "("));

    private bool StartsSqlBlock(int index, int limit, out int braceIndex)
    {
        if (_code.Is(index, "sql") && index + 1 < limit && _code.Is(index + 1, "{"))
        {
            braceIndex = index + 1;

            return true;
        }

        if (
            index + 3 < limit
            && _code.Word(index)
            && _code.Is(index + 1, "::")
            && _code.Is(index + 2, "sql")
            && _code.Is(index + 3, "{")
        )
        {
            braceIndex = index + 3;

            return true;
        }

        braceIndex = -1;

        return false;
    }

    private bool StartsMigrationStatement(int index, int limit)
    {
        if (index >= limit || !_code.Word(index))
        {
            return false;
        }

        if (StartsSqlBlock(index, limit, out _))
        {
            return true;
        }

        var word = _code[index].Value;

        return word switch
        {
            "create" or "alter" or "adopt" => index + 1 < limit
                && (
                    _code.Is(index + 1, "module")
                    || _code.Is(index + 1, "entity")
                    || _code.Is(index + 1, "session")
                    || _code.Is(index + 1, "function")
                    || _code.Is(index + 1, "@")
                    || StartsExtension(index + 1, limit)
                ),
            "rename" => index + 2 < limit
                && (_code.Is(index + 1, "module") || _code.Is(index + 1, "entity")),
            "keep" or "restore" or "drop" => index + 1 < limit
                && (
                    _code.Is(index + 1, "module")
                    || _code.Is(index + 1, "entity")
                    || _code.Is(index + 1, "session")
                    || _code.Is(index + 1, "function")
                    || StartsExtension(index + 1, limit)
                ),
            "declare" => index + 1 < limit && _code.Is(index + 1, "{"),
            "todo" => _isMigration || _isWholeFile,
            "insert" or "update" or "delete" => StartsDataStatement(index, limit),
            _ => false,
        };
    }

    // Distinguishes GoodbQL/GOML data statements ('insert User u { … }', 'update User u …', 'delete User u …')
    // from SQL ('insert into …', 'update t set col = …', 'delete from …') inside C# strings and Markdown.
    private bool StartsDataStatement(int index, int limit)
    {
        var kind = _code[index].Value;

        if (
            index + 2 >= limit
            || !_code.Word(index + 1)
            || (kind == "insert" && _code.Is(index + 1, "into"))
            || (kind == "delete" && _code.Is(index + 1, "from"))
        )
        {
            return false;
        }

        var afterTarget = SkipTypeName(index + 1, limit);

        if (afterTarget >= limit || !_code.Word(afterTarget))
        {
            return false;
        }

        var afterAlias = afterTarget + 1;

        if (kind == "insert")
        {
            return afterAlias < limit
                && (
                    _code.Is(afterAlias, "{")
                    || _code.Is(afterAlias, "from")
                    || _code.Is(afterAlias, "matched")
                );
        }

        if (kind == "update")
        {
            return afterAlias < limit
                && (
                    (_code.Is(afterAlias, "set") && _code.Is(afterAlias + 1, "{"))
                    || _code.Is(afterAlias, "matched")
                    || _code.Is(afterAlias, "where")
                    || _code.Is(afterAlias, "order")
                    || _code.Is(afterAlias, "take")
                    || _code.Is(afterAlias, "skip")
                );
        }

        // delete Entity alias [where …] [returning …]
        var targetName = _code[afterTarget - 1].Value;

        if (!char.IsUpper(targetName[0]))
        {
            return false;
        }

        return afterAlias >= limit
            || _code.Is(afterAlias, ";")
            || _code.Is(afterAlias, "where")
            || _code.Is(afterAlias, "returning")
            || HasLineBreakBetween(_code[afterTarget], _code[afterAlias]);
    }

    private bool StartsStandaloneMember(int index, int limit) =>
        index + 2 < limit
        && _code.Word(index)
        && _code.Is(index + 1, ":")
        && _code.Word(index + 2)
        && (
            EntityKeyCatalogReader.NonReferenceTypes.Contains(_code[index + 2].Value)
            || (_isWholeFile && char.IsUpper(_code[index + 2].Value[0]))
        );

    private int FindBraceOnHeader(int start, int limit)
    {
        var parenDepth = 0;

        for (var i = start; i < limit; i++)
        {
            if (_code.Is(i, "("))
            {
                parenDepth++;
            }
            else if (_code.Is(i, ")") && parenDepth > 0)
            {
                parenDepth--;
            }
            else if (parenDepth == 0 && _code.Is(i, "{"))
            {
                return i;
            }
            else if (parenDepth == 0 && _code.Is(i, ";"))
            {
                return -1;
            }
        }

        return -1;
    }

    private int SkipToStatementBoundary(int start, int limit)
    {
        var braceDepth = 0;
        var parenDepth = 0;

        for (var i = start; i < limit; i++)
        {
            if (_code.Is(i, "{"))
            {
                braceDepth++;
            }
            else if (_code.Is(i, "}"))
            {
                if (braceDepth == 0)
                {
                    return i;
                }

                braceDepth--;

                if (braceDepth == 0 && parenDepth == 0)
                {
                    return i + 1;
                }
            }
            else if (_code.Is(i, "("))
            {
                parenDepth++;
            }
            else if (_code.Is(i, ")") && parenDepth > 0)
            {
                parenDepth--;
            }
            else if (braceDepth == 0 && parenDepth == 0 && _code.Is(i, ";"))
            {
                return i + 1;
            }
            else if (
                braceDepth == 0
                && parenDepth == 0
                && i > start
                && HasLineBreakBetween(_code[i - 1], _code[i])
            )
            {
                return i;
            }
        }

        return limit;
    }

    private int ClosingParen(int open, int limit)
    {
        var depth = 0;

        for (var i = open; i < limit; i++)
        {
            if (_code.Is(i, "("))
            {
                depth++;
            }
            else if (_code.Is(i, ")"))
            {
                if (--depth == 0)
                {
                    return i;
                }
            }
        }

        return -1;
    }

    private int ClosingBracket(int open, int limit)
    {
        var depth = 0;

        for (var i = open; i < limit; i++)
        {
            if (_code.Is(i, "["))
            {
                depth++;
            }
            else if (_code.Is(i, "]"))
            {
                if (--depth == 0)
                {
                    return i;
                }
            }
        }

        return -1;
    }

    private int ClosingBrace(int open, int limit)
    {
        var depth = 0;

        for (var i = open; i < limit; i++)
        {
            if (_code.Is(i, "{"))
            {
                depth++;
            }
            else if (_code.Is(i, "}"))
            {
                if (--depth == 0)
                {
                    return i;
                }
            }
        }

        return -1;
    }

    private bool HasLineBreakBetween(Token first, Token second)
    {
        for (var i = first.End; i < second.Start; i++)
        {
            if (GoqlTokens.IsLineEnd(_text[i]))
            {
                return true;
            }
        }

        return false;
    }

    private bool HasCommentBetween(Token first, Token second) =>
        _all.Any(x => x.Kind == Lexeme.Comment && x.Start >= first.End && x.End <= second.Start);

    private void RemoveToken(Token token)
    {
        if (_editedPositions.Add(token.Start))
        {
            _edits.Add(new Edit(token.Start, token.End, string.Empty));
        }
    }

    private void ReplaceToken(Token token, string replacement)
    {
        if (_editedPositions.Add(token.Start))
        {
            _edits.Add(new Edit(token.Start, token.End, replacement));
        }
    }

    private void ReplaceSpan(int start, int end, string replacement)
    {
        if (_editedPositions.Add(start))
        {
            _edits.Add(new Edit(start, end, replacement));
        }
    }

    private void InsertAfter(Token token, string text)
    {
        if (_editedPositions.Add(token.End))
        {
            _edits.Add(new Edit(token.End, token.End, text));
        }
    }
}

internal static class GoqlFile
{
    public static string Convert(
        string text,
        List<Note> notes,
        bool rewritesLengths = true,
        NamingMode naming = NamingMode.SnakeCase,
        bool isMigration = false,
        EntityKeyCatalog? external = null
    )
    {
        var notesBefore = notes.Count;
        NoteUnclosedComment(text, notes);

        var converted = ConvertWithoutAggregates(
            text,
            notes,
            rewritesLengths,
            naming,
            isMigration,
            external
        );

        var aggregated = AggregateRewriter.Convert(converted, notes, isWholeFile: true);

        return ApplyLineEnds(aggregated, notes, notesBefore, isWholeFile: true, isMigration);
    }

    public static string ConvertUncertain(string text, List<Note> notes)
    {
        var notesBefore = notes.Count;
        var converted = ConvertWithoutAggregates(text, notes);

        var aggregated = AggregateRewriter.Convert(
            converted,
            notes,
            isWholeFile: false,
            requireQueryContext: true
        );

        return ApplyLineEnds(
            aggregated,
            notes,
            notesBefore,
            isWholeFile: false,
            isMigration: false
        );
    }

    public static string ConvertExplicitStreams(string text, List<Note> notes) =>
        Edit.Apply(
            text,
            ExplicitStreamsRewriter.Edits(text, inline: false, notes, isWholeFile: true)
        );

    public static string ConvertExplicitStreamsBlock(string text, List<Note> notes) =>
        Edit.Apply(
            text,
            ExplicitStreamsRewriter.Edits(text, inline: false, notes, isWholeFile: false)
        );

    public static string ConvertExplicitStreamsFragment(string text, List<Note> notes) =>
        Edit.Apply(
            text,
            ExplicitStreamsRewriter.Edits(text, inline: true, notes, isWholeFile: false)
        );

    // A piece of a line, such as the code of a table: what opens a comment there, a glob say, need not close it.
    public static string ConvertFragment(string text, List<Note> notes)
    {
        var notesBefore = notes.Count;
        var aggregated = AggregateRewriter.Convert(
            ConvertWithoutAggregates(text, notes),
            notes,
            isWholeFile: false
        );

        return ApplyLineEnds(
            aggregated,
            notes,
            notesBefore,
            isWholeFile: false,
            isMigration: false,
            allowValueMember: true
        );
    }

    private static string ApplyLineEnds(
        string text,
        List<Note> notes,
        int notesBefore,
        bool isWholeFile,
        bool isMigration,
        bool allowValueMember = false
    ) =>
        notes.Count > notesBefore
            ? text
            : Edit.Apply(
                text,
                LineEndsRewriter.Edits(
                    SqlBlocks.Blanked(text),
                    inline: false,
                    notes,
                    isWholeFile,
                    isMigration,
                    allowValueMember
                )
            );

    private static string ConvertWithoutAggregates(
        string text,
        List<Note> notes,
        bool rewritesLengths = true,
        NamingMode naming = NamingMode.SnakeCase,
        bool isMigration = false,
        EntityKeyCatalog? external = null
    )
    {
        var headed = Edit.Apply(text, SqlBlocks.Edits(text, inline: false, notes));

        var rewritten = Edit.Apply(
            headed,
            GoqlDocument.Edits(SqlBlocks.Blanked(headed), inline: false, notes)
        );

        var placed = Edit.Apply(
            rewritten,
            AfterType.Edits(SqlBlocks.Blanked(rewritten), inline: false, notes)
        );

        var matched = Edit.Apply(
            placed,
            OnConflictRewriter.Edits(SqlBlocks.Blanked(placed), inline: false, notes)
        );

        var sized = rewritesLengths
            ? Edit.Apply(
                matched,
                OneLengths.Edits(SqlBlocks.Blanked(matched), inline: false, notes)
            )
            : matched;

        var defaulted = Edit.Apply(
            sized,
            OptionalParametersRewriter.Edits(SqlBlocks.Blanked(sized), inline: false, notes)
        );

        var ruled = Edit.Apply(
            defaulted,
            EntityRulesRewriter.Edits(
                SqlBlocks.Blanked(defaulted),
                inline: false,
                notes,
                naming,
                isMigration,
                mayAddLines: true
            )
        );

        var shared = Edit.Apply(
            ruled,
            SharedReferencesRewriter.Edits(SqlBlocks.Blanked(ruled), notes, external)
        );

        return isMigration
            ? Edit.Apply(
                shared,
                MigrationDataReferencesRewriter.Edits(SqlBlocks.Blanked(shared), notes, external)
            )
            : shared;
    }

    // What follows it is not read, so what would be converted there is left. Only a whole file is sure to be GoodbQL: a
    // string of C# may hold a '/*' that begins nothing.
    private static void NoteUnclosedComment(string text, List<Note> notes)
    {
        if (
            GoqlTokens.Of(text) is [.., { Kind: Lexeme.Comment } last]
            && last.Value.StartsWith("/*", StringComparison.Ordinal)
            && (last.Value.Length < 4 || !last.Value.EndsWith("*/", StringComparison.Ordinal))
        )
        {
            var line = Lines.NumberOf(text, last.Start);
            notes.Add(new Note(line, "this comment is not closed: nothing after it was read"));
        }
    }
}

internal enum Quoting
{
    Regular,
    Verbatim,
    Raw,
}

/// <summary>A C# string literal: where its content is, and how it is written.</summary>
/// <remarks>
/// <c>IsClosed</c> is false when its end, or that of one of its holes, was not found: nothing after its start can then
/// be trusted.
/// </remarks>
internal sealed record Literal(
    int ContentStart,
    int ContentEnd,
    int End,
    int Start,
    Quoting Quoting,
    int Dollars,
    bool IsClosed = true
);

/// <summary>
/// The text that one literal, or several joined by <c>+</c>, stands for, with where each of its characters is written.
/// </summary>
internal sealed class Decoded
{
    private const char FirstHole = '\uE000';
    private const char LastHole = '\uF8FF';

    private readonly StringBuilder _text = new();
    private readonly List<(int Start, int End, int Literal)> _places = [];
    private readonly List<(string Source, int Literal)> _holes = [];
    private readonly string _source;
    private readonly List<Literal> _literals;

    public Decoded(string source, List<Literal> literals)
    {
        _source = source;
        _literals = literals;

        for (var i = 0; i < literals.Count; i++)
        {
            Decode(literals[i], i);
        }
    }

    public string Text => _text.ToString();

    /// <summary>
    /// False when what a literal stands for is not known: an escape that C# does not have, or a character that would
    /// be taken for a hole.
    /// </summary>
    public bool IsCertain { get; private set; } = true;

    /// <summary>Where the interpolation holes are written.</summary>
    public IEnumerable<(int Start, int End)> Holes =>
        _places.Where((_, i) => IsHole(_text[i])).Select(x => (x.Start, x.End));

    /// <summary>Whether no literal can hold a line break as it is.</summary>
    public bool IsInline => _literals.All(x => x.Quoting == Quoting.Regular);

    /// <summary>
    /// The edit of the source that does what an edit of the text does, or null when it spans two literals or takes an
    /// interpolation out of its own.
    /// </summary>
    public Edit? ToSource(Edit edit)
    {
        if (edit.Start == edit.End)
        {
            var (at, _, literal) =
                edit.Start < _places.Count
                    ? _places[edit.Start]
                    : (_places[^1].End, 0, _places[^1].Literal);

            return Written(edit.Text, at, at, literal);
        }

        var first = _places[edit.Start];
        var last = _places[edit.End - 1];

        return first.Literal == last.Literal
            ? Written(edit.Text, first.Start, last.End, first.Literal)
            : null;
    }

    private Edit? Written(string text, int start, int end, int literal) =>
        text.Any(x => IsHole(x) && _holes[x - FirstHole].Literal != literal)
            ? null
            : new Edit(start, end, Encode(text, _literals[literal]));

    /// <summary>Whether the character stands for an interpolation hole in a decoded text.</summary>
    public static bool StandsForHole(char c) => c is >= FirstHole and <= LastHole;

    private bool IsHole(char c) =>
        c is >= FirstHole and <= LastHole && c - FirstHole < _holes.Count;

    private void Add(char value, int start, int end, int literal)
    {
        IsCertain &= value is < FirstHole or > LastHole;
        Append(value, start, end, literal);
    }

    private void Append(char value, int start, int end, int literal)
    {
        _text.Append(value);
        _places.Add((start, end, literal));
    }

    private void Decode(Literal literal, int index)
    {
        var i = literal.ContentStart;

        while (i < literal.ContentEnd)
        {
            var c = _source[i];
            var next = i + 1 < literal.ContentEnd ? _source[i + 1] : '\0';

            if (literal.Quoting == Quoting.Regular && c == '\\')
            {
                i = DecodeEscape(i, literal.ContentEnd, index);
            }
            else if (literal.Quoting == Quoting.Verbatim && c == '"' && next == '"')
            {
                Add('"', i, i + 2, index);
                i += 2;
            }
            else if (
                literal.Dollars > 0
                && literal.Quoting != Quoting.Raw
                && c is '{' or '}'
                && next == c
            )
            {
                Add(c, i, i + 2, index);
                i += 2;
            }
            else if (literal.Dollars > 0 && c == '{' && Braces(i, '{') >= literal.Dollars)
            {
                var end = EndOfHole(i, literal.ContentEnd);
                var extra = Braces(i, '{') - literal.Dollars;

                for (var k = 0; k < extra; k++, i++)
                {
                    Add('{', i, i + 1, index);
                }

                Append((char)(FirstHole + _holes.Count), i, end - extra, index);
                _holes.Add((_source[i..(end - extra)], index));
                i = end - extra;
            }
            else
            {
                Add(c, i, i + 1, index);
                i++;
            }
        }
    }

    private int Braces(int at, char brace)
    {
        var count = 0;

        while (at + count < _source.Length && _source[at + count] == brace)
        {
            count++;
        }

        return count;
    }

    // Adds what the escape at <paramref name="at"/> stands for, and returns where the literal goes on.
    private int DecodeEscape(int at, int limit, int literal)
    {
        var letter = at + 1 < limit ? _source[at + 1] : '\0';

        char? simple = letter switch
        {
            '\'' or '"' or '\\' => letter,
            '0' => '\0',
            'a' => '\a',
            'b' => '\b',
            'e' => '\u001b',
            'f' => '\f',
            'n' => '\n',
            'r' => '\r',
            't' => '\t',
            'v' => '\v',
            _ => null,
        };

        if (simple is { } character)
        {
            Add(character, at, at + 2, literal);

            return at + 2;
        }

        var (fewest, most) = letter switch
        {
            'u' => (4, 4),
            'U' => (8, 8),
            'x' => (1, 4),
            _ => (0, 0),
        };

        var first = at + 2;
        var end = first;

        while (end < limit && end - first < most && char.IsAsciiHexDigit(_source[end]))
        {
            end++;
        }

        var code =
            most > 0 && end - first >= fewest
                ? System.Convert.ToUInt32(_source[first..end], 16)
                : uint.MaxValue;

        if (code > 0x10FFFF)
        {
            IsCertain = false;
            Add('\\', at, at + 1, literal);

            return at + 1;
        }

        // Above the first 65536, one escape stands for two characters.
        var characters = code > char.MaxValue ? char.ConvertFromUtf32((int)code) : $"{(char)code}";

        foreach (var x in characters)
        {
            Add(x, at, end, literal);
        }

        return end;
    }

    private int EndOfHole(int open, int limit) =>
        CSharpFile.EndOfHole(_source, open) is var end && end >= 0 && end <= limit ? end : limit;

    private string Encode(string text, Literal literal)
    {
        var encoded = new StringBuilder();

        foreach (var c in text)
        {
            if (IsHole(c))
            {
                encoded.Append(_holes[c - FirstHole].Source);
            }
            else if (literal.Dollars > 0 && literal.Quoting != Quoting.Raw && c is '{' or '}')
            {
                encoded.Append(c).Append(c);
            }
            else if (literal.Quoting == Quoting.Verbatim && c == '"')
            {
                encoded.Append("\"\"");
            }
            else if (literal.Quoting == Quoting.Regular)
            {
                encoded.Append(
                    c switch
                    {
                        '"' => "\\\"",
                        '\\' => "\\\\",
                        '\n' => "\\n",
                        '\r' => "\\r",
                        '\t' => "\\t",
                        _ when char.IsControl(c) || c is '\u2028' or '\u2029' => $"\\u{(int)c:X4}",
                        _ => c.ToString(),
                    }
                );
            }
            else
            {
                encoded.Append(c);
            }
        }

        return encoded.ToString();
    }
}

internal static class CSharpFile
{
    public static string Convert(
        string text,
        List<Note> notes,
        NamingMode naming = NamingMode.SnakeCase
    )
    {
        var headed = Apply(text, notes, SqlBlocks.Edits, saysUnread: true);

        // What could not be read the first time cannot be the next, and is said already.
        var rewritten = Apply(headed, notes, OverBlanked(GoqlDocument.Edits), saysUnread: false);
        var placed = Apply(rewritten, notes, OverBlanked(AfterType.Edits), saysUnread: false);

        var matched = Apply(
            placed,
            notes,
            OverBlanked(OnConflictRewriter.Edits),
            saysUnread: false
        );

        var sized = Apply(matched, notes, OverBlanked(OneLengths.Edits), saysUnread: false);

        var defaulted = Apply(
            sized,
            notes,
            OverBlanked(OptionalParametersRewriter.Edits),
            saysUnread: false
        );

        var ruled = Apply(
            defaulted,
            notes,
            OverBlanked((s, inline, found) => EntityRulesRewriter.Edits(s, inline, found, naming)),
            saysUnread: false
        );

        var shared = Apply(
            ruled,
            notes,
            OverBlanked((t, _, n) => SharedReferencesRewriter.Edits(t, n)),
            saysUnread: false
        );

        NoteSharedFragments(shared, notes);

        return Apply(
            shared,
            notes,
            OverBlanked(
                (s, inline, found) =>
                    LineEndsRewriter.Edits(s, inline, found, keepTrailingSemicolon: inline)
            ),
            saysUnread: false,
            passConcatenationAsInline: true
        );
    }

    // A member alone, say, is not read as a declaration, and so stays as it was: it is listed.
    private static void NoteSharedFragments(string source, List<Note> notes)
    {
        foreach (var group in Joined(source, Literals(source)).Where(x => x.All(y => y.IsClosed)))
        {
            var text = new Decoded(source, group).Text;
            var line = Lines.NumberOf(source, group[0].Start) - 1;

            foreach (var at in SharedFragments.In(text))
            {
                SharedFragments.Note(notes, line + Lines.NumberOf(text, at));
            }
        }
    }

    /// <summary>What the strings of the file say.</summary>
    public static IEnumerable<string> TextsOf(string source) =>
        Joined(source, Literals(source))
            .Where(x => x.All(y => y.IsClosed))
            .Select(x => new Decoded(source, x).Text);

    public static string ConvertCalls(
        string text,
        List<Note> notes,
        Func<string, List<Note>, List<Edit>> editsOf
    ) => Apply(text, notes, (x, _, found) => editsOf(x, found), saysUnread: false);

    public static string ConvertExplicitStreams(string text, List<Note> notes) =>
        Apply(
            text,
            notes,
            (s, inline, found) =>
                ExplicitStreamsRewriter.Edits(s, inline, found, isWholeFile: false),
            saysUnread: false
        );

    private static Func<string, bool, List<Note>, List<Edit>> OverBlanked(
        Func<string, bool, List<Note>, List<Edit>> editsOf
    ) => (text, inline, notes) => editsOf(SqlBlocks.Blanked(text), inline, notes);

    private static string Apply(
        string text,
        List<Note> notes,
        Func<string, bool, List<Note>, List<Edit>> editsOf,
        bool saysUnread,
        bool passConcatenationAsInline = false
    )
    {
        var source = ConvertHoles(text, notes, editsOf, saysUnread, passConcatenationAsInline);
        var edits = new List<Edit>();

        foreach (var group in Joined(source, Literals(source)))
        {
            var line = Lines.NumberOf(source, group[0].Start) - 1;

            if (!group.All(x => x.IsClosed))
            {
                if (saysUnread)
                {
                    notes.Add(
                        new Note(
                            line + 1,
                            "left as it was: the end of a string was not found, so nothing after its start was read"
                        )
                    );
                }

                continue;
            }

            var decoded = new Decoded(source, group);

            if (!decoded.IsCertain)
            {
                if (saysUnread && MayHoldOldForms(source[group[0].Start..group[^1].End]))
                {
                    notes.Add(
                        new Note(
                            line + 1,
                            "left as it was: a string could not be read with certainty"
                        )
                    );
                }

                continue;
            }

            var found = new List<Note>();
            var flag = passConcatenationAsInline
                ? IsConcatenatedWithCode(source, group[0].Start, group[^1].End)
                : decoded.IsInline;
            var changes = editsOf(decoded.Text, flag, found);
            var mapped = changes.Select(decoded.ToSource).ToList();

            notes.AddRange(found.Select(x => x with { Line = x.Line + line }));

            if (mapped.Contains(null))
            {
                notes.Add(
                    new Note(
                        line + 1,
                        "left as it was: a declaration is split over joined literals in a way that needs a hand"
                    )
                );
            }
            else
            {
                edits.AddRange(mapped.OfType<Edit>());
            }
        }

        return Edit.Apply(source, edits);
    }

    private static bool MayHoldOldForms(string literal) =>
        literal.Contains("constraint", StringComparison.Ordinal)
        || literal.Contains("sql(", StringComparison.Ordinal)
        || literal.Contains("@order_by", StringComparison.Ordinal)
        || literal.Contains("@key", StringComparison.Ordinal)
        || literal.Contains("annotation", StringComparison.Ordinal)
        || literal.Contains("db(", StringComparison.Ordinal)
        || literal.Contains("on conflict", StringComparison.Ordinal)
        || AfterType.MayHoldAnnotations(literal);

    private static bool IsConcatenatedWithCode(string source, int start, int end) =>
        AdjacentNonWhitespace(source, start, step: -1) == '+'
        || AdjacentNonWhitespace(source, end, step: 1) == '+';

    private static char AdjacentNonWhitespace(string source, int index, int step)
    {
        var i = step < 0 ? index - 1 : index;

        while (i >= 0 && i < source.Length && char.IsWhiteSpace(source[i]))
        {
            i += step;
        }

        return i >= 0 && i < source.Length ? source[i] : '\0';
    }

    // The code inside an interpolation may hold strings of its own.
    private static string ConvertHoles(
        string source,
        List<Note> notes,
        Func<string, bool, List<Note>, List<Edit>> editsOf,
        bool saysUnread,
        bool passConcatenationAsInline
    )
    {
        var result = new StringBuilder(source);

        var holes = Literals(source)
            .Where(x => x.IsClosed)
            .SelectMany(x => new Decoded(source, [x]).Holes)
            .OrderByDescending(x => x.Start);

        foreach (var (start, end) in holes)
        {
            var line = Lines.NumberOf(source, start) - 1;
            var found = new List<Note>();

            // Without its braces, which would otherwise read as a hole again.
            var code = source[(start + 1)..(end - 1)];
            result
                .Remove(start + 1, code.Length)
                .Insert(
                    start + 1,
                    Apply(code, found, editsOf, saysUnread, passConcatenationAsInline)
                );
            notes.AddRange(found.Select(x => x with { Line = x.Line + line }));
        }

        return result.ToString();
    }

    // Literals with nothing but `+`, blanks and comments between them are one text.
    private static IEnumerable<List<Literal>> Joined(string source, List<Literal> literals)
    {
        var group = new List<Literal>();

        foreach (var literal in literals)
        {
            if (group.Count > 0 && !OnlyPlus(source, group[^1].End, literal.Start))
            {
                yield return group;
                group = [];
            }

            group.Add(literal);
        }

        if (group.Count > 0)
        {
            yield return group;
        }
    }

    private static bool OnlyPlus(string source, int from, int to)
    {
        var plus = false;

        for (var i = from; i < to; i++)
        {
            if (source[i] == '+' && !plus)
            {
                plus = true;
            }
            else if (source[i] == '/' && i + 1 < to && source[i + 1] == '/')
            {
                i = source.IndexOfAny(Lines.Breaks, i);

                if (i < 0 || i >= to)
                {
                    return false;
                }
            }
            else if (!char.IsWhiteSpace(source[i]))
            {
                return false;
            }
        }

        return plus;
    }

    private static List<Literal> Literals(string source)
    {
        var literals = new List<Literal>();
        var i = 0;

        while (i < source.Length)
        {
            var c = source[i];
            var next = i + 1 < source.Length ? source[i + 1] : '\0';

            if (c == '/' && next == '/')
            {
                var end = source.IndexOfAny(Lines.Breaks, i);
                i = end < 0 ? source.Length : end;
            }
            else if (c == '/' && next == '*')
            {
                var end = source.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? source.Length : end + 2;
            }
            else if (c == '\'')
            {
                i = EndOfCharacter(source, i);
            }
            else if (c is '"' or '$' or '@' && Read(source, i) is { } literal)
            {
                literals.Add(literal);
                i = literal.End;
            }
            else
            {
                i++;
            }
        }

        return literals;
    }

    private static Literal? Read(string source, int start)
    {
        var i = start;
        var dollars = 0;
        var verbatim = false;

        while (i < source.Length && source[i] is '$' or '@')
        {
            dollars += source[i] == '$' ? 1 : 0;
            verbatim |= source[i] == '@';
            i++;
        }

        if (i >= source.Length || source[i] != '"')
        {
            return null;
        }

        var quotes = 0;

        while (i + quotes < source.Length && source[i + quotes] == '"')
        {
            quotes++;
        }

        if (!verbatim && quotes >= 3)
        {
            var close = EndOfRawContent(source, i + quotes, quotes, dollars);

            return close < 0
                ? Unclosed(source, start)
                : new Literal(i + quotes, close, close + quotes, start, Quoting.Raw, dollars);
        }

        var content = i + 1;
        var quoting = verbatim ? Quoting.Verbatim : Quoting.Regular;

        for (var k = content; k < source.Length; k++)
        {
            var next = k + 1 < source.Length ? source[k + 1] : '\0';

            if (!verbatim && source[k] == '\\')
            {
                k++;
            }
            else if (!verbatim && source[k] is '\r' or '\n')
            {
                break;
            }
            else if (verbatim && source[k] == '"' && next == '"')
            {
                k++;
            }
            else if (dollars > 0 && source[k] is '{' or '}' && next == source[k])
            {
                k++;
            }
            else if (dollars > 0 && source[k] == '{')
            {
                var end = EndOfHole(source, k);

                if (end < 0)
                {
                    break;
                }

                k = end - 1;
            }
            else if (dollars > 0 && source[k] == '}')
            {
                break;
            }
            else if (source[k] == '"')
            {
                return new Literal(content, k, k + 1, start, quoting, dollars);
            }
        }

        return Unclosed(source, start);
    }

    private static Literal Unclosed(string source, int start) =>
        new(
            source.Length,
            source.Length,
            source.Length,
            start,
            Quoting.Regular,
            0,
            IsClosed: false
        );

    // Where the quotes that close a raw string start, or -1.
    private static int EndOfRawContent(string source, int content, int quotes, int dollars)
    {
        for (var i = content; i < source.Length; i++)
        {
            if (source[i] == '"' && Run(source, i, '"') >= quotes)
            {
                return i;
            }

            if (dollars > 0 && source[i] == '{')
            {
                var braces = Run(source, i, '{');

                if (braces < dollars)
                {
                    i += braces - 1;

                    continue;
                }

                var end = EndOfHole(source, i);

                if (end < 0)
                {
                    return -1;
                }

                i = end - 1;
            }
        }

        return -1;
    }

    private static int Run(string source, int at, char character)
    {
        var end = at;

        while (end < source.Length && source[end] == character)
        {
            end++;
        }

        return end - at;
    }

    /// <summary>
    /// Where the code goes on after the hole whose <c>{</c> is at <paramref name="open"/>, or -1. The braces of its
    /// strings, characters, comments and format do not count.
    /// </summary>
    public static int EndOfHole(string source, int open)
    {
        var braces = 0;
        var parentheses = 0;
        var i = open;

        while (i < source.Length)
        {
            var c = source[i];
            var next = i + 1 < source.Length ? source[i + 1] : '\0';

            if (c == '/' && next is '/' or '*')
            {
                i = EndOfComment(source, i);
            }
            else if (c == '\'')
            {
                i = EndOfCharacter(source, i);
            }
            else if (c is '"' or '$' or '@' && Read(source, i) is { } literal)
            {
                if (!literal.IsClosed)
                {
                    return -1;
                }

                i = literal.End;
            }
            else if (c == ':' && next == ':')
            {
                i += 2;
            }
            else if (c == ':' && parentheses == 0 && braces == Run(source, open, '{'))
            {
                // What follows is the format, which is text up to the '}'.
                var close = source.IndexOf('}', i);

                if (close < 0)
                {
                    return -1;
                }

                i = close;
            }
            else
            {
                braces +=
                    c == '{' ? 1
                    : c == '}' ? -1
                    : 0;

                parentheses +=
                    c is '(' or '[' ? 1
                    : c is ')' or ']' ? -1
                    : 0;

                i++;

                if (braces == 0)
                {
                    return i;
                }
            }
        }

        return -1;
    }

    private static int EndOfComment(string source, int at)
    {
        if (source[at + 1] == '/')
        {
            var newLine = source.IndexOfAny(Lines.Breaks, at);

            return newLine < 0 ? source.Length : newLine;
        }

        var close = source.IndexOf("*/", at + 2, StringComparison.Ordinal);

        return close < 0 ? source.Length : close + 2;
    }

    // A quote with no other on its line is not that of a character: an apostrophe after '#region', say.
    private static int EndOfCharacter(string source, int at)
    {
        for (var i = at + 1; i < source.Length && source[i] is not ('\r' or '\n'); i++)
        {
            if (source[i] == '\\')
            {
                i++;
            }
            else if (source[i] == '\'')
            {
                return i + 1;
            }
        }

        return at + 1;
    }
}

/// <summary>
/// The removed form of a shared-part reference, <c>name: Target(part: member</c>, where it is not converted (086).
/// </summary>
internal static class SharedFragments
{
    private const string Message =
        "shared-part reference 'Target(part: member)' left as it is in a fragment: write 'Target by (…)' by hand";

    // The options of a collection are written so too, after a name that an alias may give it.
    private static readonly Regex Removed = new(
        @"\b\w+\s*:\s*(?:\w+\.)?[A-Z]\w*\??\s*\(\s*(?!(?:order|key|owner|index|start|from|value|table|schema)\s*:)[a-z_][\w.]*\s*:\s*(?!true\b|false\b|null\b)[a-z_]\w*\s*[,)]",
        RegexOptions.CultureInvariant
    );

    public static IEnumerable<int> In(string text) => Removed.Matches(text).Select(x => x.Index);

    public static void Note(List<Note> notes, int line)
    {
        // What the declaration was told of stands for its line.
        if (notes.All(x => x.Line != line))
        {
            notes.Add(new Note(line, Message));
        }
    }
}

internal static class MarkdownFile
{
    private const string CodeSpan = "(?<!`)(?<ticks>`+)(?!`)(?<code>.+?)(?<!`)\\k<ticks>(?!`)";

    public static string Convert(string text, List<Note> notes, ConversionMode mode)
    {
        var result = new StringBuilder();
        var block = new StringBuilder();
        var fence = default(string);
        var language = string.Empty;
        var number = 0;
        var opened = 0;
        var isComment = false;

        foreach (var line in LinesOf(text))
        {
            number++;
            var trimmed = line.TrimStart();

            if (fence is null && !isComment && mode.ReadsProse && OpensExample(trimmed))
            {
                isComment = true;
                language = LanguageOfExample(trimmed);
                opened = number;
                result.Append(line);
            }
            else if (isComment && trimmed.StartsWith("-->", StringComparison.Ordinal))
            {
                result.Append(Block(language, block.ToString(), opened, notes, mode)).Append(line);

                block.Clear();
                isComment = false;
            }
            else if (isComment)
            {
                block.Append(line);
            }
            else if (
                fence is null
                && (
                    trimmed.StartsWith("```", StringComparison.Ordinal)
                    || trimmed.StartsWith("~~~", StringComparison.Ordinal)
                )
            )
            {
                fence = new string(trimmed[0], trimmed.TakeWhile(x => x == trimmed[0]).Count());
                language = trimmed[fence.Length..].Trim().Split(' ')[0].ToLowerInvariant();
                opened = number;
                result.Append(line);
            }
            else if (
                fence is not null
                && trimmed.TrimEnd().StartsWith(fence, StringComparison.Ordinal)
                && trimmed.TrimEnd().Trim(fence[0]).Length == 0
            )
            {
                result.Append(Block(language, block.ToString(), opened, notes, mode)).Append(line);

                block.Clear();
                fence = null;
            }
            else if (fence is not null)
            {
                block.Append(line);
            }
            else
            {
                var written =
                    mode.ReadsProse || trimmed.StartsWith('|')
                        ? CodeSpans(line, number, notes, mode)
                        : line;

                if (mode.IncludesMigrations && !mode.ReadsProse)
                {
                    NoteSharedFragments(written, number, notes);
                }

                result.Append(written);
            }
        }

        return result.Append(block).ToString();
    }

    // '<!-- example:goql' and the like: what an example of the guides stands on, and does not show.
    private static bool OpensExample(string line) =>
        line.StartsWith("<!-- example:", StringComparison.Ordinal)
        && !line.Contains("-->", StringComparison.Ordinal);

    private static string LanguageOfExample(string line) =>
        line.Split([' ', ':', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(x => x is "goql" or "goml" or "goodbql" or "csharp" or "sql")
        ?? string.Empty;

    // Inline code is converted in a table alone, and there only what is read as a declaration.
    private static void NoteSharedFragments(string line, int number, List<Note> notes)
    {
        var spans = Regex.Matches(line, CodeSpan);

        if (spans.Any(x => SharedFragments.In(x.Groups["code"].Value).Any()))
        {
            SharedFragments.Note(notes, number);
        }
    }

    // A span of code is between two runs of backticks of the same length.
    private static string CodeSpans(
        string line,
        int number,
        List<Note> notes,
        ConversionMode mode
    ) =>
        Regex.Replace(
            line,
            CodeSpan,
            span =>
            {
                var found = new List<Note>();
                var ticks = span.Groups["ticks"].Value;
                var code = span.Groups["code"].Value;
                var converted = mode.ConvertFragment(code, found);

                notes.AddRange(found.Select(x => x with { Line = number }));

                return ticks + converted + ticks;
            }
        );

    private static string Block(
        string language,
        string content,
        int opened,
        List<Note> notes,
        ConversionMode mode
    )
    {
        var found = new List<Note>();

        var converted = language switch
        {
            "goodbql" or "goql" or "dql" or "dqls" => mode.ConvertGoql(
                content,
                found,
                NamingMode.SnakeCase,
                null
            ),
            "goml" when mode.IncludesMigrations => mode.ConvertGoml(
                content,
                found,
                NamingMode.SnakeCase,
                null
            ),
            "text" or "" => mode.ConvertUncertainGoql(content, found),
            "csharp" or "cs" or "c#" => mode.ConvertCSharp(content, found, NamingMode.SnakeCase),
            _ => content,
        };

        notes.AddRange(found.Select(x => x with { Line = x.Line + opened }));

        return converted;
    }

    private static IEnumerable<string> LinesOf(string text)
    {
        var start = 0;

        while (start < text.Length)
        {
            var last = Lines.NextBreak(text, start);
            var end = last < 0 ? text.Length : last + 1;

            yield return text[start..end];
            start = end;
        }
    }
}

/// <summary>
/// Writes what the language brings as what a user declares (105): <c>x.ToUpper()</c> as <c>upper(x)</c>,
/// <c>std::now()</c> as <c>now()</c>, <c>session::x</c> as <c>session.x</c>, and the search of a collection as
/// <c>x in c</c>.
/// </summary>
internal static class OneSyntaxFile
{
    private static readonly string[] OldForms =
    [
        "::",
        "ToUpper",
        "ToLower",
        "Trim",
        "StartsWith",
        "EndsWith",
        "Contains",
        "Length",
    ];

    public static string Convert(string path, string extension, string text, List<Note> notes)
    {
        if (!MayHoldOldForms(text))
        {
            return text;
        }

        return extension switch
        {
            ".cs" => ConvertCSharp(text, notes),
            ".md" or ".txt" => ConvertMarkdown(text, notes),
            ".goml" => ConvertWhole(text, notes, SchemaFiles.OfMigration(path, text)),
            _ => ConvertWhole(text, notes, SchemaFiles.OfProject(path)),
        };
    }

    public static bool MayHoldOldForms(string text) =>
        OldForms.Any(x => text.Contains(x, StringComparison.Ordinal));

    private static string ConvertWhole(string text, List<Note> notes, DeclaredSchema schema) =>
        AggregateSyntax.IsReadable(SqlBlocks.Blanked(text), notes)
            ? Edit.Apply(text, OneSyntaxRewriter.Edits(text, notes, schema))
            : text;

    private static string ConvertCSharp(string text, List<Note> notes)
    {
        var around = DeclaredSchema.OfTexts(CSharpFile.TextsOf(text));

        return CSharpFile.ConvertCalls(
            text,
            notes,
            (x, found) => PieceEdits(x, found, around, PieceSource.CSharpString)
        );
    }

    private static string ConvertMarkdown(string text, List<Note> notes)
    {
        var around = DeclaredSchema.OfTexts(ExamplesOf(text));

        string Whole(string x, List<Note> found) =>
            Edit.Apply(x, OneSyntaxRewriter.Edits(x, found, DeclaredSchema.Of(x, around)));

        string Piece(string x, List<Note> found) =>
            Edit.Apply(x, PieceEdits(x, found, around, PieceSource.CodeSpan));

        var mode = new ConversionMode(
            IncludesMigrations: true,
            (x, found, _, _) => Whole(x, found),
            (x, found, _, _) => Whole(x, found),
            Piece,
            Piece,
            (x, found, _) =>
                CSharpFile.ConvertCalls(
                    x,
                    found,
                    (y, z) => PieceEdits(y, z, around, PieceSource.CSharpString)
                )
        )
        {
            ReadsProse = true,
        };

        return MarkdownFile.Convert(text, notes, mode);
    }

    // What is in the blocks of a page, those of its comments too, which say what an example stands on.
    public static List<string> ExamplesOf(string text)
    {
        var examples = new List<string>();

        string Add(string example)
        {
            examples.Add(example);

            return example;
        }

        var reader = new ConversionMode(
            IncludesMigrations: true,
            (x, _, _, _) => Add(x),
            (x, _, _, _) => Add(x),
            (x, _) => Add(x),
            (x, _) => x,
            (x, _, _) =>
            {
                examples.AddRange(CSharpFile.TextsOf(x));

                return x;
            }
        )
        {
            ReadsProse = true,
        };

        MarkdownFile.Convert(text, [], reader);

        return examples;
    }

    // A text that may be no GoodbQL at all: a message, or C# that has methods of the same names.
    private static List<Edit> PieceEdits(
        string text,
        List<Note> notes,
        DeclaredSchema around,
        PieceSource source
    )
    {
        if (!MayHoldOldForms(text))
        {
            return [];
        }

        var found = new List<Note>();
        var edits = OneSyntaxRewriter.Edits(text, found, DeclaredSchema.Of(text, around));

        if (edits.Count == 0 && found.Count == 0)
        {
            return [];
        }

        var reading = PieceReading.Of(text, source);

        if (reading == PieceKind.Goodbql)
        {
            notes.AddRange(found);

            return edits;
        }

        var hasOwnForms = PieceReading.MentionsSessionValueOrClock(text);

        // What C# writes has the methods of C#, and nothing to say about them.
        if (reading == PieceKind.Doubtful || hasOwnForms)
        {
            var first = edits.Select(x => x.Start).DefaultIfEmpty(0).Min();

            notes.Add(
                new Note(
                    found.Count > 0 ? found[0].Line : Lines.NumberOf(text, first),
                    "left as it was: this text may be no GoodbQL, and it has a form that 'f(x)' replaced"
                )
            );
        }

        return [];
    }
}

internal enum PieceKind
{
    Goodbql,

    /// <summary>An expression alone, say, which C# may write too.</summary>
    Doubtful,

    /// <summary>C#, or a sentence.</summary>
    Other,
}

/// <summary>Where a text that may be no GoodbQL stands.</summary>
internal enum PieceSource
{
    CSharpString,

    /// <summary>In a page, where <c>session::x</c> alone is GoodbQL.</summary>
    CodeSpan,
}

/// <summary>What the text of a C# string or of a code span is.</summary>
internal static class PieceReading
{
    private static readonly HashSet<string> Words = new(StringComparer.Ordinal)
    {
        "abstract",
        "add",
        "adopt",
        "alias",
        "also",
        "alter",
        "and",
        "as",
        "ascending",
        "atomic",
        "by",
        "check",
        "create",
        "delete",
        "descending",
        "discard",
        "distinct",
        "drop",
        "else",
        "entity",
        "except",
        "extending",
        "external",
        "false",
        "for",
        "from",
        "function",
        "group",
        "if",
        "in",
        "index",
        "insert",
        "into",
        "is",
        "join",
        "keep",
        "left",
        "let",
        "like",
        "lock",
        "matched",
        "module",
        "mutation",
        "not",
        "null",
        "on",
        "or",
        "order",
        "overwrite",
        "per",
        "pick",
        "policy",
        "query",
        "record",
        "remove",
        "rename",
        "restore",
        "returning",
        "rules",
        "same",
        "scalar",
        "select",
        "session",
        "set",
        "skip",
        "stream",
        "take",
        "to",
        "trait",
        "true",
        "update",
        "view",
        "when",
        "where",
        "with",
        "without",
        "zone",
    };

    /// <summary>What it is, where a form of GoodbQL alone does not settle it: a label or a message may have one too (#407).</summary>
    /// <param name="text">The text.</param>
    /// <param name="source">Where it stands.</param>
    public static PieceKind Of(string text, PieceSource source)
    {
        var blanked = SqlBlocks.Blanked(text);
        var code = new GoqlCode(blanked);

        if (IsCSharp(code))
        {
            return PieceKind.Other;
        }

        if (IsPlainSql(code))
        {
            return IsProse(code) ? PieceKind.Other : PieceKind.Doubtful;
        }

        if (HasStatement(code))
        {
            return PieceKind.Goodbql;
        }

        if (IsProse(code))
        {
            return PieceKind.Other;
        }

        if (ReadsAsASentence(blanked, code) || HasLoosePrefix(code))
        {
            return PieceKind.Doubtful;
        }

        return HasWordsOfAClause(code) || HasFormInAnExpression(code, source)
            ? PieceKind.Goodbql
            : PieceKind.Doubtful;
    }

    /// <summary>Whether it has <c>session::x</c> or <c>std::now()</c>, which are worth a word also where the text is left.</summary>
    public static bool MentionsSessionValueOrClock(string text)
    {
        var code = new GoqlCode(SqlBlocks.Blanked(text));

        return Enumerable
            .Range(0, code.Count)
            .Any(i => OldCalls.IsSessionValue(code, i) || OldCalls.IsClock(code, i));
    }

    // Written in one piece. 'std::now()' is of GoodbQL alone; "session::user" and "session::{id}" are a label or the key of a
    // cache as well, so in C# something has to make an expression of them.
    private static bool HasFormInAnExpression(GoqlCode code, PieceSource source) =>
        Enumerable
            .Range(0, code.Count)
            .Any(i =>
                (OldCalls.IsClock(code, i) && IsTight(code, i, i + 2))
                || (
                    OldCalls.IsSessionValue(code, i)
                    && IsTight(code, i, i + 2)
                    && !code.Is(i + 3, "::")
                    && (
                        source == PieceSource.CodeSpan
                        || HasOperator(code)
                        || IsGivenToACall(code, i)
                    )
                )
            );

    private static bool IsTight(GoqlCode code, int first, int last) =>
        Enumerable.Range(first, last - first).All(i => code[i].End == code[i + 1].Start);

    // 'session:: first', whose name does not stand right after it, as in a message.
    private static bool HasLoosePrefix(GoqlCode code) =>
        Enumerable
            .Range(0, code.Count)
            .Any(i =>
                (code.Is(i, "session") || code.Is(i, "std"))
                && code.Is(i + 1, "::")
                && !(code.Word(i + 2) && IsTight(code, i, i + 2))
            );

    // Each stands apart from what is before it, as the '<' of a tag does not.
    private static bool HasOperator(GoqlCode code) =>
        Enumerable
            .Range(1, Math.Max(code.Count - 1, 0))
            .Any(i =>
                code[i - 1].End < code[i].Start
                && (
                    code.Is(i, "==")
                    || code.Is(i, "!=")
                    || code.Is(i, "<")
                    || code.Is(i, ">")
                    || code.Is(i, "<=")
                    || code.Is(i, ">=")
                    || code.Is(i, "&&")
                    || code.Is(i, "||")
                    || (code.Is(i, "?") && code.Is(i + 1, "?"))
                    || ((code.Is(i, "+") || code.Is(i, "-")) && code.Is(i + 1, "="))
                    || (code.Is(i - 1, "in") && code.Is(i, "zone"))
                    || (code.Is(i, "=") && code.Word(i - 1) && code.Is(i - 2, "."))
                )
            );

    // 'lower(session::x)' and '@default(session::x)', with the name right before the parenthesis.
    private static bool IsGivenToACall(GoqlCode code, int form) =>
        Enumerable
            .Range(1, Math.Max(form - 1, 0))
            .Any(i =>
                code.Is(i, "(")
                && code.Word(i - 1)
                && code[i - 1].End == code[i].Start
                && code.ClosingOf(i) > form
            );

    private static bool IsCSharp(GoqlCode code) =>
        Enumerable
            .Range(0, code.Count)
            .Any(i =>
                (
                    code.Word(i)
                    && code.Word(i + 1)
                    && code[i].Value
                        is "public"
                            or "private"
                            or "internal"
                            or "protected"
                            or "namespace"
                            or "using"
                            or "class"
                            or "return"
                            or "var"
                            or "await"
                            or "static"
                            or "new"
                ) || (code.Is(i, "=") && code.Is(i + 1, ">") && code[i].End == code[i + 1].Start)
            );

    // What GoodbQL never writes: there 'session::text' casts a column, and 'i.Length' is one (#471).
    private static bool IsPlainSql(GoqlCode code)
    {
        var hasSelect = false;

        for (var i = 0; i < code.Count; i++)
        {
            hasSelect |= IsSqlWord(code, i, "select");

            if (
                (IsSqlWord(code, i, "insert") && IsSqlWord(code, i + 1, "into"))
                || (IsSqlWord(code, i, "delete") && IsSqlWord(code, i + 1, "from"))
                || (code.Is(i, "=") && code.Is(i + 1, "@"))
                || (hasSelect && IsFromOfSql(code, i))
                || WriteReading.SetsAsSql(code, i, code.Count)
            )
            {
                return true;
            }
        }

        return false;
    }

    // 'select … from item', where GoodbQL has 'from i in Item' before its 'select'. A parameter may have the name 'from'.
    private static bool IsFromOfSql(GoqlCode code, int i) =>
        IsSqlWord(code, i, "from")
        && !code.Is(i - 1, ".")
        && !OldCalls.IsComparison(code, i - 1)
        && i + 1 < code.Count
        && code[i + 1].Kind is Lexeme.Word or Lexeme.Text
        && !code.Is(i + 2, "in");

    // SQL is written in capitals too, and GoodbQL is not.
    public static bool IsSqlWord(GoqlCode code, int i, string word) =>
        code.Is(i, word) || code.Is(i, word.ToUpperInvariant());

    private static bool HasStatement(GoqlCode code)
    {
        for (var i = 0; i < code.Count; i++)
        {
            var isUnit =
                (code.Is(i, "query") || code.Is(i, "mutation"))
                && code.Word(i + 1)
                && (
                    (code.Is(i + 2, "(") && code[i + 1].End == code[i + 2].Start)
                    || (code.Is(i + 2, "{") && !IsPlaceholder(code, i + 2))
                );

            if (
                isUnit
                || IsRow(code, i)
                || WrittenRow.At(code, i) is not null
                || code.TryReadEntityHeader(i, string.Empty) is not null
                || code.TryReadAlterEntityHeader(i, string.Empty) is not null
            )
            {
                return true;
            }
        }

        return false;
    }

    // The '{Name}' and the '{0}' of the text of a log.
    public static bool IsPlaceholder(GoqlCode code, int open) =>
        code.Is(open + 2, "}")
        && code[open].End == code[open + 1].Start
        && code[open + 1].End == code[open + 2].Start;

    // 'from x in y', and not a sentence that has these words: no other name stands right before or right after it.
    private static bool IsRow(GoqlCode code, int i)
    {
        if (
            !(code.Is(i, "from") || code.Is(i, "join"))
            || !code.Word(i + 1)
            || !code.Is(i + 2, "in")
            || IsNameOnLineOf(code, i - 1, i)
        )
        {
            return false;
        }

        if (!code.Word(i + 3))
        {
            return true;
        }

        var (_, _, after) = code.ReadQualifiedName(i + 3, null);

        return !IsNameOnLineOf(code, after, after) && !code.Is(after, ":");
    }

    // Whether the token is a word that the language does not have, and 'later' goes on with its line.
    private static bool IsNameOnLineOf(GoqlCode code, int i, int later) =>
        code.Word(i) && !Words.Contains(code[i].Value) && !code.StartsLine(later);

    private static bool HasWordsOfAClause(GoqlCode code) =>
        code.Count > 0
        && code.Word(0)
        && code[0].Value switch
        {
            "where" or "select" or "returning" => !code.Is(1, "."),
            "order" => code.Is(1, "by"),
            "set" => code.Is(1, "{"),
            "let" => code.Is(2, "="),
            "group" => code.Is(2, "by"),
            _ => false,
        };

    // What no text of GoodbQL has: the end of a sentence, a word after a value, 'is' before anything but 'null', and
    // what a regular expression or a path is made of.
    private static bool ReadsAsASentence(string text, GoqlCode code)
    {
        if (text.TrimEnd() is [.., '.' or '!' or '?' or ':' or '\u2026'])
        {
            return true;
        }

        return Enumerable
            .Range(0, code.Count)
            .Any(i =>
                code.Is(i, "\\")
                || code.Is(i, "$")
                || code.Is(i, "^")
                || (
                    code.Is(i, ".")
                    && i + 1 < code.Count
                    && code[i].End < code[i + 1].Start
                    && !code.StartsLine(i + 1)
                )
                || (
                    code.Is(i, "is")
                    && !code.Is(i - 1, ".")
                    && !code.Is(i + 1, "null")
                    && !(code.Is(i + 1, "not") && code.Is(i + 2, "null"))
                )
                || (code.Is(i - 1, ")") && IsNameOnLineOf(code, i, i) && !code.Is(i + 1, ":"))
            );
    }

    // Two words in a row that the language does not have, or the quotes around a word that a message has.
    private static bool IsProse(GoqlCode code) =>
        Enumerable
            .Range(0, code.Count)
            .Any(i =>
                code.Is(i, "'")
                || code.Is(i, "`")
                || (
                    code.Word(i)
                    && code.Word(i + 1)
                    && !code.StartsLine(i + 1)
                    && !Words.Contains(code[i].Value)
                    && !Words.Contains(code[i + 1].Value)
                )
            );
}

/// <summary>The row of an <c>insert</c>, <c>update</c> or <c>delete</c>.</summary>
internal readonly record struct WrittenRow(int Type, int Alias)
{
    public static WrittenRow? At(GoqlCode code, int i)
    {
        if (!code.Is(i, "insert") && !code.Is(i, "update") && !code.Is(i, "delete"))
        {
            return null;
        }

        var (_, name, alias) = code.ReadQualifiedName(i + 1, null);

        // A hole of a C# string may stand for the entity.
        return
            name is not null
            && !char.IsLower(name[0])
            && code.Word(alias)
            && code[alias].Value is not ("where" or "set" or "matched" or "order" or "by")
            ? new WrittenRow(i + 1, alias)
            : null;
    }
}

/// <summary>Where the parentheses, brackets and braces of a text open and close.</summary>
internal sealed class CodeBrackets
{
    private readonly int[] _enclosing;
    private readonly int[] _partner;

    public CodeBrackets(GoqlCode code)
    {
        _enclosing = new int[code.Count];
        _partner = new int[code.Count];
        Array.Fill(_partner, -1);
        var open = new Stack<int>();

        for (var i = 0; i < code.Count; i++)
        {
            if (code.Is(i, ")") || code.Is(i, "]") || code.Is(i, "}"))
            {
                if (open.TryPop(out var start))
                {
                    _partner[start] = i;
                    _partner[i] = start;
                }

                _enclosing[i] = open.TryPeek(out var outer) ? outer : -1;

                continue;
            }

            _enclosing[i] = open.TryPeek(out var around) ? around : -1;

            if (code.Is(i, "(") || code.Is(i, "[") || code.Is(i, "{"))
            {
                open.Push(i);
            }
        }
    }

    /// <summary>The bracket that pairs with the one at <paramref name="i"/>, or -1.</summary>
    public int PartnerOf(int i) => i >= 0 && i < _partner.Length ? _partner[i] : -1;

    /// <summary>The bracket that is open around the token at <paramref name="i"/>, or -1.</summary>
    public int Around(int i) => i >= 0 && i < _enclosing.Length ? _enclosing[i] : -1;

    /// <summary>Where the block that the token is in ends, or the end of the text.</summary>
    public int EndAround(int i) =>
        Around(i) is var open && open >= 0 && PartnerOf(open) is var close && close >= 0
            ? close
            : _partner.Length;
}

internal enum ValueKind
{
    Text,
    Value,
    Collection,
    Map,
    Row,

    /// <summary>One of several, as a name that a migration gave to another thing.</summary>
    InDoubt,
}

/// <summary>What an expression gives, as far as the search of it asks.</summary>
internal sealed record ValueShape(ValueKind Kind)
{
    public static readonly ValueShape Text = new(ValueKind.Text);
    public static readonly ValueShape Value = new(ValueKind.Value);
    public static readonly ValueShape InDoubt = new(ValueKind.InDoubt);

    /// <summary>What <c>from x in</c> gives of it, and what an item of it is.</summary>
    public ValueShape? Item { get; init; }

    public ValueShape? Key { get; init; }

    /// <summary>
    /// Whether it is a field that <c>x.Length</c> gave its name to, which is called <c>length</c> from now on.
    /// </summary>
    public bool IsLengthField { get; init; }

    public Func<string, ValueShape?> Members { get; init; } = _ => null;

    /// <summary>
    /// The one shape that the declarations of a name give, which is in doubt where they do not agree, or null where there
    /// is none.
    /// </summary>
    public static ValueShape? Agreed(IReadOnlyList<ValueShape?> shapes)
    {
        if (shapes.Count <= 1)
        {
            return shapes.Count == 0 ? null : shapes[0];
        }

        if (shapes[0] is not { } first || shapes.Any(x => x?.Kind != first.Kind))
        {
            return InDoubt;
        }

        return first with
        {
            Item = Agreed([.. shapes.Select(x => x!.Item)]),
            Key = Agreed([.. shapes.Select(x => x!.Key)]),
            Members = name =>
                Agreed([.. shapes.Select(x => x!.Members(name)).Where(x => x is not null)]),
        };
    }

    /// <summary>A row of a collection, which has the key and the value of its item beside the members of it.</summary>
    public ValueShape? AsRow() =>
        Item is null
            ? null
            : Item with
            {
                Members = name =>
                    Item.Members(name)
                    ?? name switch
                    {
                        "key" => Key,
                        "value" => Item,
                        _ => null,
                    },
            };
}

/// <summary>A type as it is written, with what is between its <c>&lt;</c> and <c>&gt;</c>.</summary>
internal sealed record WrittenType(string? Module, string Name, List<WrittenType> Arguments)
{
    public static WrittenType? At(GoqlCode code, int i) => Read(code, i).Type;

    private static (WrittenType? Type, int Next) Read(GoqlCode code, int start)
    {
        var (module, name, next) = code.ReadQualifiedName(start, null);

        if (name is null)
        {
            return (null, start);
        }

        var arguments = new List<WrittenType>();

        if (code.Is(next, "<"))
        {
            do
            {
                var (argument, after) = Read(code, next + 1);

                if (argument is null)
                {
                    break;
                }

                arguments.Add(argument);
                next = after + (code.Is(after, "?") ? 1 : 0);
            } while (code.Is(next, ","));

            next += code.Is(next, ">") ? 1 : 0;
        }

        return (new WrittenType(module.Length > 0 ? module : null, name, arguments), next);
    }
}

/// <summary>One declaration of an entity, a trait, a record, a view, an alias or a scalar.</summary>
internal sealed record DeclaredType(string Module)
{
    /// <summary>What an alias or a scalar stands for.</summary>
    public WrittenType? Target { get; init; }

    public List<string> Extends { get; init; } = [];

    public Dictionary<string, List<WrittenType>> Members { get; } = new(StringComparer.Ordinal);

    /// <summary>What the query of a view selects.</summary>
    public Func<ValueShape?>? Selected { get; init; }

    public void AddMember(string name, WrittenType type)
    {
        if (!Members.TryGetValue(name, out var types))
        {
            Members[name] = types = [];
        }

        types.Add(type);
    }
}

/// <summary>
/// What the files of a schema declare, as far as the forms of 105 ask. What a migration renames or drops stays under both
/// names, so that a name which was two things is known to be in doubt.
/// </summary>
internal sealed class DeclaredSchema
{
    private const int DeepestAlias = 32;

    private readonly Dictionary<(string Module, string Name), List<DeclaredType>> _types = [];

    private readonly Dictionary<
        (string Module, string Name),
        List<(string Module, WrittenType? Type)>
    > _functions = [];

    private readonly Dictionary<string, List<(string Module, WrittenType Type)>> _sessionValues =
        new(StringComparer.Ordinal);

    private readonly HashSet<string> _modules = new(StringComparer.Ordinal);

    private DeclaredSchema? _around;

    /// <summary>The module of a text that names none, where only one is known.</summary>
    public string OnlyModule =>
        _modules.Count == 1 ? _modules.First()
        : _modules.Count == 0 && _around is not null ? _around.OnlyModule
        : string.Empty;

    /// <param name="text">The text whose declarations count first.</param>
    /// <param name="around">What the other texts of the same file declare.</param>
    public static DeclaredSchema Of(string text, DeclaredSchema? around = null)
    {
        var schema = new DeclaredSchema { _around = around };
        schema.Add(text);

        return schema;
    }

    public static DeclaredSchema OfTexts(IEnumerable<string> texts)
    {
        var schema = new DeclaredSchema();

        foreach (var text in texts)
        {
            schema.Add(text);
        }

        return schema;
    }

    public bool HasModule(string name) =>
        _modules.Contains(name) || _around?.HasModule(name) == true;

    /// <summary>
    /// Whether the module declares a function of that name, or null where only another text of the same file does.
    /// </summary>
    public bool? DeclaresFunction(string module, string name) =>
        _functions.ContainsKey((module, name)) ? true
        : _around?._functions.Keys.Any(x => x.Name == name) == true ? null
        : false;

    /// <summary>Whether any type that is known has a member of that name.</summary>
    public bool HasMemberNamed(string name) =>
        _types.Values.SelectMany(x => x).Any(x => x.Members.ContainsKey(name))
        || _around?.HasMemberNamed(name) == true;

    /// <summary>Whether the type, one it extends or one that extends it has a member of that name.</summary>
    public bool SharesMember(string module, string type, string member) =>
        Resolve(new WrittenType(null, type, []), module)?.Members(member) is not null
        || _types.Any(x =>
            x.Value.Any(y => y.Members.ContainsKey(member))
            && Bases(x.Key.Module, x.Key.Name, []).Any(y => y.Name == type)
        );

    public ValueShape? SessionValue(string name) =>
        _sessionValues.TryGetValue(name, out var values)
            ? ValueShape.Agreed([.. values.Select(x => Resolve(x.Type, x.Module))])
            : _around?.SessionValue(name);

    public ValueShape? FunctionResult(string module, string name) =>
        _functions.TryGetValue((module, name), out var results)
            ? ValueShape.Agreed([
                .. results.Select(x => x.Type is null ? null : Resolve(x.Type, x.Module)),
            ])
            : _around?.FunctionResult(module, name);

    public ValueShape? Resolve(WrittenType type, string module) => Resolve(type, module, depth: 0);

    private ValueShape? Resolve(WrittenType type, string module, int depth)
    {
        if (depth > DeepestAlias)
        {
            return null;
        }

        switch (type.Module is null ? type.Name : string.Empty)
        {
            case "String":
                return ValueShape.Text;
            case "Set" or "List" or "Bag" when type.Arguments.Count == 1:
                return new ValueShape(ValueKind.Collection)
                {
                    Item = Resolve(type.Arguments[0], module, depth + 1),
                };
            case "Map" when type.Arguments.Count == 2:
                return new ValueShape(ValueKind.Map)
                {
                    Key = Resolve(type.Arguments[0], module, depth + 1),
                    Item = Resolve(type.Arguments[1], module, depth + 1),
                };
            case var name when EntityKeyCatalogReader.NonReferenceTypes.Contains(name):
                return ValueShape.Value;
        }

        return Find(type.Module, type.Name, module) is { } declared
            ? ValueShape.Agreed([.. declared.Select(x => ShapeOf(x, depth + 1))])
            : _around?.Resolve(type, module, depth + 1);
    }

    private ValueShape? ShapeOf(DeclaredType declared, int depth)
    {
        if (declared.Target is { } target)
        {
            return Resolve(target, declared.Module, depth);
        }

        if (declared.Selected is { } selected)
        {
            return selected();
        }

        return new ValueShape(ValueKind.Row)
        {
            Members = name =>
                declared.Members.TryGetValue(name, out var types)
                    ? ValueShape.Agreed([.. types.Select(x => Resolve(x, declared.Module, depth))])
                    : declared
                        .Extends.Select(x => Resolve(Named(x), declared.Module, depth))
                        .Select(x => x?.Members(name))
                        .FirstOrDefault(x => x is not null),
        };
    }

    private static WrittenType Named(string written) =>
        written.Split('.') is [var module, var name]
            ? new WrittenType(module, name, [])
            : new WrittenType(null, written, []);

    // In its module first, and then in the whole project, where only one may have it.
    private List<DeclaredType>? Find(string? qualifier, string name, string module)
    {
        if (_types.TryGetValue((qualifier ?? module, name), out var own) || qualifier is not null)
        {
            return own;
        }

        var elsewhere = _types.Where(x => x.Key.Name == name).Take(2).ToList();

        return elsewhere.Count == 1 ? elsewhere[0].Value : null;
    }

    private IEnumerable<WrittenType> Bases(
        string module,
        string name,
        HashSet<(string Module, string Name)> seen
    )
    {
        if (!seen.Add((module, name)) || !_types.TryGetValue((module, name), out var declared))
        {
            yield break;
        }

        foreach (var written in declared.SelectMany(x => x.Extends).Select(Named))
        {
            yield return written;

            foreach (var further in Bases(written.Module ?? module, written.Name, seen))
            {
                yield return further;
            }
        }
    }

    private void Add(string text)
    {
        var code = new GoqlCode(SqlBlocks.Blanked(text));
        var values = new Lazy<ExpressionShapes>(() => new ExpressionShapes(code, this));
        var module = _around?.OnlyModule ?? string.Empty;

        for (var i = 0; i < code.Count; i++)
        {
            if (code.IsModuleDirective(i))
            {
                module = code[i + 1].Value;
                _modules.Add(module);
                i++;

                continue;
            }

            if (code.Is(i, "rename"))
            {
                Rename(code, i, module);
            }
            else if (code.Is(i, "drop") && code.Is(i + 1, "function"))
            {
                var (owner, name, _) = code.ReadQualifiedName(i + 2, module);
                _functions.Remove((owner, name ?? string.Empty));

                // The name that follows declares nothing.
                i++;
            }
            else
            {
                i = AddDeclaration(code, i, module, values);
            }
        }
    }

    // Returns the last token of its header, so that a part of it is not read as another declaration.
    private int AddDeclaration(GoqlCode code, int i, string module, Lazy<ExpressionShapes> values)
    {
        if (code.Is(i, "alias") && code.Word(i + 1) && code.Is(i + 2, "="))
        {
            AddType(
                module,
                code[i + 1].Value,
                new DeclaredType(module) { Target = WrittenType.At(code, i + 3) }
            );
        }
        else if (code.Is(i, "scalar") && code.Word(i + 1) && code.Is(i + 2, "extending"))
        {
            AddType(
                module,
                code[i + 1].Value,
                new DeclaredType(module) { Target = WrittenType.At(code, i + 3) }
            );
        }
        else if (
            code.Is(i, "session")
            && code.Word(i + 1)
            && code.Is(i + 2, ":")
            && WrittenType.At(code, i + 3) is { } type
        )
        {
            if (!_sessionValues.TryGetValue(code[i + 1].Value, out var declared))
            {
                _sessionValues[code[i + 1].Value] = declared = [];
            }

            declared.Add((module, type));
        }
        else if (code.Is(i, "function"))
        {
            AddFunction(code, i, module);
        }
        else if (code.TryReadEntityHeader(i, module) is var (owner, name, extends, _, open))
        {
            var entity = new DeclaredType(owner) { Extends = extends };
            AddMembers(code, open, entity);
            AddType(owner, name, entity);

            return open;
        }
        else if (code.TryReadAlterEntityHeader(i, module) is var (altered, entity, body))
        {
            foreach (var declared in Find(null, entity, altered) ?? [])
            {
                Alter(code, body, declared);
            }

            return body;
        }
        else if (code.Is(i, "record") || code.Is(i, "view"))
        {
            AddRecordOrView(code, i, module, values);
        }

        return i;
    }

    private void AddFunction(GoqlCode code, int i, string module)
    {
        var (owner, name, open) = code.ReadQualifiedName(i + 1, module);

        if (name is null || !code.Is(open, "("))
        {
            return;
        }

        var close = code.ClosingOf(open);
        var result = code.Is(close + 1, ":") ? WrittenType.At(code, close + 2) : null;

        if (!_functions.TryGetValue((owner, name), out var declared))
        {
            _functions[(owner, name)] = declared = [];
        }

        declared.Add((owner, result));
    }

    private void AddRecordOrView(GoqlCode code, int i, string module, Lazy<ExpressionShapes> values)
    {
        var (owner, name, open) = code.ReadQualifiedName(i + 1, module);

        if (name is null || !code.Is(open, "{"))
        {
            return;
        }

        var isQuery = code.Is(open + 1, "from") && code.Is(open + 3, "in");
        var close = code.ClosingBraceOf(open);

        var declared = new DeclaredType(owner)
        {
            Selected = isQuery && close > 0 ? () => values.Value.RowOf(open + 1, close) : null,
        };

        if (!isQuery)
        {
            AddMembers(code, open, declared);
        }

        AddType(owner, name, declared);
    }

    private static void AddMembers(GoqlCode code, int open, DeclaredType declared)
    {
        var close = code.ClosingBraceOf(open);
        var end = close < 0 ? code.Count : close;

        for (var i = open + 1; i < end; )
        {
            if (code.Is(i, "{") && code.ClosingBraceOf(i) is var inner && inner > 0)
            {
                i = inner + 1;
            }
            else if (code.StartsMember(i) && WrittenType.At(code, i + 2) is { } type)
            {
                declared.AddMember(code[i].Value, type);
                i = Math.Max(i + 1, code.EndOfMember(i));
            }
            else
            {
                i++;
            }
        }
    }

    private static void Alter(GoqlCode code, int open, DeclaredType declared)
    {
        AddMembers(code, open, declared);
        var close = code.ClosingBraceOf(open);

        for (var i = open + 1; i < close; i++)
        {
            if (
                code.Is(i, "rename")
                && code.Word(i + 1)
                && code.Is(i + 2, "to")
                && code.Word(i + 3)
                && declared.Members.TryGetValue(code[i + 1].Value, out var types)
            )
            {
                foreach (var type in types.ToList())
                {
                    declared.AddMember(code[i + 3].Value, type);
                }
            }
        }
    }

    private void Rename(GoqlCode code, int i, string module)
    {
        if (code.Is(i + 1, "module") && code.Word(i + 2) && code.Is(i + 3, "to"))
        {
            RenameModule(code[i + 2].Value, code.Word(i + 4) ? code[i + 4].Value : string.Empty);

            return;
        }

        var (owner, from, to) = code.ReadQualifiedName(i + 2, module);

        if (from is null || !code.Is(to, "to") || !code.Word(to + 1))
        {
            return;
        }

        var name = code[to + 1].Value;

        if (code.Is(i + 1, "function") && _functions.Remove((owner, from), out var functions))
        {
            _functions[(owner, name)] = functions;
        }
        else if (_types.TryGetValue((owner, from), out var types))
        {
            foreach (var type in types.ToList())
            {
                AddType(owner, name, type);
            }
        }
    }

    private void RenameModule(string from, string to)
    {
        _modules.Add(to);

        foreach (var (key, types) in _types.Where(x => x.Key.Module == from).ToList())
        {
            foreach (var type in types.ToList())
            {
                AddType(to, key.Name, type);
            }
        }

        foreach (var (key, functions) in _functions.Where(x => x.Key.Module == from).ToList())
        {
            _functions[(to, key.Name)] = functions;
        }
    }

    private void AddType(string module, string name, DeclaredType type)
    {
        if (!_types.TryGetValue((module, name), out var declared))
        {
            _types[(module, name)] = declared = [];
        }

        declared.Add(type);
    }
}

/// <summary>The files that say what the names of a schema or of a migration are.</summary>
internal static class SchemaFiles
{
    private static readonly Dictionary<string, DeclaredSchema> SchemasByRoot = new(
        StringComparer.Ordinal
    );

    /// <summary>What the project of the file declares, read once: no conversion changes what a file declares.</summary>
    public static DeclaredSchema OfProject(string path)
    {
        var (root, isProject) = RootOf(path);

        if (!SchemasByRoot.TryGetValue(root, out var schema))
        {
            var files = SchemasIn(root, isProject);
            SchemasByRoot[root] = schema = DeclaredSchema.OfTexts(files.Select(File.ReadAllText));
        }

        return schema;
    }

    /// <summary>The texts of the schema files of the project of the file.</summary>
    public static IReadOnlyList<string> TextsOfProject(string path)
    {
        var (root, isProject) = RootOf(path);

        return [.. SchemasIn(root, isProject).Select(File.ReadAllText)];
    }

    private static (string Root, bool IsProject) RootOf(string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var project = ProjectDirectoryOf(directory);

        return (project ?? directory, project is not null);
    }

    /// <summary>The migration with those before it, in the order in which they are applied.</summary>
    public static DeclaredSchema OfMigration(string path, string text)
    {
        var full = Path.GetFullPath(path);

        var earlier = Directory
            .EnumerateFiles(Path.GetDirectoryName(full)!, "*.goml")
            .Order(StringComparer.Ordinal)
            .TakeWhile(x => x != full)
            .Select(File.ReadAllText);

        return DeclaredSchema.OfTexts([.. earlier, text]);
    }

    private static IEnumerable<string> SchemasIn(string root, bool isProject) =>
        Directory
            .EnumerateFiles(
                root,
                "*",
                isProject ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly
            )
            .Where(x => Path.GetExtension(x).ToLowerInvariant() is ".goql" or ".dql" or ".dqls")
            .Where(x =>
                !Path.GetRelativePath(root, x)
                    .Split(Path.DirectorySeparatorChar)
                    .Any(d => d is "bin" or "obj" or "node_modules")
            )
            .Order(StringComparer.Ordinal);

    // A module is over all the files of its project, whatever their folders.
    private static string? ProjectDirectoryOf(string directory)
    {
        for (var at = new DirectoryInfo(directory); at is not null; at = at.Parent)
        {
            if (at.EnumerateFiles("*.csproj").Any())
            {
                return at.FullName;
            }

            if (Path.Exists(Path.Combine(at.FullName, ".git")))
            {
                return null;
            }
        }

        return null;
    }
}

/// <summary>
/// What the expressions of a text give, from its rows, bindings and parameters and from the declarations of a schema. It
/// says nothing, with null, where it does not know.
/// </summary>
internal sealed class ExpressionShapes
{
    private const int Deepest = 64;

    private readonly GoqlCode _code;
    private readonly DeclaredSchema _schema;
    private readonly CodeBrackets _brackets;
    private readonly List<Binding> _bindings = [];
    private readonly string[] _modules;
    private int _depth;

    public ExpressionShapes(GoqlCode code, DeclaredSchema schema)
    {
        _code = code;
        _schema = schema;
        _brackets = new CodeBrackets(code);
        _modules = ModulesOf(code, schema.OnlyModule);

        for (var i = 0; i < code.Count; i++)
        {
            Bind(i);
        }
    }

    // A name that the tokens from the first to the one before the last may read. A row has members alone.
    private sealed record Binding(
        string Name,
        int From,
        int To,
        Func<ValueShape?> Shape,
        bool IsRow
    );

    public CodeBrackets Brackets => _brackets;

    public string ModuleAt(int token) =>
        token < _modules.Length ? _modules[token] : _schema.OnlyModule;

    /// <summary>Whether a row, a binding or a parameter has that name at the token.</summary>
    public bool IsBound(string name, int at) => Find(name, at) is not null;

    public bool IsRow(string name, int at) => Find(name, at) is { IsRow: true };

    /// <summary>The row that the query in <c>[start, end)</c> gives.</summary>
    public ValueShape? RowOf(int start, int end) => Guarded(() => SelectedBy(start, end));

    /// <summary>What the expression in <c>[start, end)</c> gives.</summary>
    public ValueShape? Of(int start, int end) => Guarded(() => Read(start, end));

    // A name that is read in its own declaration has no end.
    private ValueShape? Guarded(Func<ValueShape?> read)
    {
        if (_depth == Deepest)
        {
            return null;
        }

        _depth++;

        try
        {
            return read();
        }
        finally
        {
            _depth--;
        }
    }

    private static string[] ModulesOf(GoqlCode code, string first)
    {
        var modules = new string[code.Count];
        var current = first;

        for (var i = 0; i < code.Count; i++)
        {
            current = code.IsModuleDirective(i) ? code[i + 1].Value : current;
            modules[i] = current;
        }

        return modules;
    }

    // The last one that is open at the token: a name may be given again by a later statement.
    private Binding? Find(string name, int at) =>
        _bindings.Where(x => x.Name == name && x.From <= at && at < x.To).MaxBy(x => x.From);

    private void Bind(int i)
    {
        if (IsUnit(i))
        {
            BindParameters(i);
        }
        else if (
            (_code.Is(i, "from") || _code.Is(i, "join"))
            && _code.Word(i + 1)
            && _code.Is(i + 2, "in")
        )
        {
            var end = EndOfSource(i + 3);

            Bind(i + 1, end, () => RowsOf(i + 3, end)?.AsRow(), isRow: true);
        }
        else if (_code.Is(i, "let") && _code.Word(i + 1) && _code.Is(i + 2, "="))
        {
            var end = EndOfValue(i + 3);

            Bind(i + 1, end, () => Of(i + 3, end));
        }
        else if (
            _code.Is(i, "with")
            && _code.Word(i + 1)
            && _code.Is(i + 2, "=")
            && _code.Is(i + 3, "(")
            && _brackets.PartnerOf(i + 3) is var close
            && close > 0
        )
        {
            Bind(i + 1, close, () => WrittenBy(i + 4, close));
        }
        else if (WrittenRow.At(_code, i) is { } row)
        {
            Bind(row.Alias, row.Alias, () => DeclaredAt(row.Type), isRow: true);
        }
        else if (_code.Is(i, "group") && !(_code.Word(i + 1) && _code.Is(i + 2, "{")))
        {
            BindGroup(i);
        }
    }

    private void Bind(int name, int from, Func<ValueShape?> shape, bool isRow = false) =>
        _bindings.Add(
            new Binding(_code[name].Value, from, _brackets.EndAround(name), shape, isRow)
        );

    private bool IsUnit(int i) =>
        (_code.Is(i, "query") || _code.Is(i, "mutation"))
        && _code.Word(i + 1)
        && _code.Is(i + 2, "(")
        && _brackets.PartnerOf(i + 2) > 0;

    private void BindParameters(int unit)
    {
        var open = unit + 2;
        var close = _brackets.PartnerOf(open);
        var body = _code.Is(close + 1, "{") ? _brackets.PartnerOf(close + 1) : -1;

        for (var i = open + 1; i < close; i++)
        {
            if (_code.StartsMember(i) && _brackets.Around(i) == open)
            {
                var type = i + 2;

                _bindings.Add(
                    new Binding(
                        _code[i].Value,
                        open,
                        body < 0 ? _code.Count : body,
                        () => DeclaredAt(type),
                        IsRow: false
                    )
                );
            }
        }
    }

    // 'group row by name = value, row.member into g'.
    private void BindGroup(int group)
    {
        var end = _brackets.EndAround(group);
        var by = NextAtLevel(group + 1, end, "by");
        var into = by < 0 ? -1 : NextAtLevel(by + 1, end, "into");

        if (into < 0 || !_code.Word(into + 1))
        {
            return;
        }

        var keys = FieldsOf(by + 1, into);

        Bind(
            into + 1,
            into + 2,
            () =>
                new ValueShape(ValueKind.Collection)
                {
                    Item = _code.Is(group + 1, "{") ? ShapeOf(group + 1, null) : Of(group + 1, by),
                    Members = name => MemberOf(keys, name),
                }
        );
    }

    private int NextAtLevel(int start, int end, string word)
    {
        for (var i = start; i < end; i++)
        {
            if (_code.Is(i, word))
            {
                return i;
            }

            i = Math.Max(i, _brackets.PartnerOf(i));
        }

        return -1;
    }

    private ValueShape? DeclaredAt(int type) =>
        WrittenType.At(_code, type) is { } written
            ? _schema.Resolve(written, ModuleAt(type))
            : null;

    // What 'from x in' reads: queries in parentheses, a collection by its path, or an entity by its name.
    private ValueShape? RowsOf(int start, int end)
    {
        if (_code.Is(start, "("))
        {
            return new ValueShape(ValueKind.Collection)
            {
                Item = RowOf(start + 1, _brackets.PartnerOf(start)),
            };
        }

        if (!_code.Word(start))
        {
            return null;
        }

        return IsBound(_code[start].Value, start)
            ? Of(start, end)
            : new ValueShape(ValueKind.Collection) { Item = DeclaredAt(start) };
    }

    private int EndOfSource(int start)
    {
        var i = start;

        while (_code.Is(i, "(") && _brackets.PartnerOf(i) is var close && close > 0)
        {
            if (!_code.Is(close + 1, "also"))
            {
                return close + 1;
            }

            i = close + 2;
        }

        return Math.Min(_code.Word(i) ? EndOfPath(i) : i, _code.Count);
    }

    private int EndOfPath(int start)
    {
        var i = start + 1;

        while (true)
        {
            var dot = DotAt(i);

            if (dot < 0 || !_code.Word(dot + 1))
            {
                return i;
            }

            i = dot + 2;
        }
    }

    // The '.' of a '.' or of a '?.' at the token, or -1.
    private int DotAt(int i) =>
        _code.Is(i, ".") ? i
        : _code.Is(i, "?") && _code.Is(i + 1, ".") && _code[i].End == _code[i + 1].Start ? i + 1
        : -1;

    private int EndOfValue(int start)
    {
        var end = _brackets.EndAround(start);

        for (var i = start; i < end; i++)
        {
            if (_code.Is(i, ";") || (i > start && StartsClause(i)))
            {
                return i;
            }

            i = Math.Max(i, _brackets.PartnerOf(i));
        }

        return end;
    }

    private bool StartsClause(int i) =>
        !_code.Is(i - 1, ".")
            && _code.Word(i)
            && _code[i].Value
                is "where"
                    or "let"
                    or "join"
                    or "left"
                    or "order"
                    or "skip"
                    or "take"
                    or "select"
                    or "group"
                    or "for"
                    or "from"
                    or "insert"
                    or "update"
                    or "delete"
        || RowLock.At(_code, i) is not null;

    // What a write in parentheses gives: what it returns, or the key of the row that it made.
    private ValueShape? WrittenBy(int start, int end)
    {
        var returning = NextAtLevel(start, end, "returning");

        if (returning >= 0)
        {
            return Selected(returning + 1, end);
        }

        return _code.Is(start, "insert") && WrittenRow.At(_code, start) is { } row
            ? DeclaredAt(row.Type)
            : ValueShape.Value;
    }

    private ValueShape? SelectedBy(int start, int end)
    {
        var select = NextAtLevel(start, end, "select");

        if (select >= 0)
        {
            return Selected(select + (_code.Is(select + 1, "distinct") ? 2 : 1), end);
        }

        return _code.Is(start, "from") && end > start + 3
            ? RowsOf(start + 3, EndOfSource(start + 3))?.AsRow()
            : null;
    }

    private ValueShape? Selected(int start, int end)
    {
        var into = NextAtLevel(start, end, "into");
        var last = into < 0 ? end : into;

        if (_code.Is(start, "{"))
        {
            return ShapeOf(start, null);
        }

        return
            last - 1 > start
            && _code.Is(last - 1, "}")
            && _brackets.PartnerOf(last - 1) is var open
            && open > start
            ? ShapeOf(open, Of(start, open))
            : Of(start, last);
    }

    // '{ name = value; row.member }', after the row whose members it names or alone.
    private ValueShape ShapeOf(int open, ValueShape? row)
    {
        var close = _brackets.PartnerOf(open);
        var fields = FieldsOf(open + 1, close < 0 ? _code.Count : close);

        return new ValueShape(ValueKind.Row)
        {
            Members = name => MemberOf(fields, name) ?? row?.Members(name),
        };
    }

    // A name alone, as in 'row { name }', is of the row.
    private ValueShape? MemberOf(Dictionary<string, (int Start, int End)> fields, string name)
    {
        if (!fields.TryGetValue(name, out var field) || field.End <= field.Start + 1)
        {
            return null;
        }

        var isOfText =
            name == "Length"
            && _code.Is(field.End - 1, name)
            && _code.Is(field.End - 2, ".")
            && !_code.Is(field.Start - 1, "=")
            && Of(field.Start, StartOfDot(field.End - 2))?.Kind
                is ValueKind.Text
                    or ValueKind.Value;

        return isOfText
            ? ValueShape.Value with
            {
                IsLengthField = !fields.ContainsKey("length"),
            }
            : Of(field.Start, field.End);
    }

    // Where the '.' or the '?.' whose '.' is given starts.
    private int StartOfDot(int dot) =>
        _code.Is(dot - 1, "?") && _code[dot - 1].End == _code[dot].Start ? dot - 1 : dot;

    /// <summary>Whether the list of fields between the two tokens has one of that name.</summary>
    public bool HasField(int start, int end, string name) => FieldsOf(start, end).ContainsKey(name);

    private Dictionary<string, (int Start, int End)> FieldsOf(int start, int end)
    {
        var fields = new Dictionary<string, (int Start, int End)>(StringComparer.Ordinal);

        for (var i = start; i < end; )
        {
            var next = EndOfField(i, end);

            if (_code.Word(i) && _code.Is(i + 1, "=") && !_code.Is(i + 2, "="))
            {
                fields.TryAdd(_code[i].Value, (i + 2, next));
            }
            else if (_code.Word(i) && EndOfPath(i) == next)
            {
                fields.TryAdd(_code[next - 1].Value, (i, next));
            }

            i = Math.Max(next, i + 1);

            while (i < end && (_code.Is(i, ";") || _code.Is(i, ",")))
            {
                i++;
            }
        }

        return fields;
    }

    private int EndOfField(int start, int end)
    {
        for (var i = start; i < end; i++)
        {
            if (_code.Is(i, ";") || _code.Is(i, ",") || (i > start && StartsField(i)))
            {
                return i;
            }

            i = Math.Max(i, _brackets.PartnerOf(i));
        }

        return end;
    }

    /// <summary>Whether a new item of a block starts at the token, on a line of its own.</summary>
    public bool StartsField(int i) =>
        _code.StartsLine(i)
        && _code.Word(i)
        && _code[i].Value is not ("is" or "in" or "not" or "like" or "as")
        && EndsValue(i - 1);

    private bool EndsValue(int i) =>
        _code[i].Kind is Lexeme.Text or Lexeme.Number
        || _code.Is(i, ")")
        || _code.Is(i, "]")
        || _code.Is(i, "}")
        || (_code.Word(i) && !OldCalls.TakesValue(_code[i].Value));

    private ValueShape? Read(int start, int end)
    {
        if (start >= end)
        {
            return null;
        }

        if (_code.Is(start, "(") && _brackets.PartnerOf(start) == end - 1)
        {
            return _code.Is(start + 1, "from") && _code.Is(start + 3, "in")
                ? QueryValue(start + 1, end - 1)
                : Of(start + 1, end - 1);
        }

        return ReadOperators(start, end, out var shape) ? shape : ReadPath(start, end);
    }

    // It is both the rows that 'from x in' reads and, where it gives one, that value.
    private ValueShape? QueryValue(int start, int end) =>
        RowOf(start, end) is { } row
            ? row with
            {
                Item = row,
                Members = name => row.Members(name),
            }
            : null;

    private bool ReadOperators(int start, int end, out ValueShape? shape)
    {
        shape = ValueShape.Value;
        var (question, colon, coalesce, plus, other, cast) = (-1, -1, -1, -1, -1, -1);

        for (var i = start; i < end; i++)
        {
            if (_code.Is(i, "?") && _code.Is(i + 1, "?") && _code[i].End == _code[i + 1].Start)
            {
                coalesce = coalesce < 0 ? i : coalesce;
                i++;
            }
            else if (_code.Is(i, "?") && DotAt(i) < 0)
            {
                question = question < 0 ? i : question;
            }
            else if (_code.Is(i, ":"))
            {
                colon = i;
            }
            else if (_code.Is(i, "+"))
            {
                plus = i;
            }
            else if (_code.Is(i, "as") && i > start && !_code.Is(i - 1, "."))
            {
                cast = i;
            }
            else if (OldCalls.IsOperator(_code, i))
            {
                other = i;
            }

            i = Math.Max(i, _brackets.PartnerOf(i));
        }

        if (question >= 0)
        {
            shape = colon < 0 ? null : Of(question + 1, colon) ?? Of(colon + 1, end);

            return true;
        }

        if (coalesce >= 0)
        {
            shape = Of(start, coalesce) ?? Of(coalesce + 2, end);

            return true;
        }

        // Only texts and numbers are added, and a search is of a text alone.
        shape =
            other >= 0 ? ValueShape.Value
            : plus >= 0 ? ValueShape.Text
            : cast >= 0 ? DeclaredAt(cast + 1)
            : null;

        return other >= 0 || plus >= 0 || cast >= 0;
    }

    private ValueShape? ReadPath(int start, int end)
    {
        var shape = ReadFirst(start, end, out var i);

        while (i < end && i > start)
        {
            if (_code.Is(i, "[") && _brackets.PartnerOf(i) is var close && close > 0)
            {
                shape = shape?.Item;
                i = close + 1;

                continue;
            }

            var dot = DotAt(i);

            if (dot < 0 || !_code.Word(dot + 1))
            {
                return null;
            }

            var member = _code[dot + 1].Value;
            i = dot + 2;

            if (_code.Is(i, "(") && _brackets.PartnerOf(i) is var last && last > 0)
            {
                shape = member is "ToUpper" or "ToLower" or "Trim"
                    ? ValueShape.Text
                    : ValueShape.Value;
                i = last + 1;
            }
            else
            {
                shape =
                    member == "each" && shape?.Kind == ValueKind.Collection
                        ? shape.AsRow()
                        : shape?.Members(member);
            }
        }

        return shape;
    }

    private ValueShape? ReadFirst(int start, int end, out int next)
    {
        next = start + 1;

        if (_code[start].Kind == Lexeme.Text)
        {
            return ValueShape.Text;
        }

        if (_code[start].Kind == Lexeme.Number)
        {
            return ValueShape.Value;
        }

        if (_code.Is(start, "(") && _brackets.PartnerOf(start) is var close && close > 0)
        {
            next = close + 1;

            return Of(start, next);
        }

        if (!_code.Word(start))
        {
            return null;
        }

        var name = _code[start].Value;

        if (next == end)
        {
            return Find(name, start)?.Shape();
        }

        if (_code.Is(next, "::") || (_code.Is(next, ".") && !IsBound(name, start)))
        {
            return ReadQualified(start, ref next);
        }

        if (_code.Is(start + 1, "(") && _brackets.PartnerOf(start + 1) is var last && last > 0)
        {
            next = last + 1;

            return _schema.FunctionResult(ModuleAt(start), name) ?? ResultOf(name, start + 2, last);
        }

        return Find(name, start)?.Shape();
    }

    // 'session::x', 'session.x', 'std::now()', 'std.lower(x)' and 'module.function(x)'.
    private ValueShape? ReadQualified(int start, ref int next)
    {
        if (!_code.Word(start + 2))
        {
            return null;
        }

        var (owner, name) = (_code[start].Value, _code[start + 2].Value);
        next = start + 3;

        if (!_code.Is(next, "(") || _brackets.PartnerOf(next) is not (> 0 and var close))
        {
            return owner == "session" ? _schema.SessionValue(name) : null;
        }

        var open = next;
        next = close + 1;

        return owner == "std" ? ResultOf(name, open + 1, close)
            : OldCalls.FunctionOf(name) is { } function ? ResultOf(function, open + 1, close)
            : _schema.FunctionResult(owner, name);
    }

    // What a function of the language gives.
    private ValueShape? ResultOf(string name, int start, int end) =>
        name switch
        {
            "upper" or "lower" or "trim" => ValueShape.Text,
            "min" or "max" => _code.Is(start, "from") ? RowOf(start, end) : Of(start, end)?.Item,
            "count" or "any" or "all" or "sum" or "average" => ValueShape.Value,
            "starts_with" or "ends_with" or "contains" or "has_key" => ValueShape.Value,
            "length" or "now" => ValueShape.Value,
            _ => null,
        };
}

/// <summary>What the forms that 105 replaces look like in the tokens.</summary>
internal static class OldCalls
{
    private static readonly Dictionary<string, string> Functions = new(StringComparer.Ordinal)
    {
        ["ToUpper"] = "upper",
        ["ToLower"] = "lower",
        ["Trim"] = "trim",
        ["Length"] = "length",
        ["StartsWith"] = "starts_with",
        ["EndsWith"] = "ends_with",
        ["Contains"] = "contains",
        ["ContainsKey"] = "has_key",
    };

    /// <summary>The function that takes the place of a method, or null.</summary>
    public static string? FunctionOf(string method) => Functions.GetValueOrDefault(method);

    public static int ArgumentsOf(string method) =>
        method is "ToUpper" or "ToLower" or "Trim" or "Length" ? 0 : 1;

    /// <summary>Whether <c>session::name</c> starts at the token, which is no call.</summary>
    public static bool IsSessionValue(GoqlCode code, int i) =>
        code.Is(i, "session")
        && code.Is(i + 1, "::")
        && code.Word(i + 2)
        && !code.Is(i + 3, "(")
        && !code.Is(i - 1, ".")
        && !code.Is(i - 1, "::");

    public static bool IsClock(GoqlCode code, int i) =>
        code.Is(i, "std")
        && code.Is(i + 1, "::")
        && code.Is(i + 2, "now")
        && code.Is(i + 3, "(")
        && code.Is(i + 4, ")");

    /// <summary>Whether the token stands between two values or before one, and binds no tighter than a comparison.</summary>
    public static bool IsOperator(GoqlCode code, int i) =>
        IsComparison(code, i)
        || code.Is(i, "&&")
        || code.Is(i, "||")
        || code.Is(i, "!")
        || code.Is(i, "-")
        || code.Is(i, "*")
        || code.Is(i, "/")
        || code.Is(i, "%");

    public static bool IsComparison(GoqlCode code, int i) =>
        code.Is(i, "==")
        || code.Is(i, "!=")
        || code.Is(i, "<")
        || code.Is(i, ">")
        || code.Is(i, "<=")
        || code.Is(i, ">=")
        || (
            !code.Is(i - 1, ".")
            && (code.Is(i, "is") || code.Is(i, "in") || code.Is(i, "like") || code.Is(i, "not"))
        );

    /// <summary>Whether a value or a clause follows the word, so that it is no name and calls nothing.</summary>
    public static bool TakesValue(string word) =>
        word
            is "where"
                or "select"
                or "distinct"
                or "returning"
                or "let"
                or "in"
                or "on"
                or "or"
                or "and"
                or "not"
                or "is"
                or "like"
                or "when"
                or "by"
                or "if"
                or "else"
                or "skip"
                or "take"
                or "per"
                or "zone"
                or "set"
                or "as";
}

/// <summary>Rewrites the calls and the prefixes that 105 replaces.</summary>
internal sealed class OneSyntaxRewriter
{
    private readonly string _text;
    private readonly List<Note> _notes;
    private readonly DeclaredSchema _schema;
    private readonly GoqlCode _code;
    private readonly ExpressionShapes _shapes;
    private readonly CodeBrackets _brackets;

    private OneSyntaxRewriter(string text, List<Note> notes, DeclaredSchema schema)
    {
        _text = text;
        _notes = notes;
        _schema = schema;
        _code = new GoqlCode(SqlBlocks.Blanked(text));
        _shapes = new ExpressionShapes(_code, schema);
        _brackets = _shapes.Brackets;
    }

    private enum Form
    {
        /// <summary><c>f(x)</c> or <c>f(x, y)</c>.</summary>
        Function,

        /// <summary><c>x in c</c>.</summary>
        In,

        /// <summary><c>x not in c</c>, which takes the <c>!</c> before the call with it.</summary>
        NotIn,

        /// <summary><c>session::</c> and <c>std::</c>, whose name stays.</summary>
        Prefix,

        /// <summary>The name of a field that <c>x.Length</c> gave, where it is read.</summary>
        FieldName,
    }

    /// <summary>
    /// An old form, from its first token to the one after its last: the name of the function or what stands in the place of
    /// the prefix, where what it is called on starts, and where the method is.
    /// </summary>
    private sealed record OldForm(
        Form Form,
        int Start,
        int End,
        string Written,
        int Receiver,
        int Name
    )
    {
        /// <summary>Those that are inside it, in the order of the text.</summary>
        public List<OldForm> Inner { get; } = [];
    }

    /// <summary>A piece of what is written: a range of the text that is kept, or a new text.</summary>
    private readonly record struct Piece(int Start, int End, string? Text)
    {
        public static Piece Of(string text) => new(0, 0, text);
    }

    public static List<Edit> Edits(string text, List<Note> notes, DeclaredSchema schema)
    {
        var rewriter = new OneSyntaxRewriter(text, notes, schema);

        return [.. rewriter.Outermost().SelectMany(rewriter.EditsOf)];
    }

    private List<OldForm> Outermost()
    {
        var forms = Enumerable
            .Range(0, _code.Count)
            .Select(FormAt)
            .OfType<OldForm>()
            .OrderBy(x => x.Start)
            .ThenByDescending(x => x.End);

        var outermost = new List<OldForm>();
        var open = new Stack<OldForm>();

        foreach (var form in forms)
        {
            while (open.TryPeek(out var around) && around.End <= form.Start)
            {
                open.Pop();
            }

            (open.TryPeek(out var outer) ? outer.Inner : outermost).Add(form);
            open.Push(form);
        }

        return outermost;
    }

    private OldForm? FormAt(int i)
    {
        if (OldCalls.IsSessionValue(_code, i))
        {
            return SessionValueAt(i);
        }

        if (OldCalls.IsClock(_code, i))
        {
            return NameOf("now", i) is { } written
                ? new OldForm(Form.Prefix, i, i + 3, written[..^"now".Length], i, i + 2)
                : null;
        }

        return
            i > 0
            && _code.Is(i - 1, ".")
            && _code.Word(i)
            && OldCalls.FunctionOf(_code[i].Value) is { } function
            && (_code.Is(i + 1, "(") || _code.Is(i, "Length"))
            ? CallAt(i, function)
            : null;
    }

    private OldForm? SessionValueAt(int i)
    {
        if (_shapes.IsBound("session", i))
        {
            return Left(
                i,
                "'session' is a row, a binding or a parameter here, and 'session.x' would read it: give it another name"
            );
        }

        if (_schema.HasModule("session"))
        {
            return Left(
                i,
                "a module is called 'session', and 'session.x' would name what is in it"
            );
        }

        return IsBesideMemberCalledSession(i)
            ? Left(
                i,
                "the entity has a member called 'session', which 'session.x' would read here: rename the member, and keep its column with '@column'"
            )
            : new OldForm(Form.Prefix, i, i + 3, "session.", i, i + 2);
    }

    // Where the members of the entity are read with no row before them. A default reads none.
    private bool IsBesideMemberCalledSession(int i)
    {
        for (var open = _brackets.Around(i); open >= 0; open = _brackets.Around(open))
        {
            if (_code.Is(open, "(") && _code.Is(open - 1, "default") && _code.Is(open - 2, "@"))
            {
                return false;
            }

            if (_code.Is(open, "{") && EntityOf(open) is var (module, name))
            {
                return _schema.SharesMember(module, name, "session");
            }
        }

        return false;
    }

    private (string Module, string Name)? EntityOf(int open)
    {
        for (var i = open - 1; i >= 0 && !_code.Is(i, "{") && !_code.Is(i, "}"); i--)
        {
            if (_code.Is(i, "entity") || _code.Is(i, "trait"))
            {
                var (module, name, _) = _code.ReadQualifiedName(i + 1, _shapes.ModuleAt(i));

                return name is null ? null : (module, name);
            }
        }

        return null;
    }

    private OldForm? CallAt(int name, string function)
    {
        var method = _code[name].Value;
        var isConditional = _code.Is(name - 2, "?") && _code[name - 2].End == _code[name - 1].Start;
        var receiverEnd = name - (isConditional ? 2 : 1);
        var receiver = StartOfValue(receiverEnd - 1);
        var isCall = _code.Is(name + 1, "(");
        var close = isCall ? _brackets.PartnerOf(name + 1) : name;

        // After 'as' stands a type, which has no methods.
        if (
            receiver < 0
            || close < 0
            || (_code.Is(receiver - 1, "as") && !_code.Is(receiver - 2, "."))
            || Enumerable.Range(receiver, close - receiver).Any(IsCursor)
        )
        {
            return Left(name, $"'.{method}' is not read as a call of a value");
        }

        if (isCall && CountOfArguments(name + 1, close) != OldCalls.ArgumentsOf(method))
        {
            return Left(name, $"'.{method}' does not take what is given to it");
        }

        return method switch
        {
            "Length" => LengthAt(name, function, receiver, receiverEnd, close),
            "Contains" => SearchAt(name, function, receiver, receiverEnd, close),
            _ => CallOf(name, function, receiver, close),
        };
    }

    private OldForm? LengthAt(int name, string function, int receiver, int receiverEnd, int close)
    {
        if (ReasonAgainstLength(receiver, receiverEnd, close) is { } reason)
        {
            return reason.Length == 0 ? null : Left(name, reason);
        }

        if (IsLengthField(receiver, receiverEnd))
        {
            return new OldForm(Form.FieldName, name, name + 1, function, name, name);
        }

        // An item that only its path names keeps the name that it has in C#.
        var isNamedByPath = close == name && FieldsAround(receiver, name + 1) is not null;

        return CallOf(name, function, receiver, close, isNamedByPath ? "length = " : string.Empty);
    }

    private OldForm? SearchAt(int name, string function, int receiver, int receiverEnd, int close)
    {
        if (ReasonAgainstSearch(receiver, receiverEnd) is { } reason)
        {
            return Left(name, reason);
        }

        if (!IsCollection(receiver, receiverEnd))
        {
            return CallOf(name, function, receiver, close);
        }

        return _code.Is(receiver - 1, "!")
            ? new OldForm(Form.NotIn, receiver - 1, close + 1, "not in", receiver, name)
            : new OldForm(Form.In, receiver, close + 1, "in", receiver, name);
    }

    private OldForm? CallOf(
        int name,
        string function,
        int receiver,
        int close,
        string field = ""
    ) =>
        NameOf(function, name) is { } written
            ? new OldForm(Form.Function, receiver, close + 1, field + written, receiver, name)
            : null;

    // The '|' that a test of the editors has where the cursor is. A unit has no such operator.
    private bool IsCursor(int i) => _code.Is(i, "|");

    private bool IsCollection(int start, int end) =>
        _shapes.Of(start, end)?.Kind == ValueKind.Collection;

    private string? ReasonAgainstSearch(int start, int end) =>
        _shapes.Of(start, end)?.Kind switch
        {
            ValueKind.Text => null,
            ValueKind.Collection when IsPath(start, end) => null,
            ValueKind.Collection =>
                "'in' takes a collection by its path alone, so this search has no new form",
            null or ValueKind.InDoubt =>
                "it is not known whether '.Contains' is of a text, 'contains(text, x)', or of a collection, 'x in collection'",
            _ => "'.Contains' is of neither a text nor a collection of values here",
        };

    private bool IsPath(int start, int end) =>
        Enumerable
            .Range(start, end - start)
            .All(i => _code.Word(i) || _code.Is(i, ".") || _code.Is(i, "?"));

    private bool IsLengthField(int start, int end) =>
        _shapes.Of(start, end)?.Members("Length") is { IsLengthField: true };

    // Empty where it is a member of that name, which stays and needs no word.
    private string? ReasonAgainstLength(int start, int end, int last)
    {
        if (IsLengthField(start, end))
        {
            return null;
        }

        var shape = _shapes.Of(start, end);

        if (shape?.Kind == ValueKind.Row || shape?.Members("Length") is not null)
        {
            return string.Empty;
        }

        var isRowAlone = end == start + 1 && _shapes.IsRow(_code[start].Value, start);
        var isKnown = shape is not null and not { Kind: ValueKind.InDoubt };
        var fields = FieldsAround(start, last + 1);

        if (!isKnown && (isRowAlone || fields is not null || _schema.HasMemberNamed("Length")))
        {
            return "it is not known whether 'Length' is that of a text or a member of that name";
        }

        return fields is var (first, close) && _shapes.HasField(first, close, "length")
            ? "the field takes its name from '.Length', and another one is called 'length': write 'name = length(…)' with a name of its own"
            : null;
    }

    // The list that 'b.title.Length' is an item of, with no name but its own: a shape, or the keys of a group.
    private (int Start, int End)? FieldsAround(int start, int end)
    {
        if (!IsPath(start, end))
        {
            return null;
        }

        var around = _brackets.Around(start);
        var close = _brackets.EndAround(start);

        var isLast =
            end == close || _code.Is(end, ";") || _code.Is(end, "into") || _shapes.StartsField(end);

        var isItem =
            around >= 0
            && _code.Is(around, "{")
            && isLast
            && (_code.Is(start - 1, "{") || _code.Is(start - 1, ";") || _shapes.StartsField(start));

        if (isItem)
        {
            return (around + 1, close);
        }

        if (!isLast && !_code.Is(end, ","))
        {
            return null;
        }

        var by = GroupedBy(start - 1);

        return by < 0 ? null : (by + 1, EndOfKeys(end, close));
    }

    private int EndOfKeys(int from, int close)
    {
        for (var i = from; i < close; i++)
        {
            if (_code.Is(i, "into"))
            {
                return i;
            }
        }

        return close;
    }

    // The 'by' of the keys that go on after the token, or -1.
    private int GroupedBy(int before)
    {
        if (!_code.Is(before, "by") && !_code.Is(before, ","))
        {
            return -1;
        }

        for (var i = before; i >= 0 && !_code.Is(i, "{") && !_code.Is(i, "("); i--)
        {
            if (_code.Is(i, "by"))
            {
                return _code.Is(i - 1, "order") ? -1 : i;
            }

            if (_code.Is(i, ")") || _code.Is(i, "]") || _code.Is(i, "}"))
            {
                i = Math.Max(0, _brackets.PartnerOf(i));
            }
        }

        return -1;
    }

    private int CountOfArguments(int open, int close) =>
        close == open + 1
            ? 0
            : 1
                + Enumerable
                    .Range(open + 1, close - open - 1)
                    .Count(i => _code.Is(i, ",") && _brackets.Around(i) == open);

    // The first token of the value whose last one is given, or -1.
    private int StartOfValue(int last)
    {
        for (var i = last; i >= 0; )
        {
            if (_code.Is(i, "]"))
            {
                i = _brackets.PartnerOf(i) - 1;

                continue;
            }

            if (_code.Is(i, ")"))
            {
                var open = _brackets.PartnerOf(i);

                if (open < 0)
                {
                    return -1;
                }

                var isCall =
                    _code.Word(open - 1)
                    && (_code.Is(open - 2, ".") || !OldCalls.TakesValue(_code[open - 1].Value));

                if (!isCall)
                {
                    return open;
                }

                i = open - 1;
            }

            if (!_code.Word(i))
            {
                return _code[i].Kind is Lexeme.Text or Lexeme.Number ? i : -1;
            }

            if (_code.Is(i - 1, "::") && _code.Word(i - 2))
            {
                return i - 2;
            }

            if (!_code.Is(i - 1, "."))
            {
                return i;
            }

            i -= _code.Is(i - 2, "?") && _code[i - 2].End == _code[i - 1].Start ? 3 : 2;
        }

        return -1;
    }

    // With 'std.' where a function of the module hides that of the language, or null where it is not known.
    private string? NameOf(string function, int at)
    {
        var declares = _schema.DeclaresFunction(_shapes.ModuleAt(at), function);

        if (declares == false)
        {
            return function;
        }

        if (declares is null)
        {
            Left(
                at,
                $"another text of this file declares a function '{function}': write 'std.{function}(…)' where it is of the same module, and '{function}(…)' where it is not"
            );

            return null;
        }

        if (_shapes.IsBound("std", at) || _schema.HasModule("std"))
        {
            Left(
                at,
                $"'std' is a name here, and the module has a function '{function}' of its own: give 'std' another name"
            );

            return null;
        }

        return "std." + function;
    }

    private OldForm? Left(int at, string reason)
    {
        _notes.Add(new Note(Lines.NumberOf(_text, _code[at].Start), "left as it was: " + reason));

        return null;
    }

    // Small edits where the order stays, so that what is between them is not written again.
    private IEnumerable<Edit> EditsOf(OldForm form)
    {
        var pieces = new List<Piece>();
        Write(form, pieces);
        var start = _code[form.Start].Start;
        var end = _code[form.End - 1].End;
        var kept = pieces.Where(x => x.Text is null).ToList();

        if (kept.Zip(kept.Skip(1)).Any(x => x.First.End > x.Second.Start))
        {
            yield return new Edit(
                start,
                end,
                string.Concat(pieces.Select(x => x.Text ?? _text[x.Start..x.End]))
            );

            yield break;
        }

        var at = start;
        var written = new StringBuilder();

        foreach (var piece in pieces.Append(new Piece(end, end, null)))
        {
            if (piece.Text is { } text)
            {
                written.Append(text);

                continue;
            }

            if (written.Length > 0 || piece.Start > at)
            {
                yield return new Edit(at, piece.Start, written.ToString());

                written.Clear();
            }

            at = piece.End;
        }
    }

    private void Write(OldForm form, List<Piece> pieces)
    {
        switch (form.Form)
        {
            case Form.Prefix:
                pieces.Add(Piece.Of(form.Written));
                AddComments(_code[form.Start].End, _code[form.Start + 1].Start, pieces);
                AddComments(_code[form.Start + 1].End, _code[form.Name].Start, pieces);
                pieces.Add(new Piece(_code[form.Name].Start, _code[form.Name].End, null));

                break;
            case Form.FieldName:
                pieces.Add(Piece.Of(form.Written));

                break;
            case Form.Function:
                WriteFunction(form, pieces);

                break;
            default:
                WriteMembership(form, pieces);

                break;
        }
    }

    private void WriteFunction(OldForm form, List<Piece> pieces)
    {
        var last = LastOfReceiver(form);
        pieces.Add(Piece.Of(form.Written + "("));
        AddReceiver(form, last, pieces);
        var hasArgument = form.End - 1 > form.Name + 2;

        if (hasArgument)
        {
            pieces.Add(Piece.Of(","));
        }

        AddCommentsOfCall(form, last, pieces);

        if (hasArgument)
        {
            var open = _code[form.Name + 1].End;
            var first = _code[form.Name + 2].Start;
            var end = _code[form.End - 2].End;
            var isOverLines = Lines.HasBreak(_text[open..first]);

            // What is over lines stays over them.
            if (isOverLines || HasComment(open, first))
            {
                pieces.Add(Piece.Of(char.IsWhiteSpace(_text[open]) ? string.Empty : " "));
                pieces.Add(new Piece(open, first, null));
            }
            else
            {
                pieces.Add(Piece.Of(" "));
            }

            AddRange(first, end, form.Inner, pieces);

            if (isOverLines || HasComment(end, _code[form.End - 1].Start))
            {
                pieces.Add(new Piece(end, _code[form.End - 1].Start, null));
            }
        }
        else if (form.End - 1 > form.Name)
        {
            AddComments(_code[form.Name + 1].End, _code[form.End - 1].Start, pieces);
        }

        pieces.Add(Piece.Of(")"));
    }

    private void WriteMembership(OldForm form, List<Piece> pieces)
    {
        var last = LastOfReceiver(form);
        var open = _code[form.Name + 1].End;
        var first = _code[form.Name + 2].Start;
        var end = _code[form.End - 2].End;
        var close = _code[form.End - 1].Start;
        var isWhole = StandsInParentheses(form);

        var isArgumentWhole = Enumerable
            .Range(form.Name + 2, form.End - form.Name - 3)
            .Any(IsLoose);

        pieces.Add(Piece.Of(isWhole ? "(" : string.Empty));

        if (form.Form == Form.NotIn)
        {
            AddComments(_code[form.Start].End, _code[form.Receiver].Start, pieces);
        }

        AddComments(open, first, pieces);
        pieces.Add(Piece.Of(isArgumentWhole ? "(" : string.Empty));
        AddRange(first, end, form.Inner, pieces);
        pieces.Add(Piece.Of(isArgumentWhole ? ")" : string.Empty));
        AddComments(end, close, pieces);
        pieces.Add(Piece.Of($" {form.Written} "));
        AddReceiver(form, last, pieces);
        AddCommentsOfCall(form, last, pieces);
        pieces.Add(Piece.Of(isWhole ? ")" : string.Empty));

        // Whether what is in the argument, and not inside its parentheses, binds no tighter than 'in'.
        bool IsLoose(int i) =>
            _brackets.Around(i) == form.Name + 1
            && (
                (OldCalls.IsOperator(_code, i) && !IsArithmetic(i))
                || (_code.Is(i, "?") && !_code.Is(i + 1, "."))
            );
    }

    private bool IsArithmetic(int i) =>
        _code.Is(i, "-") || _code.Is(i, "*") || _code.Is(i, "/") || _code.Is(i, "%");

    // Where a test is not taken beside another one, and where a new line would end it.
    private bool StandsInParentheses(OldForm form) =>
        OldCalls.IsComparison(_code, form.Start - 1)
        || OldCalls.IsComparison(_code, form.End)
        || IsArithmetic(form.Start - 1)
        || IsArithmetic(form.End)
        || _code.Is(form.Start - 1, "+")
        || _code.Is(form.End, "+")
        || _code.Is(form.Start - 1, "!")
        || _code.Is(form.End, "as")
        || Lines.HasBreak(_text[_code[form.Start].Start.._code[form.End - 1].End]);

    // The last token of what the method is called on.
    private int LastOfReceiver(OldForm form) =>
        form.Name
        - (
            _code.Is(form.Name - 2, "?") && _code[form.Name - 2].End == _code[form.Name - 1].Start
                ? 3
                : 2
        );

    // With its own parentheses, which the SQL has too.
    private void AddReceiver(OldForm form, int last, List<Piece> pieces) =>
        AddRange(_code[form.Receiver].Start, _code[last].End, form.Inner, pieces);

    private void AddCommentsOfCall(OldForm form, int last, List<Piece> pieces)
    {
        AddComments(_code[last].End, _code[last + 1].Start, pieces);
        AddComments(_code[form.Name - 1].End, _code[form.Name].Start, pieces);

        if (form.End - 1 > form.Name)
        {
            AddComments(_code[form.Name].End, _code[form.Name + 1].Start, pieces);
        }
    }

    // Between two tokens there is nothing but blanks and comments.
    private bool HasComment(int start, int end) => !string.IsNullOrWhiteSpace(_text[start..end]);

    private void AddComments(int start, int end, List<Piece> pieces)
    {
        if (HasComment(start, end))
        {
            pieces.Add(new Piece(start, end, null));
        }
    }

    private void AddRange(int start, int end, List<OldForm> inner, List<Piece> pieces)
    {
        var at = start;

        foreach (var form in inner)
        {
            var first = _code[form.Start].Start;

            if (first < at || first >= end)
            {
                continue;
            }

            AddKept(at, first, pieces);
            Write(form, pieces);
            at = _code[form.End - 1].End;
        }

        AddKept(at, end, pieces);
    }

    // An empty one would part two texts that are written at one place, and their order would be lost.
    private static void AddKept(int start, int end, List<Piece> pieces)
    {
        if (end > start)
        {
            pieces.Add(new Piece(start, end, null));
        }
    }
}

/// <summary>Writes <c>nulls: same</c>, an argument of a <c>unique</c>, as <c>distinct_nulls: false</c> (101).</summary>
internal static class DistinctNullsFile
{
    private const string Removed = "nulls";
    private const string Name = "distinct_nulls";

    private static readonly ConversionMode OfMarkdown = new(
        IncludesMigrations: true,
        (x, _, _, _) => Written(x),
        (x, _, _, _) => Written(x),
        (x, _) => Written(x),
        (x, _) => Written(x),
        (x, notes, _) => WrittenInCSharp(x, notes)
    )
    {
        ReadsProse = true,
    };

    /// <summary>Whether it is the name of the argument, the one of before or the one of now.</summary>
    public static bool IsName(Token token) => token.Is(Removed) || token.Is(Name);

    public static string Convert(string extension, string text, List<Note> notes)
    {
        if (!text.Contains(Removed, StringComparison.Ordinal))
        {
            return text;
        }

        return extension switch
        {
            ".cs" => WrittenInCSharp(text, notes),
            ".md" or ".txt" => MarkdownFile.Convert(text, notes, OfMarkdown),
            _ => Written(text),
        };
    }

    private static string Written(string text) => Edit.Apply(text, Edits(text));

    private static string WrittenInCSharp(string text, List<Note> notes) =>
        CSharpFile.ConvertCalls(text, notes, (x, _) => Edits(x));

    private static List<Edit> Edits(string text)
    {
        var code = new GoqlCode(SqlBlocks.Blanked(text));
        var edits = new List<Edit>();

        for (var i = 0; i < code.Count; i++)
        {
            if (IsArgument(code, i) && IsOfUnique(code, i))
            {
                edits.Add(new Edit(code[i].Start, code[i].End, Name));
                edits.Add(new Edit(code[i + 2].Start, code[i + 2].End, "false"));
            }
        }

        return edits;
    }

    private static bool IsArgument(GoqlCode code, int i) =>
        code.Is(i, Removed)
        && code.Is(i + 1, ":")
        && code.Is(i + 2, "same")
        && (code.Is(i - 1, "(") || code.Is(i - 1, ","))
        && (code.Is(i + 3, ")") || code.Is(i + 3, ","));

    // Whether the parentheses that it stands in, and not others inside of them, are those of a 'unique'.
    private static bool IsOfUnique(GoqlCode code, int argument)
    {
        var closed = 0;

        for (var i = argument - 1; i >= 0; i--)
        {
            if (code.Is(i, ")"))
            {
                closed++;
            }
            else if (code.Is(i, "("))
            {
                if (closed == 0)
                {
                    return code.Is(i - 1, "unique");
                }

                closed--;
            }
        }

        return false;
    }
}

/// <summary>
/// Moves the parentheses of the queries that <c>also</c> joins around all of them (128): <c>from e in (A) also (B)</c> is
/// <c>from e in (A also B)</c>, and <c>from e in a also b</c> is <c>from e in (a also b)</c>.
/// </summary>
internal static class ListOfQueriesFile
{
    private const string Also = "also";

    private static readonly ConversionMode OfMarkdown = new(
        IncludesMigrations: true,
        (x, _, _, _) => Written(x),
        (x, _, _, _) => Written(x),
        (x, _) => Written(x),
        (x, _) => Written(x),
        (x, notes, _) => WrittenInCSharp(x, notes)
    )
    {
        ReadsProse = true,
    };

    public static string Convert(string extension, string text, List<Note> notes)
    {
        if (!text.Contains(Also, StringComparison.Ordinal))
        {
            return text;
        }

        return extension switch
        {
            ".cs" => WrittenInCSharp(text, notes),
            ".md" or ".txt" => MarkdownFile.Convert(text, notes, OfMarkdown),
            // Its hash is what a database knows it by, and it reads the old form for good.
            ".goml" => text,
            _ => Written(text),
        };
    }

    private static string Written(string text) => Edit.Apply(text, Edits(text));

    private static string WrittenInCSharp(string text, List<Note> notes) =>
        CSharpFile.ConvertCalls(text, notes, (x, _) => Edits(x));

    private static List<Edit> Edits(string text)
    {
        var blanked = SqlBlocks.Blanked(text);
        var code = new GoqlCode(blanked);
        var edits = new List<Edit>();

        for (var i = 2; i < code.Count; i++)
        {
            if (
                code.Is(i, "in")
                && code.Word(i - 1)
                && code.Is(i - 2, "from")
                && !code.Is(i - 3, ".")
                && QueriesAt(code, i + 1) is { Count: > 1 } queries
            )
            {
                Move(blanked, code, queries, edits);
            }
        }

        return edits;
    }

    // The queries from there on with 'also' between them, each by its first and its last token.
    private static List<(int First, int Last)> QueriesAt(GoqlCode code, int start)
    {
        var queries = new List<(int First, int Last)>();

        for (var i = start; EndOfQuery(code, i) is { } last; i = last + 2)
        {
            queries.Add((i, last));

            if (!code.Is(last + 1, Also))
            {
                break;
            }
        }

        return queries;
    }

    private static int? EndOfQuery(GoqlCode code, int first)
    {
        if (!code.Is(first, "("))
        {
            return code.Word(first) && !code.Is(first + 1, ".") ? first : null;
        }

        var last = code.ClosingOf(first);
        var startsQuery = code.Is(first + 1, "from") || code.Is(first + 1, "let");

        return startsQuery && code.Is(last, ")") ? last : null;
    }

    private static void Move(
        string text,
        GoqlCode code,
        List<(int First, int Last)> queries,
        List<Edit> edits
    )
    {
        var indent = IndentOf(text, code, queries[0]);

        for (var i = 0; i < queries.Count; i++)
        {
            var (first, last) = queries[i];
            var isInParentheses = last > first;

            if (i == 0 && !isInParentheses)
            {
                edits.Add(new Edit(code[first].Start, code[first].Start, "("));
            }
            else if (i > 0 && isInParentheses)
            {
                edits.Add(WithoutOpening(text, code, first));
            }

            if (i == queries.Count - 1 && !isInParentheses)
            {
                edits.Add(new Edit(code[last].End, code[last].End, ")"));
            }
            else if (i < queries.Count - 1 && isInParentheses)
            {
                edits.Add(WithoutClosing(text, code, last, indent));
            }
        }
    }

    // What stands beside the parentheses goes with them, unless it is a comment.
    private static Edit WithoutOpening(string text, GoqlCode code, int open)
    {
        var (before, after) = (code[open - 1].End, code[open + 1].Start);

        return IsBlankBut(text, before, after, code[open])
            ? new Edit(before, after, " ")
            : new Edit(code[open].Start, code[open].End, " ");
    }

    private static Edit WithoutClosing(string text, GoqlCode code, int close, string? indent)
    {
        var (before, after) = (code[close - 1].End, code[close + 1].Start);

        if (!IsBlankBut(text, before, after, code[close]))
        {
            return new Edit(code[close].Start, code[close].End, " ");
        }

        var above = text[before..code[close].Start];
        var below = text[code[close].End..after];

        if (Lines.HasBreak(below))
        {
            return new Edit(before, after, below);
        }

        return new Edit(
            before,
            after,
            Lines.HasBreak(above) ? (indent is null ? above + "  " : BreakOf(above) + indent) : " "
        );
    }

    private static bool IsBlankBut(string text, int start, int end, Token parenthesis) =>
        string.IsNullOrWhiteSpace(text[start..parenthesis.Start])
        && string.IsNullOrWhiteSpace(text[parenthesis.End..end]);

    private static string BreakOf(string blank) =>
        blank.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    // Where the first query starts, when it has a line of its own.
    private static string? IndentOf(string text, GoqlCode code, (int First, int Last) query)
    {
        if (query.First == query.Last || !code.StartsLine(query.First + 1))
        {
            return null;
        }

        var start = code[query.First + 1].Start;

        return text[Lines.StartOf(text, start)..start];
    }
}

/// <summary>
/// Adds the <c>one</c> (114) to the <c>returning</c> of each <c>update</c> and <c>delete</c> that gave one row: one with
/// a <c>take</c> gave a list already, and one with <c>matched by</c> writes one row and takes no <c>one</c>.
/// </summary>
internal static class OneRowFile
{
    private const string Returning = "returning";
    private const string One = "one";

    private static readonly string[] Commands = ["insert", "update", "delete", "refresh", "atomic"];

    private static readonly string[] Operators =
    [
        "=",
        "==",
        "!",
        "!=",
        "<",
        "<=",
        ">",
        ">=",
        "&&",
        "||",
        "+",
        "-",
        "*",
        "/",
        "%",
        "??",
        "?",
        ":",
    ];

    private static readonly string[] BeforeValues =
    [
        .. Operators,
        "where",
        "when",
        "by",
        "in",
        "zone",
        "let",
    ];

    /// <summary>A mode of its own: a <c>returning</c> without the word is still read, and gives every row.</summary>
    public static ConversionMode Mode { get; } =
        new(
            IncludesMigrations: false,
            (x, _, _, _) => Written(x),
            (x, _, _, _) => x,
            (x, notes) => Edit.Apply(x, CertainEdits(x, notes)),
            (x, notes) => Edit.Apply(x, CertainEdits(x, notes)),
            (x, notes, _) => CSharpFile.ConvertCalls(x, notes, CertainEdits)
        )
        {
            ReadsProse = true,
        };

    private static string Written(string text)
    {
        var code = new GoqlCode(SqlBlocks.Blanked(text));

        return Edit.Apply(
            text,
            [.. WritesOfOneRow(code).Select(x => WordAfter(code, x.Returning))]
        );
    }

    // Of a text that may be no GoodbQL: plain SQL and prose have the same words, and are left (#471).
    private static List<Edit> CertainEdits(string text, List<Note> notes)
    {
        var code = new GoqlCode(SqlBlocks.Blanked(text));
        var edits = new List<Edit>();

        foreach (var (start, returning) in WritesOfOneRow(code))
        {
            var kind = WriteReading.Of(code, start, returning);

            if (kind == PieceKind.Goodbql)
            {
                edits.Add(WordAfter(code, returning));
            }
            else if (kind == PieceKind.Doubtful)
            {
                notes.Add(
                    new Note(
                        Lines.NumberOf(text, code[start].Start),
                        $"left as it was: this '{code[start].Value}' may be no GoodbQL: if it is, write 'returning one' by hand"
                    )
                );
            }
        }

        return edits;
    }

    private static IEnumerable<(int Start, int Returning)> WritesOfOneRow(GoqlCode code)
    {
        for (var i = 0; i < code.Count; i++)
        {
            if (StartsWrite(code, i) && ReturningOf(code, i + 1) is { } returning)
            {
                yield return (i, returning);
            }
        }
    }

    private static Edit WordAfter(GoqlCode code, int returning) =>
        new(code[returning].End, code[returning].End, " " + One);

    // 'update Item i' or 'delete shop.Item i', and not the 'else update' of an insert.
    private static bool StartsWrite(GoqlCode code, int i)
    {
        if (!(code.Is(i, "update") || code.Is(i, "delete")) || code.Is(i - 1, "else"))
        {
            return false;
        }

        var alias = code.Is(i + 2, ".") ? i + 4 : i + 2;

        return code.Word(i + 1) && code.Word(alias) && !code.Is(alias, "matched");
    }

    // The 'returning' of the statement that goes on at 'start', or null where it has none that gave one row.
    private static int? ReturningOf(GoqlCode code, int start)
    {
        var depth = 0;

        for (var i = start; i < code.Count; i++)
        {
            if (code.Is(i, "{") || code.Is(i, "("))
            {
                depth++;
            }
            else if (code.Is(i, "}") || code.Is(i, ")"))
            {
                if (depth-- == 0)
                {
                    return null;
                }
            }
            else if (depth == 0 && !code.Is(i - 1, "."))
            {
                if (code.Is(i, Returning))
                {
                    return SaysOne(code, i + 1) ? null : i;
                }

                if (!IsOperand(code, i) && EndsReturning(code, i))
                {
                    return null;
                }
            }
        }

        return null;
    }

    private static bool EndsReturning(GoqlCode code, int i) =>
        code.Is(i, "take")
        || code.Is(i, "matched")
        || Commands.Any(x => code.Is(i, x))
        || (code.Is(i, "with") && code.Is(i + 2, "="));

    // A parameter may have the name of a clause or of a command: it has an operator beside it, or a word that takes a value.
    public static bool IsOperand(GoqlCode code, int i) =>
        BeforeValues.Any(x => code.Is(i - 1, x)) || Operators.Any(x => code.Is(i + 1, x));

    // 'one' before what is returned, and not a row of that name.
    private static bool SaysOne(GoqlCode code, int i) =>
        code.Is(i, One) && (code.Word(i + 1) || code.Is(i + 1, "{"));
}

/// <summary>Whether an <c>update</c> or a <c>delete</c> is of GoodbQL, where plain SQL and prose may stand too (#471).</summary>
internal static class WriteReading
{
    /// <summary>What the statement is, by the forms that SQL does not have.</summary>
    /// <param name="code">The text that it stands in.</param>
    /// <param name="start">Its <c>update</c> or <c>delete</c>.</param>
    /// <param name="returning">Its <c>returning</c>.</param>
    public static PieceKind Of(GoqlCode code, int start, int returning)
    {
        if (IsFrom(code, start + 1) || SetsAsSql(code, start, returning))
        {
            return PieceKind.Other;
        }

        var type = code.Is(start + 2, ".") ? start + 3 : start + 1;
        var hasRow = !StartsClause(code, type + 1);

        // 'the update of a row, returning it' has none of the words that go on with a statement.
        if (!StartsClause(code, hasRow ? type + 2 : type + 1) && !IsHole(code, type + 2))
        {
            return PieceKind.Other;
        }

        var isWhole = code.Is(start, "update")
            ? SetsInBraces(code, start, returning) && (IsType(code, type) || IsHole(code, type))
            : IsType(code, type) && StartsClause(code, type + 2);

        return hasRow && isWhole ? PieceKind.Goodbql : PieceKind.Doubtful;
    }

    /// <summary>Whether the <c>update</c> at <paramref name="start"/> has the <c>set a = 1</c> of SQL.</summary>
    public static bool SetsAsSql(GoqlCode code, int start, int end) =>
        PieceReading.IsSqlWord(code, start, "update")
        && SetOf(code, start, end) is { } set
        && !code.Is(set + 1, "{")
        && !IsHole(code, set + 1);

    // '{0}', '{Name}' and '{{Name}}' are the places of a template, where the text of SQL may come.
    private static bool SetsInBraces(GoqlCode code, int start, int end) =>
        SetOf(code, start, end) is { } set
        && code.Is(set + 1, "{")
        && !code.Is(set + 2, "{")
        && !PieceReading.IsPlaceholder(code, set + 1);

    private static int? SetOf(GoqlCode code, int start, int end)
    {
        var depth = 0;

        for (var i = start + 1; i < end; i++)
        {
            if (code.Is(i, "(") || code.Is(i, "{"))
            {
                depth++;
            }
            else if (code.Is(i, ")") || code.Is(i, "}"))
            {
                // The end of what the statement stands in.
                if (depth-- == 0)
                {
                    return null;
                }
            }
            else if (
                depth == 0
                && PieceReading.IsSqlWord(code, i, "set")
                && !code.Is(i - 1, ".")
                && !OneRowFile.IsOperand(code, i)
            )
            {
                return i;
            }
        }

        return null;
    }

    private static bool StartsClause(GoqlCode code, int i) =>
        code.Is(i, "where")
        || code.Is(i, "set")
        || code.Is(i, "returning")
        || (code.Is(i, "order") && code.Is(i + 1, "by"));

    // In any case: 'FROM' would be read as the name of a type.
    private static bool IsFrom(GoqlCode code, int i) =>
        code.Word(i) && code[i].Value.Equals("from", StringComparison.OrdinalIgnoreCase);

    private static bool IsType(GoqlCode code, int i) =>
        code.Word(i) && char.IsUpper(code[i].Value[0]);

    private static bool IsHole(GoqlCode code, int i) =>
        code.Word(i) && Decoded.StandsForHole(code[i].Value[0]);
}

/// <summary>A row lock, <c>lock j.owner to keep skip locked</c> (121).</summary>
/// <param name="End">The token after it.</param>
internal sealed record RowLock(int End)
{
    public static RowLock? At(GoqlCode code, int start)
    {
        if (!code.Is(start, "lock") || code.Is(start - 1, ".") || !code.Word(start + 1))
        {
            return null;
        }

        var to = start + 2;

        while (code.Is(to, ".") && code.Word(to + 1))
        {
            to += 2;
        }

        var hasPurpose =
            code.Is(to, "to")
            && code.Word(to + 1)
            && code[to + 1].Value is "delete" or "update" or "read" or "keep";

        return hasPurpose ? new RowLock(EndOfWait(code, to + 2)) : null;
    }

    /// <summary>The token after <c>skip locked</c> or <c>nowait</c>, where one of them is written.</summary>
    public static int EndOfWait(GoqlCode code, int start) =>
        code.Is(start, "skip") && code.Is(start + 1, "locked") ? start + 2
        : code.Is(start, "nowait") ? start + 1
        : start;
}

/// <summary>A row lock as it was written before 121: <c>for update of a, b skip locked</c>.</summary>
/// <param name="Purpose">The word that takes the place of its strength.</param>
/// <param name="Names">The rows after <c>of</c>; none where it is that of <c>from</c>.</param>
/// <param name="Wait">What is written of its wait, with a space before it.</param>
/// <param name="End">The token after it.</param>
internal sealed record OldRowLock(string Purpose, List<string> Names, string Wait, int End)
{
    private static readonly (string[] Words, string Purpose)[] Strengths =
    [
        (["update"], "delete"),
        (["no", "key", "update"], "update"),
        (["share"], "read"),
        (["key", "share"], "keep"),
    ];

    public static OldRowLock? At(GoqlCode code, int start)
    {
        if (!code.Is(start, "for") || code.Is(start - 1, "."))
        {
            return null;
        }

        var (words, purpose) = Strengths.FirstOrDefault(x =>
            x.Words.Select((word, i) => code.Is(start + 1 + i, word)).All(y => y)
        );

        if (words is null)
        {
            return null;
        }

        var at = start + 1 + words.Length;
        var names = new List<string>();

        if (code.Is(at, "of") && code.Word(at + 1))
        {
            do
            {
                names.Add(code[at + 1].Value);
                at += 2;
            } while (code.Is(at, ",") && code.Word(at + 1));
        }

        var end = RowLock.EndOfWait(code, at);
        var wait = string.Concat(Enumerable.Range(at, end - at).Select(x => " " + code[x].Value));

        return new OldRowLock(purpose, names, wait, end);
    }
}

/// <summary>Writes the row lock of before as the one with the same lock in SQL (121).</summary>
internal static class RowLocksFile
{
    private static readonly ConversionMode OfMarkdown = new(
        IncludesMigrations: true,
        (x, notes, _, _) => Written(x, notes),
        (x, notes, _, _) => Written(x, notes),
        Written,
        Written,
        (x, notes, _) => WrittenInCSharp(x, notes)
    )
    {
        ReadsProse = true,
    };

    public static string Convert(string extension, string text, List<Note> notes)
    {
        if (!text.Contains("for", StringComparison.Ordinal))
        {
            return text;
        }

        return extension switch
        {
            ".cs" => WrittenInCSharp(text, notes),
            ".md" or ".txt" => MarkdownFile.Convert(text, notes, OfMarkdown),
            _ => Written(text, notes),
        };
    }

    private static string Written(string text, List<Note> notes) =>
        Edit.Apply(text, Edits(text, notes, ownLines: true));

    // A line break in a text of C# may have to be written as an escape, and two locks may stand on one line.
    private static string WrittenInCSharp(string text, List<Note> notes) =>
        CSharpFile.ConvertCalls(text, notes, (x, found) => Edits(x, found, ownLines: false));

    private static List<Edit> Edits(string text, List<Note> notes, bool ownLines)
    {
        var code = new GoqlCode(SqlBlocks.Blanked(text));
        var edits = new List<Edit>();

        for (var i = 0; i < code.Count; i++)
        {
            // Without a query around it, it may be a sentence, or SQL.
            if (OldRowLock.At(code, i) is not { } old || RowOfFrom(code, i) is not { } row)
            {
                continue;
            }

            var start = code[i].Start;
            var end = code[old.End - 1].End;

            if (HoldsComment(text, code, i, old.End))
            {
                notes.Add(
                    new Note(
                        Lines.NumberOf(text, start),
                        "left as it was: a comment stands inside the row lock; write 'lock … to …' by hand"
                    )
                );

                continue;
            }

            var names = old.Names.Count > 0 ? old.Names : [row];
            var locks = names.Select(x => $"lock {x} to {old.Purpose}{old.Wait}");
            var separator = ownLines ? SeparatorAt(text, start) : " ";
            edits.Add(new Edit(start, end, string.Join(separator, locks)));
            i = old.End - 1;
        }

        return edits;
    }

    // Each on a line of its own where the clause starts one.
    private static string SeparatorAt(string text, int start)
    {
        var line = Lines.StartOf(text, start);
        var indent = text[line..start];

        if (line == 0 || !string.IsNullOrWhiteSpace(indent))
        {
            return " ";
        }

        var lineEnd = text[..line].EndsWith("\r\n", StringComparison.Ordinal)
            ? "\r\n"
            : text[line - 1].ToString();

        return lineEnd + indent;
    }

    private static bool HoldsComment(string text, GoqlCode code, int start, int end) =>
        Enumerable
            .Range(start, end - start - 1)
            .Any(i => !string.IsNullOrWhiteSpace(text[code[i].End..code[i + 1].Start]));

    // The name of the rows of the query that the clause at the token is of, or null where it is of none.
    private static string? RowOfFrom(GoqlCode code, int clause)
    {
        var closed = 0;

        for (var i = clause - 1; i >= 0; i--)
        {
            if (code.Is(i, ")") || code.Is(i, "}") || code.Is(i, "]"))
            {
                closed++;
            }
            else if (code.Is(i, "(") || code.Is(i, "{") || code.Is(i, "["))
            {
                if (closed == 0)
                {
                    return null;
                }

                closed--;
            }
            else if (
                closed == 0
                && code.Is(i, "from")
                && !code.Is(i - 1, ".")
                && code.Word(i + 1)
                && code.Is(i + 2, "in")
            )
            {
                return code[i + 1].Value;
            }
        }

        return null;
    }
}

/// <summary>
/// Writes the path of a reference or of a collection (120) for each <c>join</c> whose <c>on</c> says it again. It is sure of
/// a comparison of every member of the key, each by <c>==</c>, and leaves the rest as it is: the build says what to write.
/// </summary>
internal static class JoinPathsFile
{
    public const string Option = "--join-paths";

    private static readonly string[] ClauseWords =
    [
        "where",
        "let",
        "join",
        "left",
        "group",
        "order",
        "skip",
        "take",
        "pick",
        "select",
        "for",
        "or",
        "also",
        "rules",
        "insert",
        "update",
        "delete",
        "returning",
    ];

    /// <summary>A mode of its own, as what a <c>join</c> says again is told by the entities of other files.</summary>
    /// <param name="around">The texts that declare what the one that is converted does not.</param>
    public static ConversionMode Mode(IReadOnlyList<string> around)
    {
        var relations = new DeclaredRelations(around);

        return new ConversionMode(
            IncludesMigrations: false,
            (x, notes, _, _) => Written(x, notes, relations),
            (x, _, _, _) => x,
            (x, notes) => Written(x, notes, relations),
            (x, notes) => Written(x, notes, relations),
            (x, notes, _) =>
                CSharpFile.ConvertCalls(x, notes, (text, found) => Edits(text, found, relations))
        )
        {
            ReadsProse = true,
        };
    }

    public static IReadOnlyList<string> TextsAround(string path, string extension, string text) =>
        extension switch
        {
            ".cs" => [.. CSharpFile.TextsOf(text)],
            ".md" or ".txt" => OneSyntaxFile.ExamplesOf(text),
            _ => SchemaFiles.TextsOfProject(path),
        };

    private static string Written(string text, List<Note> notes, DeclaredRelations around) =>
        Edit.Apply(text, Edits(text, notes, around));

    private static List<Edit> Edits(string text, List<Note> notes, DeclaredRelations around)
    {
        var code = new GoqlCode(SqlBlocks.Blanked(text));
        var relations = new DeclaredRelations([text], around);
        var rows = new Dictionary<string, RelatedEntity?>(StringComparer.Ordinal);
        var edits = new List<Edit>();

        for (var i = 0; i < code.Count; i++)
        {
            // The names of a unit are its own.
            if (code.Is(i, "query") || code.Is(i, "mutation") || code.Is(i, "view"))
            {
                rows.Clear();
            }

            // The 'update' and the 'delete' of a lock are no command, whose row would take the place of one that is read.
            if ((RowLock.At(code, i)?.End ?? OldRowLock.At(code, i)?.End) is { } afterLock)
            {
                i = afterLock - 1;

                continue;
            }

            if (code.Is(i - 1, ".") || !code.Word(i) || !code.Word(i + 1))
            {
                continue;
            }

            if (code.Is(i, "from") && code.Is(i + 2, "in"))
            {
                rows[code[i + 1].Value] = SourceAt(code, i + 3, rows, relations).Entity;
            }
            else if (code.Is(i, "update") || code.Is(i, "delete"))
            {
                var (entity, end) = SourceAt(code, i + 1, rows, relations);

                if (code.Word(end))
                {
                    rows[code[end].Value] = entity;
                }
            }
            else if (code.Is(i, "join") && code.Is(i + 2, "in"))
            {
                var (joined, end) = SourceAt(code, i + 3, rows, relations);

                if (joined is not null && code.Is(end, "on"))
                {
                    var join = new WrittenJoin(code[i + 1].Value, joined, i + 3, end);
                    edits.AddRange(EditsOf(text, code, join, rows, relations, notes));
                }

                rows[code[i + 1].Value] = joined;
            }
        }

        return edits;
    }

    /// <param name="Alias">The name of the row that is joined.</param>
    /// <param name="Entity">What it is of.</param>
    /// <param name="Source">The token that the source starts at.</param>
    /// <param name="On">The token <c>on</c>.</param>
    private sealed record WrittenJoin(string Alias, RelatedEntity Entity, int Source, int On);

    private static IEnumerable<Edit> EditsOf(
        string text,
        GoqlCode code,
        WrittenJoin join,
        Dictionary<string, RelatedEntity?> rows,
        DeclaredRelations relations,
        List<Note> notes
    )
    {
        // 'x in row.reference on …' is written as it is to be.
        if (rows.ContainsKey(code[join.Source].Value) && join.On > join.Source + 1)
        {
            return [];
        }

        var end = EndOfCondition(code, join.On + 1);
        var condition = WithoutParentheses(code, (join.On + 1, end));
        var parts = PartsOf(code, condition.Start, condition.End);

        if (parts.Count == 0)
        {
            return [];
        }

        var said = parts
            .Select(x => ComparedIn(code, WithoutParentheses(code, x), join.Alias))
            .ToList();

        if (RelationSaidBy(said, join.Entity, rows, relations) is not var (path, pairs))
        {
            return [];
        }

        var first = code[join.Source].Start;

        if (GoqlTokens.Of(text[first..code[end - 1].End]).Any(x => x.Kind == Lexeme.Comment))
        {
            notes.Add(
                new Note(
                    Lines.NumberOf(text, first),
                    $"the 'on' has a comment; write 'join {join.Alias} in {path}' by hand"
                )
            );

            return [];
        }

        var kept = parts.Where((_, i) => said[i] is not { } pair || !pairs.Contains(pair)).ToList();

        return EditsKeeping(code, parts, kept, (join.On, end))
            .Prepend(new Edit(first, code[join.On - 1].End, path));
    }

    // The one path that the comparisons say whole, or null where none or more than one may be meant.
    private static (string Path, List<Compared> Pairs)? RelationSaidBy(
        List<Compared?> said,
        RelatedEntity joined,
        Dictionary<string, RelatedEntity?> rows,
        DeclaredRelations relations
    )
    {
        var found = said.OfType<Compared>()
            .Select(x => x.Other)
            .SelectMany(x => PathsOf(x, joined, rows, relations))
            .DistinctBy(x => x.Path)
            .Where(x => x.Pairs.Count > 0 && x.Pairs.All(said.Contains))
            .Take(2)
            .ToList();

        return found.Count == 1 ? found[0] : null;
    }

    // Takes out the parts that do not stay with the parentheses around them all, and the 'on' where none does.
    private static IEnumerable<Edit> EditsKeeping(
        GoqlCode code,
        List<(int Start, int End)> parts,
        List<(int Start, int End)> kept,
        (int On, int End) clause
    )
    {
        var last = code[clause.End - 1].End;

        if (kept.Count == 0)
        {
            return [new Edit(code[clause.On - 1].End, last, string.Empty)];
        }

        var start = parts[0].Start;
        var withoutOpeningParentheses = new Edit(code[clause.On].End, code[start].Start, " ");

        // What goes before a part that stays takes the '&&' after it. What goes at the end is one edit, with the one before.
        var lastKept = kept[^1];

        var edits = parts
            .Except(kept)
            .Where(x => x.Start < lastKept.Start)
            .Select(x => new Edit(code[x.Start].Start, code[x.End + 1].Start, string.Empty))
            .Concat(start > clause.On + 1 ? [withoutOpeningParentheses] : []);

        return lastKept.End == clause.End
            ? edits
            : edits.Append(new Edit(code[lastKept.End - 1].End, last, string.Empty));
    }

    // The paths that a name leads through, and the references and collections of the rows there that are of the entity.
    private static IEnumerable<(string Path, List<Compared> Pairs)> PathsOf(
        string other,
        RelatedEntity joined,
        Dictionary<string, RelatedEntity?> rows,
        DeclaredRelations relations
    )
    {
        var names = other.Split('.');
        var path = names[0];
        var at = rows.GetValueOrDefault(path);

        for (var i = 1; at is not null; i++)
        {
            foreach (var relation in at.Relations)
            {
                // A reference holds the key of its row, and a collection of that row would have the row joined for nothing.
                if (
                    !(relation.IsCollection && i > 1)
                    && relations.TargetOf(at, relation) is { } target
                    && ReferenceEquals(target, joined)
                    && relations.PairsOf(at, relation, target) is { } pairs
                )
                {
                    yield return (
                        $"{path}.{relation.Name}",
                        [.. pairs.Select(x => new Compared(x.Joined, $"{path}.{x.Owner}"))]
                    );
                }
            }

            if (i >= names.Length || at.Find(names[i]) is not { IsCollection: false } step)
            {
                yield break;
            }

            at = relations.TargetOf(at, step);
            path += "." + names[i];
        }
    }

    /// <summary>A member of the joined row, and the path that it is compared with.</summary>
    private sealed record Compared(string Joined, string Other);

    private static Compared? ComparedIn(GoqlCode code, (int Start, int End) part, string alias)
    {
        var (left, middle) = PathAt(code, part.Start);

        if (!code.Is(middle, "=="))
        {
            return null;
        }

        var (right, end) = PathAt(code, middle + 1);

        if (end != part.End)
        {
            return null;
        }

        var start = alias + ".";

        return left.StartsWith(start, StringComparison.Ordinal)
            && !right.StartsWith(start, StringComparison.Ordinal)
                ? new Compared(left[start.Length..], right)
            : right.StartsWith(start, StringComparison.Ordinal)
            && !left.StartsWith(start, StringComparison.Ordinal)
                ? new Compared(right[start.Length..], left)
            : null;
    }

    // 'a.b?.c' as 'a.b.c', and the token after it; an empty path where there is none.
    private static (string Path, int End) PathAt(GoqlCode code, int i)
    {
        if (!code.Word(i))
        {
            return (string.Empty, i);
        }

        var path = code[i].Value;
        i++;

        while (true)
        {
            var dot = code.Is(i, "?") ? i + 1 : i;

            if (!code.Is(dot, ".") || !code.Word(dot + 1))
            {
                return (path, i);
            }

            path += "." + code[dot + 1].Value;
            i = dot + 2;
        }
    }

    private static (RelatedEntity? Entity, int End) SourceAt(
        GoqlCode code,
        int i,
        Dictionary<string, RelatedEntity?> rows,
        DeclaredRelations relations
    )
    {
        var (path, end) = PathAt(code, i);
        var names = path.Split('.');

        if (!rows.TryGetValue(names[0], out var at) || names.Length == 1)
        {
            var module = names.Length > 1 ? names[^2] : DeclaredRelations.ModuleAt(code, i);

            return (relations.Find(names[^1], module), end);
        }

        foreach (var name in names.Skip(1))
        {
            at = at?.Find(name) is { } step ? relations.TargetOf(at, step) : null;
        }

        return (at, end);
    }

    // Parentheses around the whole say nothing, as in the parser.
    private static (int Start, int End) WithoutParentheses(
        GoqlCode code,
        (int Start, int End) condition
    )
    {
        var (start, end) = condition;

        while (code.Is(start, "(") && After(code, start) == end)
        {
            start++;
            end--;
        }

        return (start, end);
    }

    private static List<(int Start, int End)> PartsOf(GoqlCode code, int start, int end)
    {
        var parts = new List<(int Start, int End)>();
        var first = start;

        for (var i = start; i < end; i = After(code, i))
        {
            if (code.Is(i, "||"))
            {
                return [];
            }

            if (code.Is(i, "&&"))
            {
                parts.Add((first, i));
                first = i + 1;
            }
        }

        parts.Add((first, end));

        return parts;
    }

    private static int EndOfCondition(GoqlCode code, int start)
    {
        var i = start;

        while (i < code.Count && !Closes(code, i) && !StartsClause(code, i, start))
        {
            i = After(code, i);
        }

        return i;
    }

    private static bool Closes(GoqlCode code, int i) =>
        code.Is(i, ")") || code.Is(i, "}") || code.Is(i, "]") || code.Is(i, ";");

    // A name may be that of a clause: an operator or a '.' is beside it, and a clause has neither.
    private static bool StartsClause(GoqlCode code, int i, int start) =>
        i > start
        && (ClauseWords.Any(x => code.Is(i, x)) || RowLock.At(code, i) is not null)
        && (code.Word(i - 1) || Closes(code, i - 1) || code[i - 1].Kind != Lexeme.Punctuation)
        && !code.Is(i - 1, "in");

    private static int After(GoqlCode code, int i)
    {
        var depth = 0;

        do
        {
            depth +=
                code.Is(i, "(") || code.Is(i, "[") || code.Is(i, "{") ? 1
                : Closes(code, i) && !code.Is(i, ";") ? -1
                : 0;

            i++;
        } while (depth > 0 && i < code.Count);

        return i;
    }
}

/// <summary>A reference or a collection that an entity declares.</summary>
/// <param name="Name">The member.</param>
/// <param name="Target">The name of what it is of, as it is written.</param>
/// <param name="IsCollection">Whether it is a collection.</param>
/// <param name="Owner">What <c>owner:</c> names.</param>
/// <param name="Key">The members that <c>by (…)</c> names, each with that of the owner that it shares, or null.</param>
internal sealed record DeclaredRelation(
    string Name,
    string Target,
    bool IsCollection,
    string? Owner,
    IReadOnlyList<(string Member, string? Shared)> Key
);

internal sealed class RelatedEntity(string module, string name)
{
    public string Module { get; } = module;

    public string Name { get; } = name;

    public List<string> Key { get; } = [];

    public List<string> Bases { get; } = [];

    public List<DeclaredRelation> Relations { get; } = [];

    public DeclaredRelation? Find(string member) => Relations.Find(x => x.Name == member);
}

/// <summary>The entities of some texts, and how each refers to the others (120).</summary>
internal sealed class DeclaredRelations
{
    private static readonly string[] Collections = ["Set", "List", "Bag", "Map"];

    private readonly List<RelatedEntity> _entities = [];
    private readonly Dictionary<string, string> _aliases = new(StringComparer.Ordinal);
    private readonly DeclaredRelations? _around;

    public DeclaredRelations(IReadOnlyList<string> texts, DeclaredRelations? around = null)
    {
        _around = around;

        foreach (var text in texts)
        {
            Read(new GoqlCode(SqlBlocks.Blanked(text)));
        }

        foreach (var entity in _entities)
        {
            foreach (var inherited in entity.Bases.Select(x => Find(x, entity.Module)))
            {
                entity.Relations.AddRange(
                    inherited?.Relations.Where(x => entity.Find(x.Name) is null).ToList() ?? []
                );

                if (entity.Key.Count == 0)
                {
                    entity.Key.AddRange(inherited?.Key ?? []);
                }
            }
        }
    }

    /// <summary>The module that the text is of at a token.</summary>
    public static string ModuleAt(GoqlCode code, int token)
    {
        for (var i = token; i >= 0; i--)
        {
            if (code.Is(i, "module") && code.Word(i + 1))
            {
                return code[i + 1].Value;
            }
        }

        return string.Empty;
    }

    /// <summary>The entity of that name, or null where none or more than one may be meant.</summary>
    public RelatedEntity? Find(string name, string module)
    {
        var meant = _aliases.GetValueOrDefault(name, name);
        var named = _entities.FindAll(x => x.Name == meant);

        return named.Count switch
        {
            0 => _around?.Find(meant, module),
            1 => named[0],
            _ => named.FindAll(x => x.Module == module) is [var own] ? own : null,
        };
    }

    public RelatedEntity? TargetOf(RelatedEntity owner, DeclaredRelation relation) =>
        Find(relation.Target, owner.Module);

    /// <summary>
    /// The members of the one that is joined and of its owner that are equal by the relation, or null where that is not sure.
    /// </summary>
    public List<(string Joined, string Owner)>? PairsOf(
        RelatedEntity owner,
        DeclaredRelation relation,
        RelatedEntity target
    )
    {
        if (!relation.IsCollection)
        {
            return KeyOf(relation, target);
        }

        var back = target.Relations.FindAll(x =>
            !x.IsCollection
            && (relation.Owner is null || relation.Owner == x.Name)
            && ReferenceEquals(TargetOf(target, x), owner)
        );

        return back.Count == 1 && KeyOf(back[0], owner) is { } key
            ? [.. key.Select(x => (x.Owner, x.Joined))]
            : null;
    }

    // Each member of the key of the target, with the path of the one that refers to it.
    private static List<(string Joined, string Owner)>? KeyOf(
        DeclaredRelation reference,
        RelatedEntity target
    ) =>
        reference.Key.Count > 0
            ? [.. reference.Key.Select(x => (x.Member, x.Shared ?? $"{reference.Name}.{x.Member}"))]
        : target.Key.Count > 0 ? [.. target.Key.Select(x => (x, $"{reference.Name}.{x}"))]
        : null;

    private void Read(GoqlCode code)
    {
        for (var i = 0; i < code.Count; i++)
        {
            if (code.Is(i, "alias") && code.Word(i + 1) && code.Is(i + 2, "=") && code.Word(i + 3))
            {
                _aliases[code[i + 1].Value] = WordAt(code, code.Is(i + 4, ".") ? i + 5 : i + 3);
            }

            if (!(code.Is(i, "entity") || code.Is(i, "trait")) || !code.Word(i + 1))
            {
                continue;
            }

            var open = i + 2;
            var entity = new RelatedEntity(ModuleAt(code, i), code[i + 1].Value);

            while (open < code.Count && !code.Is(open, "{"))
            {
                if (code.Is(open, "("))
                {
                    open = code.ClosingOf(open);
                }
                else if (code.Word(open) && !code.Is(open, "extending") && !code.Is(open - 1, "@"))
                {
                    entity.Bases.Add(code[open].Value);
                }

                open++;
            }

            var close = code.ClosingBraceOf(open);

            if (close < 0)
            {
                continue;
            }

            ReadMembers(code, open + 1, close, entity);
            _entities.Add(entity);
            i = close;
        }
    }

    private static void ReadMembers(GoqlCode code, int start, int end, RelatedEntity entity)
    {
        var member = string.Empty;

        for (var i = start; i < end; i++)
        {
            if (code.Is(i, "rules") && code.Is(i + 1, "{"))
            {
                ReadKey(code, i + 2, end, entity);

                return;
            }

            if (code.Is(i, "@") && code.Is(i + 1, "primary"))
            {
                entity.Key.Add(member);
            }

            if (code.Is(i, "(") || code.Is(i, "{"))
            {
                i = code.Is(i, "(") ? code.ClosingOf(i) : code.ClosingBraceOf(i);

                continue;
            }

            if (code.Word(i) && code.Is(i + 1, ":") && code.Word(i + 2))
            {
                member = code[i].Value;
                entity.Relations.Add(RelationAt(code, i));
                i += 2;
            }
        }
    }

    private static void ReadKey(GoqlCode code, int start, int end, RelatedEntity entity)
    {
        for (var i = start; i < end; i++)
        {
            if (code.Is(i, "primary") && code.Is(i + 1, "("))
            {
                var words = Enumerable.Range(i + 2, code.ClosingOf(i + 1) - i - 2).ToList();

                // A member of a reference, as 'room.id', is a key that is not read here.
                if (!words.Exists(x => code.Is(x, ".")))
                {
                    entity.Key.AddRange(words.Where(code.Word).Select(x => code[x].Value));
                }

                return;
            }
        }
    }

    // Of a member of any type: one of a value names no entity, so nothing is found by it.
    private static DeclaredRelation RelationAt(GoqlCode code, int name)
    {
        var type = name + 2;
        var isCollection = Collections.Any(x => code.Is(type, x)) && code.Is(type + 1, "<");

        if (isCollection)
        {
            type += 2;

            while (!code.Is(type + 1, ">") && type < code.Count)
            {
                type++;
            }
        }
        else if (code.Is(type + 1, ".") && code.Word(type + 2))
        {
            type += 2;
        }

        var after = type + (isCollection ? 2 : 1);

        return new DeclaredRelation(
            code[name].Value,
            OptionAt(code, after, "table") is null ? WordAt(code, type) : string.Empty,
            isCollection,
            isCollection ? OptionAt(code, after, "owner") : null,
            isCollection ? [] : KeyAt(code, code.Is(after, "?") ? after + 1 : after)
        );
    }

    // A text may end in the middle of a declaration, as an example of an error does.
    private static string WordAt(GoqlCode code, int i) =>
        code.Word(i) ? code[i].Value : string.Empty;

    private static string? OptionAt(GoqlCode code, int open, string option)
    {
        if (!code.Is(open, "("))
        {
            return null;
        }

        for (var i = open; i < code.ClosingOf(open); i++)
        {
            if (code.Is(i, option) && code.Is(i + 1, ":"))
            {
                return WordAt(code, i + 2);
            }
        }

        return null;
    }

    // 'by (room shared, number, code shared with room_code)'.
    private static List<(string Member, string? Shared)> KeyAt(GoqlCode code, int by)
    {
        var key = new List<(string Member, string? Shared)>();

        if (!code.Is(by, "by") || !code.Is(by + 1, "("))
        {
            return key;
        }

        var close = code.ClosingOf(by + 1);

        for (var i = by + 2; i < close; i++)
        {
            var member = code[i].Value;
            var isShared = code.Is(i + 1, "shared");
            var isNamed = isShared && code.Is(i + 2, "with");

            key.Add(
                (
                    member,
                    isNamed ? WordAt(code, i + 3)
                    : isShared ? member
                    : null
                )
            );

            while (i < close && !code.Is(i, ","))
            {
                i++;
            }
        }

        return key;
    }
}
