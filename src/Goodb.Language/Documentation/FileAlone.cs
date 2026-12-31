using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Documentation;

/// <summary>
/// One file as its parsers read it, without the rest of its project: what it declares and where. The units, which cost
/// the most to read, are read when they are asked for.
/// </summary>
internal sealed class FileAlone
{
    private readonly string _path;
    private readonly string _text;
    private readonly FileNames _names;
    private readonly ParserNames _said;
    private bool _hasUnits;

    private FileAlone(string path, string text, NamingConvention convention)
    {
        _path = path;
        _text = text;
        Index = new NameIndex(keepsDeclarations: true);
        Index.Read(path, text);

        var file = FileDeclarations.Read(path, text);
        _names = WithModulesItWrites(ProjectNames.Resolve([file]).Of(path), file);
        _said = new ParserNames(Index, path, file.ModuleName);
        SchemaReader.ReadBesideUnits(
            path,
            text,
            convention,
            TargetDatabase.Every,
            _names,
            FileImports.None,
            _said
        );
    }

    /// <summary>The names of the file and what declares each.</summary>
    public NameIndex Index { get; }

    public void ReadUnits()
    {
        if (!_hasUnits)
        {
            UnitParser.Parse(_path, _text, _names.Module, _said);
            _hasUnits = true;
        }
    }

    // A file that is read alone knows no other module, and without them 'module.Name' is read as no name. A type is
    // written with a capital, which a member of a row is not.
    private static FileNames WithModulesItWrites(FileNames names, FileDeclarations file)
    {
        var written = file
            .Mentions.Select(QualifiedTypeName.Parse)
            .Where(x => x.Module is not null && x.Name.Length > 0 && char.IsUpper(x.Name[0]))
            .Select(x => x.Module!);

        return names with
        {
            Module = names.Module with
            {
                Modules = new EquatableArray<string>([
                    .. names.Module.Modules.Concat(written).Distinct(),
                ]),
            },
        };
    }

    public static FileAlone Read(string path, string text, NamingConvention convention) =>
        new(path, text, convention);
}
