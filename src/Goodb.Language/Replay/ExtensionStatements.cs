using Goodb.SourceGeneration.Parsing.Migrations;

namespace Goodb.SourceGeneration.Replay;

/// <summary>The statements about extensions (043). Each gives whether it was applied.</summary>
internal static class ExtensionStatements
{
    public static bool Create(ReplayedMigration migration, CreateExtension statement)
    {
        var name = statement.Extension.Name;

        if (migration.Database.Extension(name) is { } there)
        {
            migration.Refuse(
                statement.Extension.Location,
                there.KeptSince is { } since
                    ? $"Extension '{name}' is kept since {since}; restore it, or drop it first."
                    : $"Extension '{name}' already exists."
            );

            return false;
        }

        migration.Database.SetExtension(new ReplayedExtension(name, statement.Schema));

        return true;
    }

    public static bool Alter(ReplayedMigration migration, AlterExtension statement)
    {
        if (Live(migration, statement) is not { } extension)
        {
            return false;
        }

        migration.Database.SetExtension(extension with { Schema = statement.Schema });

        return true;
    }

    public static bool Keep(ReplayedMigration migration, KeepExtension statement)
    {
        if (Live(migration, statement) is not { } extension)
        {
            return false;
        }

        migration.Database.SetExtension(extension with { KeptSince = migration.Label });

        return true;
    }

    public static bool Restore(ReplayedMigration migration, RestoreExtension statement)
    {
        var name = statement.Extension.Name;

        if (migration.Database.Extension(name) is not { KeptSince: not null } extension)
        {
            migration.Refuse(
                statement.Extension.Location,
                $"There is no kept extension '{name}' to restore."
            );

            return false;
        }

        migration.Database.SetExtension(extension with { KeptSince = null });

        return true;
    }

    public static bool Drop(ReplayedMigration migration, DropExtension statement)
    {
        var name = statement.Extension.Name;

        if (migration.Database.Extension(name) is null)
        {
            migration.Refuse(
                statement.Extension.Location,
                $"There is no extension '{name}' to drop."
            );

            return false;
        }

        migration.Database.RemoveExtension(name);

        return true;
    }

    private static ReplayedExtension? Live(
        ReplayedMigration migration,
        ExtensionStatement statement
    )
    {
        var name = statement.Extension.Name;
        var extension = migration.Database.Extension(name);

        if (extension is { KeptSince: null })
        {
            return extension;
        }

        migration.Refuse(
            statement.Extension.Location,
            extension?.KeptSince is { } since
                ? $"Extension '{name}' is kept since {since}; restore it first."
                : $"There is no extension '{name}'; 'create postgres::extension' makes it."
        );

        return null;
    }
}
