using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using static Goodb.Migrations.Changes.PostgreSql.ConstraintCatalog;
using static Goodb.PostgreSql.PostgreSqlText;

namespace Goodb.Migrations.Changes.PostgreSql;

/// <summary>The changes of constraints and foreign keys on PostgreSQL.</summary>
internal static class ConstraintSql
{
    private static readonly PostgreSqlRenderer Renderer = PostgreSqlRenderer.Instance;

    public static ChangeSql Add(AddConstraint change, StatementSource source)
    {
        var table = Renderer.QualifyTable(change.Table);
        var constraint = change.Constraint;

        return new ChangeSql(
            $"ALTER TABLE {table} ADD {Renderer.ConstraintDefinition(constraint)}",
            source,
            constraint.Kind == ConstraintIrKind.Unique
                ? RepeatedRows(table, constraint)
                : RowsOutside(table, constraint)
        );
    }

    public static ChangeSql Add(AddForeignKey change, StatementSource source)
    {
        var table = Renderer.QualifyTable(change.Table);

        return new ChangeSql(
            $"ALTER TABLE {table} ADD {Renderer.ForeignKeyDefinition(change.ForeignKey)}",
            source,
            Orphans(table, change.ForeignKey)
        );
    }

    public static ChangeSql Drop(DropConstraint change, StatementSource source)
    {
        var table = Renderer.QualifyTable(change.Table);
        var name = change.Constraint.Name;
        var drop = $"ALTER TABLE {table} DROP CONSTRAINT";

        if (change.OthersRemain)
        {
            return new ChangeSql($"{drop} IF EXISTS {Renderer.Quote(name)}", source);
        }

        if (change.Constraint.Kind != ConstraintIrKind.Unique)
        {
            return new ChangeSql($"{drop} {Renderer.Quote(name)}", source);
        }

        // An earlier version may have left the constraint under another name, or two of them. Each is dropped: one that
        // a foreign key depends on fails, and the removal is not recorded while the rule is in force.
        var sameColumns = $"{Of(table, 'u')} AND {IsOver(change.Constraint.Columns)}";

        var body =
            "DECLARE target name; BEGIN "
            + $"IF EXISTS (SELECT 1 {Of(table, 'u')} AND k.conname = {Literal(name)}::name) "
            + $"OR NOT EXISTS (SELECT 1 {sameColumns}) THEN {drop} {Renderer.Quote(name)}; END IF; "
            + $"FOR target IN SELECT k.conname {sameColumns} "
            + $"LOOP {ConstraintCatalog.Drop(table, "target")} END LOOP; END";

        return new ChangeSql(Block(body), source);
    }

    public static ChangeSql Drop(DropConstraintByName change, StatementSource source) =>
        new(
            $"ALTER TABLE {Renderer.QualifyTable(change.Table)} DROP CONSTRAINT IF EXISTS {Renderer.Quote(change.Name)}",
            source
        );

    public static ChangeSql Drop(DropForeignKey change, StatementSource source)
    {
        var table = Renderer.QualifyTable(change.Table);

        var body =
            "DECLARE target name; BEGIN "
            + $"FOR target IN SELECT k.conname {Of(table, 'f')} AND {IsForeignKey(change.ForeignKey)} "
            + $"LOOP {ConstraintCatalog.Drop(table, "target")} END LOOP; END";

        return new ChangeSql(Block(body), source);
    }

    public static ChangeSql Retime(RetimeForeignKey change, StatementSource source)
    {
        var table = Renderer.QualifyTable(change.Table);

        var options =
            change.Time == ForeignKeyCheckTime.Commit
                ? SqlDialectRendererBase.CheckTimeClause(change.Time).Trim()
                : "NOT DEFERRABLE";

        // Every key over the columns, as for a drop: one that was left would go on being checked at the other time.
        var body =
            "DECLARE target name; BEGIN "
            + $"FOR target IN SELECT k.conname {Of(table, 'f')} AND {IsForeignKey(change.ForeignKey)} "
            + $"LOOP {Alter(table, "target", options)} END LOOP; "
            + $"IF NOT FOUND THEN {RaiseMissing(table, change.ForeignKey)} END IF; END";

        return new ChangeSql(Block(body), source);
    }

    public static ChangeSql Rename(RenameConstraint change, StatementSource source)
    {
        var table = Renderer.QualifyTable(change.Table);
        var constraint = change.Constraint;
        var name = constraint.Name;

        return constraint.Kind switch
        {
            ConstraintIrKind.PrimaryKey => new ChangeSql(
                Block(Renaming(table, 'p', IsNamedOr(name, "TRUE"), name, change.Name)),
                source
            ),
            ConstraintIrKind.Unique => new ChangeSql(
                Block(RenamingUnique(table, constraint, change.Name)),
                source
            ),
            _ => new ChangeSql(
                $"ALTER TABLE {table} RENAME CONSTRAINT {Renderer.Quote(name)} TO {Renderer.Quote(change.Name)}",
                source
            ),
        };
    }

