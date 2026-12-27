namespace Goodb.LanguageServer.Requests;

/// <summary>
/// A question that is answered while one types: over the text as it is now, with what the last analysis knows of the
/// project, which may be of an older text. It does not wait for the analysis of the last edit, and its answer is not
/// sent when the document is another by then. The source that it is given has the document that was asked about.
/// </summary>
internal interface ITypedTextQuestion : IDocumentQuestion;
