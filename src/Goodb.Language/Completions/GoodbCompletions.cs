using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Projects;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Completions;

/// <summary>The text that is asked about, and what was last known of its project.</summary>
/// <param name="Path">The file.</param>
/// <param name="Text">Its text as it is now.</param>
/// <param name="Settings">What the build would say of the project.</param>
/// <param name="Project">The last check of the project, which may be of an older text of the file; or none.</param>
/// <param name="TextOf">The text of a file of the project, as that check read it.</param>
internal sealed record CompletionQuestion(
    string Path,
    string Text,
    ProjectSettings Settings,
    CheckedProject? Project,
    System.Func<string, string?> TextOf
)
{
    /// <summary>The comments read so far, which one who asks again keeps.</summary>
    public DeclarationComments Comments { get; init; } = new();
}

/// <summary>
/// Says what may be written at a place of a <c>.goql</c> file. The parsers of the language say what they expect there; no
/// rule is written here that they or the validator do not read.
/// </summary>
internal static class GoodbCompletions
{
    public static CompletionList At(CompletionQuestion question, int offset)
    {
        var cursor = new AskedCursor(offset);
        var subject = Read(question, cursor);

        UnitParser.Parse(question.Path, question.Text, subject.Names, said: null, cursor);

        // After 'session::' nothing but a name of a value may be written, whatever else would take the whole.
        var named = cursor
            .Expected.Where(x => x is ExpectedSessionValue { IsAfterPrefix: true })
            .ToList();

        var items = (named.Count > 0 ? named : cursor.Expected)
            .SelectMany(x => ItemsOf(x, subject))
            .GroupBy(x => x.Label, System.StringComparer.Ordinal)
            .Select(x => x.OrderBy(i => i.Rank).First())
            .OrderBy(x => x.Rank)
            .ThenBy(x => x.Label, System.StringComparer.Ordinal)
            .ToList();

        var (start, length) = cursor.Word;

        return new CompletionList(
            items,
            cursor.Expected.Count == 0 ? new TextSpan(offset, 0) : new TextSpan(start, length)
        );
    }

    // The schema of the file as it is now, beside what the other files declared when they were last checked. A declaration
    // that the half-written text loses is taken from that check too.
    private static CompletionSubject Read(CompletionQuestion question, AskedCursor cursor)
    {
        var current = FileDeclarations.Read(question.Path, question.Text);

        var others = question.Project is { } project
            ? project.Declarations.Where(x => x.FilePath != question.Path).ToList()
            : [];

        List<FileDeclarations> declarations = [.. others, current];
        var names = ProjectNames.Resolve(declarations).Of(question.Path);

        var schema = SchemaReader.ReadBesideUnits(
            question.Path,
            question.Text,
            question.Settings.Naming,
            names,
            said: null,
            cursor
        );

        var files = question.Project?.Files ?? [];
        var before = files.FirstOrDefault(x => x.Path == question.Path)?.Schema;

        List<SchemaModel> schemas =
        [
            .. files.Where(x => x.Path != question.Path).Select(x => x.Schema),
            WithWhatWasLost(schema, before),
        ];

        var entities = new ProjectEntities(
            EntityDeclarations.FirstOfEach(schemas).ToList(),
            question.Settings
        );

        return new CompletionSubject(
            entities,
            names.Module,
            current.ModuleName,
            question.Path,
            declarations,
            x => x == question.Path ? question.Text : question.TextOf(x),
            question.Comments
        );
    }

    private static SchemaModel WithWhatWasLost(SchemaModel now, SchemaModel? before)
    {
        if (before is null)
        {
            return now;
        }

        var declared = new HashSet<string>(
            now.Entities.Select(x => x.Name),
            System.StringComparer.Ordinal
        );

        var lost = before.Entities.Where(x => !declared.Contains(x.Name)).ToList();

        return lost.Count == 0
            ? now
            : now with
            {
                Entities = new EquatableArray<EntityModel>([.. now.Entities, .. lost]),
            };
    }

    private static IEnumerable<Completion> ItemsOf(
        Expectation expectation,
        CompletionSubject subject
    ) =>
        expectation switch
        {
            ExpectedWords words => words.Words.Select(x => new Completion(x, CompletionKind.Keyword)
            {
                Rank = CompletionRank.Word,
            }),
            ExpectedType type => TypeItems.At(type, subject),
            ExpectedBase bases => SchemaItems.Bases(bases),
            ExpectedAnnotation annotation => SchemaItems.Annotations(annotation),
            ExpectedOption option => SchemaItems.Options(option),
            ExpectedReadSource => SchemaItems.ReadSources(subject),
            ExpectedReadValue value => SchemaItems.ReadValueMembers(value, subject),
            ExpectedSessionValue session => SessionItems.Of(session, subject),
            ExpectedSharedPart shared => SharedPartItems.Of(shared, subject),
            ExpectedMemberName member => SchemaItems.MemberNames(member, subject),
            ExpectedSource source => UnitItems.Sources(source, subject),
            ExpectedMember member => MemberItems
                .Of(
                    new ScopeTypes(member.Scope, subject.Catalog, subject.Module).Of(
                        member.Receiver
                    ),
                    subject
                )
                // Only what refers to rows leads to a collection of them.
                .Where(x => !member.IsOfSource || x.Kind == CompletionKind.Reference),
            ExpectedValue value => UnitItems.Values(value, subject),
            ExpectedFunction function => FunctionItems.Functions(function.Module, subject),
            ExpectedShapeMember shape => UnitItems.ShapeMembers(shape, subject),
            ExpectedRowMember row => RowMemberItems.RowMembers(row, subject),
            ExpectedInsertBody body => RowMemberItems.InsertBody(body, subject),
            _ => [],
        };
}