    public static ChangeSql Rename(RenameForeignKey change, StatementSource source) =>
        new(Block(RenamingForeignKey(change)), source);

    // Without a key over the columns nothing is renamed: the name alone may be that of another one.
    private static string RenamingForeignKey(RenameForeignKey change)
    {
        var table = Renderer.QualifyTable(change.Table);
        var (from, to) = (change.ForeignKey.Name, change.Name);

        return "DECLARE found name; BEGIN "
            + Found(table, 'f', IsForeignKey(change.ForeignKey), from, to)
            + $"IF found IS NULL THEN {RaiseMissing(table, change.ForeignKey)} END IF; "
            + $"IF found <> {Literal(to)}::name THEN {ConstraintCatalog.Rename(table, "found", to)} END IF; END";
    }

    private static string RaiseMissing(string table, ForeignKeyDef key)
    {
        var missing =
            $"{table} has no foreign key \"{key.Name}\" over the columns of its reference";

        return $"RAISE EXCEPTION USING ERRCODE = '42704', MESSAGE = {Literal(missing)};";
    }

    // Renames the constraint of the kind that 'isIt' finds, the one of the old name before any other. Nothing is run when
    // that one has the new name already, as in a database that was taken over.
    private static string Renaming(string table, char kind, string isIt, string from, string to) =>
        "DECLARE found name; BEGIN "
        + Finding(table, kind, isIt, from, to)
        + $"IF found <> {Literal(to)}::name THEN {ConstraintCatalog.Rename(table, "found", to)} END IF; END";

    // Of two over the same columns that an earlier version left, the one that has the new name already stays, and the
    // other is dropped.
    private static string RenamingUnique(string table, ConstraintDef constraint, string to)
    {
        var isOver = IsOver(constraint.Columns);
        var taken = $"SELECT 1 {Of(table, 'u')} AND {isOver} AND k.conname = {Literal(to)}::name";

        return "DECLARE found name; BEGIN "
            + Finding(table, 'u', IsNamedOr(constraint.Name, isOver), constraint.Name, to)
            + $"IF found <> {Literal(to)}::name THEN "
            + $"IF EXISTS ({taken}) THEN {ConstraintCatalog.Drop(table, "found")} "
            + $"ELSE {ConstraintCatalog.Rename(table, "found", to)} END IF; END IF; END";
    }

    private static string Finding(string table, char kind, string isIt, string from, string to) =>
        Found(table, kind, isIt, from, to)
        // With none of either, the statement fails and names the one it looked for.
        + $"found := coalesce(found, {Literal(from)}); ";

    private static string Found(string table, char kind, string isIt, string from, string to) =>
        $"SELECT k.conname INTO found {Of(table, kind)} AND {isIt} "
        + $"ORDER BY k.conname <> {Literal(from)}::name, k.conname <> {Literal(to)}::name, k.conname LIMIT 1; ";

    // By its columns and its target: a schema may give it a name that the database has for another one, which is not to
    // be touched. Only where no table has the name of the target is the name of the key looked at.
    private static string IsForeignKey(ForeignKeyDef key)
    {
        var target = $"to_regclass({Literal(Renderer.QualifyTable(key.References))})";

        return $"({Pairs([.. key.Columns.Select(x => (x.Column, x.Referenced))])} AND (k.confrelid = {target} "
            + $"OR ({target} IS NULL AND k.conname = {Literal(key.Name)}::name)))";
    }

    private static string IsNamedOr(string name, string isIt) =>
        $"(k.conname = {Literal(name)}::name OR ({isIt}))";

    private static RowsThatRefuse RowsOutside(string table, ConstraintDef constraint) =>
        new(
            "23514",
            $"{table} has rows that {Renderer.Quote(constraint.Name)} does not allow.",
            $"SELECT * FROM {table} WHERE NOT ({Renderer.CheckCondition(constraint)});"
        );

    private static RowsThatRefuse RepeatedRows(string table, ConstraintDef constraint)
    {
        var columns = string.Join(", ", constraint.Columns.Select(Renderer.Quote));

        var present = string.Join(
            " AND ",
            constraint.Columns.Select(x => Renderer.Quote(x) + " IS NOT NULL")
        );

        return new RowsThatRefuse(
            "23505",
            $"{table} has rows that repeat ({columns}), which has to be unique.",
            $"SELECT {columns}, count(*) FROM {table} WHERE {present} GROUP BY {columns} HAVING count(*) > 1;"
        );
    }

    private static RowsThatRefuse Orphans(string table, ForeignKeyDef foreignKey)
    {
        var columns = foreignKey
            .Columns.Select(x => (Renderer.Quote(x.Column), Renderer.Quote(x.Referenced)))
            .ToList();

        var referenced = Renderer.QualifyTable(foreignKey.References);
        var named = string.Join(", ", columns.Select(x => x.Item1));

        return new RowsThatRefuse(
            "23503",
            $"{table} has rows whose {named} matches no row of {referenced}.",
            OrphanedRows.Query(table, columns, referenced)
        );
    }
}
