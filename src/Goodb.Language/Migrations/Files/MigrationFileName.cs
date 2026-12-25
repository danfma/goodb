using System.Globalization;
using System.Linq;

namespace Goodb.SourceGeneration.Migrations.Files;

/// <summary>What the name of a migration file says: <c>0002_add_email.goqm</c> (specs/031).</summary>
internal readonly record struct MigrationFileName
{
    public const string Extension = ".goqm";

    private const int FewestDigits = 4;

    private MigrationFileName(int number, MigrationName name, string label)
    {
        Number = number;
        Name = name;
        Label = label;
    }

    /// <summary>Its place in the order, from 1.</summary>
    public int Number { get; }

    public MigrationName Name { get; }

    /// <summary>The name of the file without the extension, as messages write it.</summary>
    public string Label { get; }

    /// <summary>What the file of <paramref name="path"/> is named, or null if that is not the name of a migration.</summary>
    public static MigrationFileName? From(string path)
    {
        var fileName = path.Split('/', '\\').Last();

        if (!fileName.EndsWith(Extension, System.StringComparison.Ordinal))
        {
            return null;
        }

        var label = fileName.Substring(0, fileName.Length - Extension.Length);
        var separator = label.IndexOf('_');

        return
            separator >= FewestDigits
            && int.TryParse(
                label.Substring(0, separator),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var number
            )
            && number > 0
            && MigrationName.From(label.Substring(separator + 1)) is { } name
            ? new MigrationFileName(number, name, label)
            : null;
    }
}
