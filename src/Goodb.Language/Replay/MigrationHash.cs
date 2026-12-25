using System.Security.Cryptography;
using System.Text;

namespace Goodb.SourceGeneration.Replay;

/// <summary>
/// The hash of a migration (specs/031): SHA-256 of the UTF-8 of its text, without a byte order mark and with LF for
/// CRLF, so that a checkout on another system has the same one. Comments count.
/// </summary>
internal static class MigrationHash
{
    public const string Prefix = "sha256:";

    public const int Digits = 64;

    public static string Of(string text)
    {
        var withoutMark = text.Length > 0 && text[0] == '\uFEFF' ? text.Substring(1) : text;
        var bytes = Encoding.UTF8.GetBytes(withoutMark.Replace("\r\n", "\n"));

#pragma warning disable CA1850 // netstandard2.0, where the generator compiles this too, has no HashData.
        using var sha256 = SHA256.Create();
        var digest = sha256.ComputeHash(bytes);
#pragma warning restore CA1850

        var hash = new StringBuilder(Prefix, Prefix.Length + Digits);

        foreach (var value in digest)
        {
            hash.Append(value.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
        }

        return hash.ToString();
    }
}
