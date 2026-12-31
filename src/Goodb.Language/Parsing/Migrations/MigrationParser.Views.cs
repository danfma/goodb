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
        var read = _units.ReadView(_tokens.Position, name.Name, name.Location);

        if (read.Query is not { } query)
        {
            _diagnostics.AddRange(read.Diagnostics);
            SkipRestOfBlock();

            return null;
        }

        _tokens.MoveTo(read.End);
        ExpectEnd();

        return new DeclareView(name, declared.Table, declared.Schema, query, isNew, location);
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
