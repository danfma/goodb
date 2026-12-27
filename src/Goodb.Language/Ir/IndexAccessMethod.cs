using System.Collections.Generic;

namespace Goodb.SourceGeneration.Ir;

/// <summary>An access method of PostgreSQL that <c>using:</c> takes (063).</summary>
internal readonly record struct IndexAccessMethod
{
    private static readonly string[] Names = ["btree", "hash", "gin", "gist", "brin"];

    private IndexAccessMethod(string value) => Value = value;

    public string Value { get; }

    /// <summary>The names that <c>using:</c> takes.</summary>
    public static IReadOnlyList<string> All => Names;

    public static bool Exists(string text) => System.Array.IndexOf(Names, text) >= 0;

    public static IndexAccessMethod From(string text) =>
        Exists(text)
            ? new IndexAccessMethod(text)
            : throw new System.ArgumentException($"'{text}' is no access method.", nameof(text));

    public static implicit operator string(IndexAccessMethod self) => self.Value;
}
