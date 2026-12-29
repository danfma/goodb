using System.Data;
using System.Data.Common;
using System.Globalization;
using Goodb.Benchmarks.Model;
using Microsoft.Data.Sqlite;
using NHibernate;
using NHibernate.Cfg;
using NHibernate.Dialect;
using NHibernate.Driver;
using NHibernate.Engine;
using NHibernate.Mapping.ByCode;
using NHibernate.Mapping.ByCode.Conformist;
using NHibernate.SqlTypes;
using NHibernate.UserTypes;

namespace Goodb.Benchmarks.Infrastructure;

/// <summary>NHibernate over the table of Goodb, on the same driver as every other library.</summary>
internal static class NHibernateModel
{
    public static ISessionFactory CreateSessionFactory(string connectionString)
    {
        var configuration = new Configuration();

        configuration.DataBaseIntegration(database =>
        {
            database.Dialect<SQLiteDialect>();
            database.Driver<MicrosoftSqliteDriver>();
            database.ConnectionString = connectionString;
            database.KeywordsAutoImport = Hbm2DDLKeyWords.None;
        });

        var mapper = new ModelMapper();
        mapper.AddMapping<ProductMap>();
        configuration.AddMapping(mapper.CompileMappingForAllExplicitlyAddedEntities());

        return configuration.BuildSessionFactory();
    }

    private sealed class ProductMap : ClassMapping<Product>
    {
        public ProductMap()
        {
            Table("`bench.product`");

            Id(
                x => x.Id,
                x =>
                {
                    x.Column("id");
                    x.Generator(Generators.Assigned);
                }
            );

            Property(x => x.Name, x => x.Column("name"));
            Property(x => x.Category, x => x.Column("category"));

            Property(
                x => x.Price,
                x =>
                {
                    x.Column("price");
                    x.Type<InvariantDecimalTextType>();
                }
            );

            Property(x => x.Quantity, x => x.Column("quantity"));
        }
    }
}

/// <summary>
/// Maps <see cref="decimal"/> to SQLite <c>TEXT</c> using <see cref="CultureInfo.InvariantCulture"/> so NHibernate
/// matches Goodb, Dapper.AOT and EF Core regardless of the machine locale.
/// </summary>
public sealed class InvariantDecimalTextType : IUserType
{
    private static readonly SqlType[] Types = [SqlTypeFactory.GetString(64)];

    public SqlType[] SqlTypes => Types;

    public Type ReturnedType => typeof(decimal);

    public bool IsMutable => false;

    public new bool Equals(object? x, object? y) => object.Equals(x, y);

    public int GetHashCode(object x) => x?.GetHashCode() ?? 0;

    public object? NullSafeGet(
        DbDataReader rs,
        string[] names,
        ISessionImplementor session,
        object owner
    )
    {
        var ordinal = rs.GetOrdinal(names[0]);

        return rs.IsDBNull(ordinal) ? null : rs.GetDecimal(ordinal);
    }

    public void NullSafeSet(DbCommand cmd, object? value, int index, ISessionImplementor session)
    {
        var parameter = cmd.Parameters[index];
        parameter.DbType = DbType.String;

        parameter.Value = value is decimal amount
            ? amount.ToString(CultureInfo.InvariantCulture)
            : DBNull.Value;
    }

    public object DeepCopy(object value) => value;

    public object Replace(object original, object target, object owner) => original;

    public object Assemble(object cached, object owner) => cached;

    public object Disassemble(object value) => value;
}

/// <summary>
/// NHibernate ships drivers for System.Data.SQLite only; this adapts Microsoft.Data.Sqlite.
/// </summary>
public sealed class MicrosoftSqliteDriver : DriverBase
{
    public override bool UseNamedPrefixInSql => true;

    public override bool UseNamedPrefixInParameter => true;

    public override string NamedPrefix => "@";

    public override DbConnection CreateConnection() => new SqliteConnection();

    public override DbCommand CreateCommand() => new SqliteCommand();
}
