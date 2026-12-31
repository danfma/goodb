namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>
/// How a message names what the user wrote (085): a rule of an entity without <c>@</c>, and an annotation with it.
/// </summary>
internal static class RuleNaming
{
    /// <summary>Whether the annotation name is one of the entity-level rules that belong in <c>rules { … }</c>.</summary>
    public static bool IsEntityRule(string name) =>
        name
            is "primary"
                or "unique"
                or "check"
                or "index"
                or "policy"
                or AnnotationCatalog.NoOverlap;

    /// <summary>
    /// Whether what is read here has to be written in <c>rules</c> though it is not: it stands in the block with an
    /// <c>@</c>, or it is a rule of an entity that was left outside of it. Only the place where it is read tells.
    /// </summary>
    public static bool IsLeftOutsideRules(TokenStream tokens, string name) =>
        tokens.IsInRulesBlock || (tokens.OldRuleSite != OldRuleSite.None && IsEntityRule(name));

    /// <summary>Whether what is being read is a rule, or has to be written as one.</summary>
    public static bool IsNamedAsRule(TokenStream tokens, string name, bool isRule) =>
        isRule || IsLeftOutsideRules(tokens, name);

    /// <summary>What stands before <paramref name="name"/> where it is read: <c>@</c>, or nothing for a rule.</summary>
    public static string PrefixOf(TokenStream tokens, string name, bool isRule) =>
        PrefixOf(IsNamedAsRule(tokens, name, isRule));

    /// <summary>What stands before the name of what is read already.</summary>
    public static string PrefixOf(bool isNamedAsRule) => isNamedAsRule ? string.Empty : "@";

    /// <summary>The annotation or the rule as a message names it, such as <c>'check'</c> or <c>'@check'</c>.</summary>
    public static string Quoted(bool isNamedAsRule, string name) =>
        $"'{PrefixOf(isNamedAsRule)}{name}'";

    /// <summary>The same where it is being read.</summary>
    public static string Quoted(TokenStream tokens, string name, bool isRule) =>
        $"'{PrefixOf(tokens, name, isRule)}{name}'";
}
