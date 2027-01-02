using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Projects;
using Goodb.SourceGeneration.Schema;
using Goodb.SourceGeneration.Views;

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
        var (asked, expected) = AsWritten(question, offset);

        return
            asked.Items.Count > 0
            || expected.Any(x => x is ExpectedFunction or ExpectedWords { Words.Count: 0 })
            ? asked
            : AfterModule(question, offset) ?? asked;
    }

    // Where the parsers say nothing after 'module.', what the module declares of what may stand there unqualified.
    private static CompletionList? AfterModule(CompletionQuestion question, int offset)
    {
        if (ModuleBeforeCursor.At(question.Text, offset) is not { } before)
        {
            return null;
        }

        var subject = Read(question, new AskedCursor(offset));

        if (!subject.Files.Any(x => x.ModuleName == before.Module))
        {
            return null;
        }

        var (unqualified, expected) = AsWritten(
            question with
            {
                Text = before.Unqualified(question.Text),
            },
            offset
        );

        var taken = new HashSet<CompletionKind>(unqualified.Items.Select(x => x.Kind));
        var typeExpected = expected.OfType<ExpectedType>().FirstOrDefault();

        if (typeExpected is not null)
        {
            taken.UnionWith(TypeItems.AcceptedKinds(typeExpected, subject));
        }

        var isWritten = expected.OfType<ExpectedSource>().Any(x => x.IsWritten);
        var sessionType = expected.OfType<ExpectedTimeZone>().Any() ? "String" : null;

        return taken.Count == 0
            ? null
            : new CompletionList(
                [
                    .. ModuleItems
                        .Of(before.Module, taken, subject, typeExpected, isWritten)
                        .Concat(
                            taken.Contains(CompletionKind.SessionValue)
                                ? SessionItems.AfterModule(before.Module, sessionType, subject)
                                : []
                        )
                        .OrderBy(x => x.Label, System.StringComparer.Ordinal),
                ],
                new TextSpan(before.Word, offset - before.Word)
            );
    }

    // The expectations are kept so 'AfterModule' knows what a type place accepts even when every visible candidate is ambiguous.
    private static (CompletionList List, IReadOnlyList<Expectation> Expected) AsWritten(
        CompletionQuestion question,
        int offset
    )
    {
        var cursor = new AskedCursor(offset);
        var subject = Read(question, cursor);

        UnitParser.Parse(question.Path, question.Text, subject.Names, said: null, cursor);

        var items = cursor
            .Expected.SelectMany(x => ItemsOf(x, subject))
            .GroupBy(x => x.Label, System.StringComparer.Ordinal)
            .Select(x => x.OrderBy(i => i.Rank).First())
            .OrderBy(x => x.Rank)
            .ThenBy(x => x.Label, System.StringComparer.Ordinal)
            .ToList();

        var (start, length) = cursor.Word;

        var list = new CompletionList(
            items,
            cursor.Expected.Count == 0 ? new TextSpan(offset, 0) : new TextSpan(start, length)
        );

        return (list, cursor.Expected);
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
        var projectNames = ProjectNames.Resolve(declarations);
        var names = projectNames.Of(question.Path);
        var files = question.Project?.Files ?? [];

        var shared = ProjectDeclarations.Of([
            .. declarations.Select(x => new DeclaringFile(
                x.FilePath,
                x.FilePath == question.Path
                    ? question.Text
                    : question.TextOf(x.FilePath) ?? string.Empty,
                x,
                projectNames.Of(x.FilePath)
            )),
        ]);

        var read = SchemaReader.ReadBesideUnits(
            question.Path,
            question.Text,
            question.Settings.Naming,
            question.Settings.Database,
            names,
            shared.ImportsOf(NamingAll(current, declarations), names.Module),
            said: null,
            cursor
        );

        var schema = new SchemaLinker([
            .. files.Where(x => x.Path != question.Path).Select(x => x.Schema),
            read,
        ]).Linked(read, question.Settings.Naming, question.Settings.Database);

        var before = files.FirstOrDefault(x => x.Path == question.Path)?.Schema;

        List<SchemaModel> schemas =
        [
            .. files.Where(x => x.Path != question.Path).Select(x => x.Schema),
            // What is half written is an error, which withholds nothing from who completes it: a view (099) has its members
            // by the entities of its file.
            WithWhatWasLost(schema, before) with
            {
                Diagnostics = new EquatableArray<DiagnosticInfo>([]),
            },
        ];

        var entities = EntitiesWithViews.Of(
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

    // What may be written is more than what is: the file is read as one that names all that the project declares.
    private static FileDeclarations NamingAll(
        FileDeclarations file,
        IReadOnlyList<FileDeclarations> declarations
    ) =>
        file with
        {
            Mentions = new EquatableArray<string>([
                .. file.Mentions.Union(
                    declarations.SelectMany(x => x.Named).Select(x => x.Name),
                    System.StringComparer.Ordinal
                ),
            ]),
        };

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
    )
    {
        if (subject.IsDeclaredNonValueType(DefaultReferenceTypeOf(expectation)))
        {
            return [];
        }

        return expectation switch
        {
            ExpectedWords words => UnitItems.Words(words.Words),
            ExpectedArgumentLabel argument => UnitItems.ArgumentLabel(argument),
            ExpectedAtomicMode => UnitItems.AtomicModes(),
            ExpectedNull missing => RowMemberItems.Null(missing, subject),
            ExpectedRowLock words => RowLockItems.Words(words, subject),
            ExpectedLockedRow row => RowLockItems.Rows(row, subject),
            ExpectedType type => TypeItems.At(type, subject),
            ExpectedBase bases => SchemaItems.Bases(bases, subject),
            ExpectedAnnotation annotation => SchemaItems.Annotations(annotation),
            ExpectedOption option => SchemaItems.Options(option, subject),
            ExpectedPolicyCommand => SchemaItems.PolicyCommands(),
            ExpectedPolicyForce => SchemaItems.PolicyForce(),
            ExpectedColumnTypeForce => SchemaItems.ColumnTypeForce(),
            ExpectedWhenDeleted => SchemaItems.WhenDeleted(),
            ExpectedCheckLanguage language => SchemaItems.CheckLanguages(language),
            ExpectedIndexAccessMethod => SchemaItems.IndexAccessMethods(),
            ExpectedReadSource => SchemaItems.ReadSources(subject),
            ExpectedReadValue value => SchemaItems.ReadValueMembers(value, subject),
            ExpectedSessionValue session => SessionItems.Of(session, subject),
            ExpectedReferenceKeyPart keyPart => ReferenceKeyPartItems.Of(keyPart, subject),
            ExpectedMemberName member => SchemaItems.MemberNames(member, subject),
            ExpectedSource source => UnitItems.Sources(source, subject),
            ExpectedMember member => MembersOf(member, subject),
            ExpectedJsonCast jsonCast => UnitItems.JsonCast(jsonCast, subject),
            ExpectedTimeZone zone => UnitItems.TimeZones(zone, subject),
            ExpectedJsonValueType => UnitItems.JsonValueTypes(),
            ExpectedCastType cast => UnitItems.CastTypes(cast, subject),
            ExpectedValue value => UnitItems.Values(value, subject),
            ExpectedAggregateArgument aggregate => UnitItems.AggregateArguments(aggregate, subject),
            ExpectedRecordList lists => UnitItems.RecordLists(lists),
            ExpectedFunction function => FunctionItems
                .Functions(function, subject)
                .Concat(SessionItems.AfterModuleOfDefault(function, subject)),
            ExpectedCommandCall => FunctionItems.Commands(subject),
            ExpectedShapeMember shape => UnitItems.ShapeMembers(shape, subject),
            ExpectedRowMember row => RowMemberItems.RowMembers(row, subject),
            ExpectedReferenceAssignmentPart part => RowMemberItems.ReferenceParts(part, subject),
            ExpectedInsertBody body => RowMemberItems.InsertBody(body, subject),
            _ => [],
        };
    }

    private static string? DefaultReferenceTypeOf(Expectation expectation) =>
        expectation switch
        {
            ExpectedMemberName member => member.DefaultReferenceType,
            ExpectedSessionValue session => session.DefaultReferenceType,
            ExpectedFunction function => function.DefaultReferenceType,
            _ => null,
        };

    private static IEnumerable<Completion> MembersOfTheRowAlone(
        Expression receiver,
        ScopeTypes types,
        CompletionSubject subject
    ) =>
        receiver is NameExpression path && types.HeldAt(path) is { } held
            ? held switch
            {
                ReceiverType.OfRow row => MemberItems
                    .Properties(row.Entity, subject)
                    .Concat(MemberItems.ToOneReferences(row.Entity, subject))
                    .Concat(MemberItems.Computed(row.Entity, subject)),
                ReceiverType.OfKey key => MemberItems.Of(key, subject),
                _ => [],
            }
        // A part of a value, as the year of a date, unless the value is of another row.
        : receiver is not NameExpression { Segments.Count: > 2 }
        && types.Of(receiver) is ReceiverType.OfValue value
            ? MemberItems.Of(value, subject)
        : [];

    private static IEnumerable<Completion> MembersOf(
        ExpectedMember expected,
        CompletionSubject subject
    )
    {
        var types = new ScopeTypes(expected.Scope, subject.Catalog, subject.Module);

        if (expected.IsOfTheRowAlone)
        {
            return MembersOfTheRowAlone(expected.Receiver, types, subject);
        }

        var receiver = types.Of(expected.Receiver);

        if (
            expected is { ArgumentOf: { } kind, Receiver: NameExpression path }
            && AggregateFunctions.ShapeOf(kind).AcceptsEach
        )
        {
            return EachItems.After(path, receiver, kind, types, subject);
        }

        if (expected.IsOfJoin)
        {
            return receiver is ReceiverType.OfRow joined
                ? MemberItems.Joined(joined.Entity, subject)
                : [];
        }

        // Only what leads to a collection of rows is on the way to a source.
        return !expected.IsOfSource
                ? UnitItems.WithoutOtherTime(
                    MemberItems
                        .Of(receiver, subject)
                        .Where(x =>
                            !expected.Taken.Contains(x.Label) || MemberItems.GoesOn(x, subject)
                        ),
                    types.ValueTypeOf(expected.ComparedWith)
                )
            : receiver is ReceiverType.OfRow row ? MemberItems.StepsToRows(row.Entity, subject)
            : [];
    }
}
