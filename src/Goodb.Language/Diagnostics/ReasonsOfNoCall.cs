using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Diagnostics;

/// <summary>Why a function is not called in a place (<c>ORM374</c>).</summary>
internal static class ReasonsOfNoCall
{
    /// <summary>Of a definition that the database computes again when it wants (042).</summary>
    public const string MayChange =
        "the database asks there for what the declaration of a function does not say, that it gives the same result every time";

    /// <summary>Of a function of the language in a rule of an entity (105).</summary>
    public const string ReadsMembersAsTheyAre =
        "a rule of an entity compares its members as they are, and computes nothing of a text or of a map";

    /// <summary>Of a computed member (106) in a rule of an entity, which the database keeps.</summary>
    public const string RuleKeepsNoBody =
        "its body is written in GoodbQL, and a change of it would change the rule with no migration that says so; name the members that it reads, or write the expression where the rule takes one";

    /// <summary>Of a computed member (106) that an assignment would write.</summary>
    public const string NothingHoldsIt =
        "an 'extension' computes it, so no column holds it; write the members that its body reads";

    /// <summary>Of a computed member (106) after <c>returning</c>.</summary>
    public const string ReturningTakesWhatIsHeld =
        "a 'returning' gives members as the row holds them; compute it in C#, or in a query that reads the row";

    /// <summary>Of a function that is declared without a type, where a value is asked for (110).</summary>
    public const string GivesNoValue =
        "it is declared without a type, so it gives nothing; write the type if the database gives a value, or call it alone in a mutation";

    /// <summary>Of a function that gives a value, alone in a mutation (110).</summary>
    public const string ValueNotRead =
        "nothing would read its value; use it, or declare the function without a type where it does not matter";

    /// <summary>Of a function of the language, or one with a body, alone in a mutation (110).</summary>
    public const string OnlyComputes =
        "it only computes, so alone it does nothing; remove the call";

    /// <summary>Of a function that gives nothing, where a <c>with</c> would hold its value (110).</summary>
    public const string NothingToHold = "it gives nothing to hold; write the call without 'with'";

    /// <summary>Of a function that gives a value, as the command of a <c>with</c> (110).</summary>
    public const string HeldByNoCommand =
        "a 'with' holds what a command gives; write the call where its value is used";

    /// <summary>Of a function that a data statement of a migration calls and nothing there declares (110).</summary>
    public const string NotDeclaredInAMigration =
        "write 'create function' before it if it gives a value, and call it in a 'sql' block if it gives nothing";

    /// <summary>Of a function alone in a migration (110).</summary>
    public const string InAMigration = "a migration calls a function in a 'sql' block";

    /// <summary>Of a function alone in a query (110).</summary>
    public const string QueryOnlyReads = "a query only reads; call it in a mutation";

    /// <summary>What to write where a function that follows the rules of the time zones is not taken (109).</summary>
    public const string StoreTheInstant = "store the instant in a member";

    /// <summary>Of a view, for a function that is written in GoodbQL (103).</summary>
    public const string ViewKeepsNoBody =
        "its body is written in GoodbQL, and a change of it would change the view with no migration that says so; write the expression in the view";

    /// <summary>Of any function in a <c>check</c> but those that it takes (124, 126).</summary>
    public static string NotTakenInCheck { get; } =
        $"a check takes {LanguageFunctions.NamesTakenInCheck} of the language, and no other function";

    /// <summary>
    /// Of a function that a <c>check</c> does not take (124). One with the name of a function of the language that a check
    /// takes is that of the module, which hides it.
    /// </summary>
    /// <param name="name">The name that is called.</param>
    public static string InCheck(string name) =>
        LanguageFunctions.Find(name) is { IsTakenInCheck: true }
            ? HidesOneOfCheck(name)
            : NotTakenInCheck;

    private static string HidesOneOfCheck(string name) =>
        $"it is the function that the module declares, and a check calls none of those; that of the language is '{LanguageFunctions.Library}.{name}(…)'";

    /// <summary>
    /// Of a function in a rule of the schema, where its result would change with the rules of the time zones (109).
    /// </summary>
    /// <param name="written">The function as it is written.</param>
    public static string RulesOfZonesChange(string written) =>
        $"'{written}' is not taken in a rule of the schema, as a check, a policy or an index; {StoreTheInstant}";
}
