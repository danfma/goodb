using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Goodb.SourceGeneration.Migrations.Files;

/// <summary>
/// The hash of a migration (specs/031): SHA-256 of the UTF-8 of its text, without a byte order mark and with LF for
/// CRLF, so that a checkout on another system has the same one. Comments count.
/// </summary>
internal readonly record struct MigrationHash
{
    private const string Prefix = "sha256:";
    private const int Digits = 64;

    private MigrationHash(string value) => Value = value;

    /// <summary>As the lock and the history write it: <c>sha256:</c> and 64 lower-case digits.</summary>
    public string Value { get; }

    public static MigrationHash Of(string content)
    {
        var withoutMark =
            content.Length > 0 && content[0] == '\uFEFF' ? content.Substring(1) : content;

        var bytes = Encoding.UTF8.GetBytes(withoutMark.Replace("\r\n", "\n"));

#pragma warning disable CA1850 // netstandard2.0, where the generator compiles this too, has no HashData.
        using var sha256 = SHA256.Create();
        var digest = sha256.ComputeHash(bytes);
#pragma warning restore CA1850

        var hash = new StringBuilder(Prefix, Prefix.Length + Digits);

        foreach (var value in digest)
        {
            hash.Append(value.ToString("x2", CultureInfo.InvariantCulture));
        }

        return new MigrationHash(hash.ToString());
    }

    /// <summary>The hash that <paramref name="written"/> writes, or null if it is not one.</summary>
    public static MigrationHash? From(string written) =>
        written.Length == Prefix.Length + Digits
        && written.StartsWith(Prefix, System.StringComparison.Ordinal)
        && written.Skip(Prefix.Length).All(x => x is >= '0' and <= '9' or >= 'a' and <= 'f')
            ? new MigrationHash(written)
            : null;

    public override string ToString() => Value;

    public static implicit operator string(MigrationHash self) => self.Value;
}
