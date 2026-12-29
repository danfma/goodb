using Microsoft.EntityFrameworkCore;

namespace Goodb.Benchmarks.PostgreSql.Peers;

/// <summary>EF Core over the tables Goodb's generated DDL created; it never owns the schema.</summary>
public sealed class BenchDbContext(DbContextOptions<BenchDbContext> options) : DbContext(options)
{
    public DbSet<ProductRow> Products => Set<ProductRow>();

    public DbSet<PostRow> Posts => Set<PostRow>();

    public DbSet<CommentRow> Comments => Set<CommentRow>();

    public DbSet<DocumentRow> Documents => Set<DocumentRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("bench");

        modelBuilder.Entity<ProductRow>(product =>
        {
            product.ToTable("product");
            product.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            product.Property(x => x.Name).HasColumnName("name");
            product.Property(x => x.Category).HasColumnName("category");
            product.Property(x => x.Price).HasColumnName("price");
            product.Property(x => x.Quantity).HasColumnName("quantity");
        });

        modelBuilder.Entity<AuthorRow>(author =>
        {
            author.ToTable("author");
            author.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            author.Property(x => x.Name).HasColumnName("name");
        });

        modelBuilder.Entity<PostRow>(post =>
        {
            post.ToTable("post");
            post.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            post.Property(x => x.Title).HasColumnName("title");
            post.Property(x => x.Category).HasColumnName("category");
            post.Property(x => x.AuthorId).HasColumnName("author_id");
            post.HasOne(x => x.Author).WithMany().HasForeignKey(x => x.AuthorId);
            post.HasMany(x => x.Tags).WithOne().HasForeignKey(x => x.PostId);
            post.HasMany(x => x.Comments).WithOne(x => x.Post).HasForeignKey(x => x.PostId);
        });

        modelBuilder.Entity<TagRow>(tag =>
        {
            tag.ToTable("tag");
            tag.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            tag.Property(x => x.Label).HasColumnName("label");
            tag.Property(x => x.PostId).HasColumnName("post_id");
        });

        modelBuilder.Entity<CommentRow>(comment =>
        {
            comment.ToTable("comment");
            comment.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            comment.Property(x => x.Body).HasColumnName("body");
            comment.Property(x => x.Score).HasColumnName("score");
            comment.Property(x => x.CreatedAt).HasColumnName("created_at");
            comment.Property(x => x.PostId).HasColumnName("post_id");
            comment.Property(x => x.AuthorId).HasColumnName("author_id");
            comment.HasOne(x => x.Author).WithMany().HasForeignKey(x => x.AuthorId);
        });

        modelBuilder.Entity<DocumentRow>(document =>
        {
            document.ToTable("document");
            document.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            document.Property(x => x.Category).HasColumnName("category");
            document.Property(x => x.Title).HasColumnName("title");
            document.Property(x => x.Views).HasColumnName("views");
        });
    }
}
