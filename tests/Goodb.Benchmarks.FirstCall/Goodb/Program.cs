using Goodb.Benchmarks.FirstCall;
using Goodb.Benchmarks.FirstCall.Schema.Bench;
using Goodb.Provider.PostgreSql;

await using var factory = GoodbPostgres.CreateSessionFactory(FirstRow.ConnectionString);
await using var session = await factory.OpenSessionAsync();
var product = (await session.GetAsync(new ProductKey(FirstRow.Id)))!;

FirstRow.Print(product.Id, product.Name, product.Category, product.Price, product.Quantity);
