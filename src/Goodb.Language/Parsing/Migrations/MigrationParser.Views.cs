using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing.Annotations;

namespace Goodb.SourceGeneration.Parsing.Migrations;

// The statements about views (099), whose query the parser of units reads over the tokens of this one.
internal sealed partial class MigrationParser
{
    // annotations "view" Name "{" query "}"
    private DeclareView? ReadView(
        IReadOnlyList<Annotation> annotations,
        LocationInfo location,
        bool isNew
    )
    {
        _tokens.Advance(); // 'view'

        if (ReadEntityName("a view") is not { } name)
        {
            return null;
        }

        var declared = DeclarationAnnotations.Read(
            _tokens,
            annotations,
            new AnnotationTarget(DeclarationKind.View, name.Name)
        );

        _units ??= UnitParser.OverMigration(_tokens.FilePath, _text, _tokens.Tokens);

        var read = _units.ReadView(
            _tokens.Position,
            name.Name,
            name.Location,
            declared.IsMaterialized
        );

        if (read.Query is not { } query)
        {
            _diagnostics.AddRange(read.Diagnostics);
            SkipRestOfBlock();

            return null;
        }

        var indexes = ViewRulesBlock.ReadPast(_tokens, name.Name, declared.IsMaterialized);
        _tokens.MoveTo(read.End);
        ExpectEnd();

        return new DeclareView(name, declared.Table, declared.Schema, query, isNew, location)
        {
            MayCallDistinct = read.MayCallDistinct,
            QueryCallingDistinct = read.QueryCallingDistinct,
            IsMaterialized = declared.IsMaterialized,
            Indexes = indexes,
        };
    }

    private DeclareView? ReadAdoptedView(
        IReadOnlyList<Annotation> annotations,
        LocationInfo location
    ) =>
        ReadView(annotations, location, isNew: false) is { } view
            ? view with
            {
                IsAdopted = true,
            }
            : null;

    // annotations "view" Name "{" members "}", which declares the columns that the project reads.
    private CreateEntity? ReadExternalView(
        IReadOnlyList<Annotation> annotations,
        LocationInfo location
    )
    {
        _tokens.Advance(); // 'view'

        if (ReadEntityName("a view") is not { } name)
        {
            return null;
        }

        var declared = DeclarationAnnotations.Read(
            _tokens,
            annotations,
            new AnnotationTarget(DeclarationKind.View, name.Name) { IsExternal = true }
        );

        var bodyAt = _tokens.Position;

        if (!_tokens.Expect(TokenKind.LeftBrace, "'{' to open the view body"))
        {
            SkipRestOfBlock();

            return null;
        }

        var (members, _) = ReadCreatedMembers(name.Name);
        ExpectClosingBrace("the view body");

        ExternalViewRules.RefuseBody(
            _tokens,
            name.Name,
            bodyAt,
            members.Select(x => x.Parsed).OfType<ReferenceMember>().Select(x => x.Reference)
        );

        return new CreateEntity(
            name,
            declared.Table,
            declared.Schema,
            new EquatableArray<ConstraintModel>([]),
            new EquatableArray<MigrationMember>([.. members]),
            location,
            EntityOrigin.External
        )
        {
            IsView = true,
        };
    }

    private DropView? ReadDroppedView(LocationInfo location)
    {
        _tokens.Advance(); // 'view'

        if (ReadEntityName("a view") is not { } name)
        {
            return null;
        }

        ExpectEnd();

        return new DropView(name, location);
    }
}
