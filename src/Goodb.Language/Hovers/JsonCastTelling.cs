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
}
