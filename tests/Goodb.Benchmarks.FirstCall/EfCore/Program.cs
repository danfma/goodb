using Goodb.Benchmarks.FirstCall;
using Microsoft.EntityFrameworkCore;

var options = new DbContextOptionsBuilder<BenchDbContext>()
    .UseNpgsql(FirstRow.ConnectionString)
    .Options;

await using var context = new BenchDbContext(options);
var product = await context.Products.AsNoTracking().FirstAsync(x => x.Id == FirstRow.Id);

FirstRow.Print(product.Id, product.Name, product.Category, product.Price, product.Quantity);

internal sealed class Product
{
    public Guid Id { get; set; }

    public string Name { get; set; } = "";

    public string Category { get; set; } = "";

    public decimal Price { get; set; }

    public int Quantity { get; set; }
}

internal sealed class BenchDbContext(DbContextOptions<BenchDbContext> options) : DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Product>(product =>
        {
            product.ToTable("product", "bench");
            product.Property(x => x.Id).HasColumnName("id");
            product.Property(x => x.Name).HasColumnName("name");
            product.Property(x => x.Category).HasColumnName("category");
            product.Property(x => x.Price).HasColumnName("price");
            product.Property(x => x.Quantity).HasColumnName("quantity");
        });
}
