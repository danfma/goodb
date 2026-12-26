namespace Goodb.LanguageServer.Documents;

/// <summary>One edit of a document.</summary>
/// <param name="Range">What is replaced; <see langword="null"/> for the whole text.</param>
/// <param name="Text">What it is replaced with.</param>
internal sealed record ContentChange(TextRange? Range, string Text);
