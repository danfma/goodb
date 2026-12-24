using Microsoft.EntityFrameworkCore;

namespace Goodb.Benchmarks.PostgreSql.Peers;

/// <summary>EF Core over the tables Goodb's generated DDL created; it never owns the schema.</summary>
public sealed class BenchDbContext(DbContextOptions<BenchDbContext> options) : DbContext(options)
{
    public DbSet<ProductRow> Products => Set<ProductRow>();

    public DbSet<PostRow> Posts => Set<PostRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("bench");

        modelBuilder.Entity<ProductRow>(product =>
        {
            product.ToTable("product");
            product.Property(x => x.Id).HasColumnName("id");
            product.Property(x => x.Name).HasColumnName("name");
            product.Property(x => x.Category).HasColumnName("category");
            product.Property(x => x.Price).HasColumnName("price");
            product.Property(x => x.Quantity).HasColumnName("quantity");
        });

        modelBuilder.Entity<PostRow>(post =>
        {
            post.ToTable("post");
            post.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            post.Property(x => x.Title).HasColumnName("title");
            post.Property(x => x.Category).HasColumnName("category");
            post.HasMany(x => x.Comments).WithOne().HasForeignKey(x => x.PostId);
        });

        modelBuilder.Entity<CommentRow>(comment =>
        {
            comment.ToTable("comment");
            comment.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            comment.Property(x => x.Body).HasColumnName("body");
            comment.Property(x => x.Score).HasColumnName("score");
            comment.Property(x => x.PostId).HasColumnName("post_id");
        });
    }
}
