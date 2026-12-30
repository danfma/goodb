using Dapper;
using Goodb.Benchmarks.FirstCall;
using Npgsql;

[module: DapperAot]
[module: CacheCommand]
[module: SqlSyntax(SqlSyntax.GeneralWithAtParameters)]

await using var dataSource = NpgsqlDataSource.Create(FirstRow.ConnectionString);
await using var connection = await dataSource.OpenConnectionAsync();

var product = await connection.QueryFirstAsync<Product>(
    "SELECT id, name, category, price, quantity FROM bench.product WHERE id = @id",
    new { id = FirstRow.Id }
);

FirstRow.Print(product.Id, product.Name, product.Category, product.Price, product.Quantity);

internal sealed class Product
{
    public Guid Id { get; set; }

    public string Name { get; set; } = "";

    public string Category { get; set; } = "";

    public decimal Price { get; set; }

    public int Quantity { get; set; }
}
