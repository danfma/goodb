using System.Linq;

namespace Goodb.SourceGeneration.Migrations.Files;

/// <summary>The name of a migration, without its number: <c>a-z</c>, <c>0-9</c> and <c>_</c> (specs/031).</summary>
internal readonly record struct MigrationName
{
    private MigrationName(string value) => Value = value;

    public string Value { get; }

    public static MigrationName? From(string text) =>
        text.Length > 0 && text.All(x => x is >= 'a' and <= 'z' or >= '0' and <= '9' or '_')
            ? new MigrationName(text)
            : null;

    public override string ToString() => Value;

    public static implicit operator string(MigrationName self) => self.Value;
}
