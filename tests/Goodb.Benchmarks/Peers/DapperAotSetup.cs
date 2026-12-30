using System.Data.Common;
using System.Globalization;
using Dapper;
using Goodb.Benchmarks.Peers;

[module: DapperAot]
[module: CacheCommand]
[module: SqlSyntax(SqlSyntax.SQLite)]
[module: TypeHandler(typeof(Guid), typeof(SqliteGuidHandler))]
[module: TypeHandler(typeof(decimal), typeof(SqliteDecimalHandler))]

namespace Goodb.Benchmarks.Peers;

/// <summary>
/// Compile-time Dapper.AOT handler for <see cref="Guid"/> stored as TEXT in SQLite.
/// </summary>
public sealed class SqliteGuidHandler : DbValueHandler<Guid>
{
    public override Guid Parse(DbDataReader reader, int ordinal, int token) =>
        reader.GetGuid(ordinal);

    protected override Guid Parse(object? value) =>
        value is Guid guid ? guid : Guid.Parse((string)value!);

    protected override void SetValueCore(DbParameter parameter, Guid value) =>
        parameter.Value = value;
}

/// <summary>
/// Compile-time Dapper.AOT handler for <see cref="decimal"/> stored as TEXT in SQLite.
/// </summary>
public sealed class SqliteDecimalHandler : DbValueHandler<decimal>
{
    public override decimal Parse(DbDataReader reader, int ordinal, int token) =>
        reader.GetDecimal(ordinal);

    protected override decimal Parse(object? value) =>
        Convert.ToDecimal(value, CultureInfo.InvariantCulture);

    protected override void SetValueCore(DbParameter parameter, decimal value) =>
        parameter.Value = value;
}
