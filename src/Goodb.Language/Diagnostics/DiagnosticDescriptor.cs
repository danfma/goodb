namespace Goodb.SourceGeneration.Diagnostics;

/// <summary>What a diagnostic of one number says.</summary>
internal sealed record DiagnosticDescriptor
{
    /// <summary>Base URL of the diagnostic reference pages on the documentation site.</summary>
    public const string HelpLinkBase = "https://danfma.github.io/goodb/diagnostics/";

    // The parameters have Roslyn's names, which the descriptors are declared with.
    public DiagnosticDescriptor(
        string id,
        string title,
        string messageFormat,
        string category,
        DiagnosticSeverity defaultSeverity,
        bool isEnabledByDefault,
        string? description = null,
        string? helpLinkUri = null
    )
    {
        Id = id;
        Title = title;
        MessageFormat = messageFormat;
        Category = category;
        DefaultSeverity = defaultSeverity;
        IsEnabledByDefault = isEnabledByDefault;
        Description = description;
        HelpLinkUri = helpLinkUri ?? DefaultHelpLink(id);
    }

    public string Id { get; }

    public string Title { get; }

    public string MessageFormat { get; }

    public string Category { get; }

    public DiagnosticSeverity DefaultSeverity { get; }

    public bool IsEnabledByDefault { get; }

    public string? Description { get; }

    public string? HelpLinkUri { get; }

    private static string? DefaultHelpLink(string id) =>
        id.StartsWith("ORM", System.StringComparison.Ordinal) ? HelpLinkBase + id : null;
}
