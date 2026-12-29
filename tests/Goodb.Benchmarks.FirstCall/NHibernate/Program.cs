using Goodb.Benchmarks.FirstCall;
using NHibernate.Cfg;
using NHibernate.Dialect;
using NHibernate.Driver;
using NHibernate.Mapping.ByCode;
using NHibernate.Mapping.ByCode.Conformist;

var configuration = new Configuration();

configuration.DataBaseIntegration(database =>
{
    database.Dialect<PostgreSQL83Dialect>();
    database.Driver<NpgsqlDriver>();
    database.ConnectionString = FirstRow.ConnectionString;
    database.KeywordsAutoImport = Hbm2DDLKeyWords.None;
});

var mapper = new ModelMapper();
mapper.AddMapping<ProductMap>();
configuration.AddMapping(mapper.CompileMappingForAllExplicitlyAddedEntities());

using var factory = configuration.BuildSessionFactory();
using var session = factory.OpenStatelessSession();
var product = await session.GetAsync<Product>(FirstRow.Id);

FirstRow.Print(product.Id, product.Name, product.Category, product.Price, product.Quantity);

internal sealed class ProductMap : ClassMapping<Product>
{
    public ProductMap()
    {
        Schema("bench");
        Table("product");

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
        Property(x => x.Price, x => x.Column("price"));
        Property(x => x.Quantity, x => x.Column("quantity"));
    }
}
