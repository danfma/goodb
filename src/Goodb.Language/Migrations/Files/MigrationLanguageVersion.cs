using System.Globalization;

namespace Goodb.SourceGeneration.Migrations.Files;

/// <summary>
/// The version of the language that a migration is written in, which its line of the lock ends with (specs/031). A file
/// keeps its version for ever, so every one up to <see cref="Current"/> is read.
/// </summary>
internal readonly record struct MigrationLanguageVersion
{
    private MigrationLanguageVersion(int number) => Number = number;

    /// <summary>The one that new migrations are written in, and the last that this Goodb reads.</summary>
    public static MigrationLanguageVersion Current { get; } = new(1);

    public int Number { get; }

    public bool IsKnown => Number <= Current.Number;

    /// <summary>The version that <paramref name="written"/> writes, known here or not; null if it is none.</summary>
    public static MigrationLanguageVersion? From(string written) =>
        int.TryParse(written, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
        && number > 0
        && written[0] != '0'
            ? new MigrationLanguageVersion(number)
            : null;

    public override string ToString() => Number.ToString(CultureInfo.InvariantCulture);

    public static implicit operator int(MigrationLanguageVersion self) => self.Number;
}
