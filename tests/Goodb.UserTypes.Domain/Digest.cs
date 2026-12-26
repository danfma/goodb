namespace Goodb.UserTypes.Domain;

/// <summary>The digest of a file. It compares by its content, which an array does not.</summary>
public readonly record struct Digest
{
    private readonly string _hexadecimal;

    private Digest(string hexadecimal) => _hexadecimal = hexadecimal;

    public static Digest From(ReadOnlySpan<byte> content) => new(Convert.ToHexString(content));

    public byte[] ToBytes() => Convert.FromHexString(_hexadecimal);
}
