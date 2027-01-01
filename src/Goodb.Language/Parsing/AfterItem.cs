namespace Goodb.SourceGeneration.Parsing;

/// <summary>What stands after an item, as <see cref="ItemEnd.After"/> says it (090).</summary>
internal enum AfterItem
{
    /// <summary>A <c>;</c>, on the line of the item or on a later one, which ends it.</summary>
    Semicolon,

    /// <summary>A new line, a <c>}</c> or the end of the file, which ends it.</summary>
    Ended,

    /// <summary>A comma between two items of a <c>{ … }</c> block (<c>ORM656</c>).</summary>
    Comma,

    /// <summary>The place that a completion is asked for, on the line of the item.</summary>
    Cursor,

    /// <summary>Anything else on the line of the item: another item that lacks its <c>;</c>, or what is not expected.</summary>
    SameLine,
}
