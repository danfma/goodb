namespace Goodb.Migrations.Applying.PostgreSql;

/// <summary>Whether PostgreSQL takes the view of the migrations in the place of the one that is there.</summary>
internal enum ViewReplacement
{
    Taken,

    /// <summary>The columns are others.</summary>
    Refused,

    /// <summary>Nobody compared the columns.</summary>
    NotKnown,
}
