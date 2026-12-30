namespace Goodb.SourceGeneration.Hovers;

/// <summary>What <c>as &lt;Type&gt;</c> over a <c>Json</c> value promises (089), as a hover says it.</summary>
internal static class JsonCastTelling
{
    public static string Of(string? type) =>
        type is null
            ? "Reads a value inside a Json document; always optional, returning null when the document is null, "
                + "a key is missing, an intermediate value is not an object, the value is JSON null, or the value "
                + "is of another type or out of range."
            : $"Reads a value inside a Json document as an optional {type}?; returns null when the document is null, "
                + "a key is missing, an intermediate value is not an object, the value is JSON null, or the value "
                + "is of another type or out of range.";

    /// <summary>What <c>value as Type</c> promises outside of a <c>Json</c> (092).</summary>
    public static string OfValue(string? type) =>
        $"Gives the value as {(type is null ? "another type" : $"a value of type {type}")}. It never fails: null stays "
        + "null, and a text that does not write a value of the type is null. No index of the column is used.";
}
