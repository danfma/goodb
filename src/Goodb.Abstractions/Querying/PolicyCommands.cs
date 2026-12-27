namespace Goodb.Abstractions.Querying;

/// <summary>The commands of a database that a policy is for, or that a statement runs on a table (069).</summary>
[Flags]
public enum PolicyCommands
{
    /// <summary>No command.</summary>
    None = 0,

    /// <summary>To read rows.</summary>
    Select = 1,

    /// <summary>To add rows.</summary>
    Insert = 2,

    /// <summary>To change rows, and to lock them.</summary>
    Update = 4,

    /// <summary>To remove rows.</summary>
    Delete = 8,

    /// <summary>Every command.</summary>
    All = Select | Insert | Update | Delete,
}
