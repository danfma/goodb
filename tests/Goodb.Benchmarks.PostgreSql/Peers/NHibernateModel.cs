using NHibernate;
using NHibernate.AdoNet;
using NHibernate.Cfg;
using NHibernate.Cfg.MappingSchema;
using NHibernate.Dialect;
using NHibernate.Driver;
using NHibernate.Mapping.ByCode;
using NHibernate.Mapping.ByCode.Conformist;

namespace Goodb.Benchmarks.PostgreSql.Peers;

/// <summary>NHibernate over the tables Goodb created, on the same Npgsql driver as every other library.</summary>
internal static class NHibernateModel
{
    public static ISessionFactory CreateSessionFactory(string connectionString)
    {
        var configuration = new Configuration();

        configuration.DataBaseIntegration(database =>
        {
            database.Dialect<PostgreSQL83Dialect>();
            database.Driver<NpgsqlDriver>();
            database.ConnectionString = connectionString;
            database.BatchSize = 100;
            database.Batcher<GenericBatchingBatcherFactory>();
            database.KeywordsAutoImport = Hbm2DDLKeyWords.None;
        });

        configuration.AddMapping(Mapping());

        return configuration.BuildSessionFactory();
    }

    private static HbmMapping Mapping()
    {
        var mapper = new ModelMapper();
        mapper.AddMapping<ProductMap>();
        mapper.AddMapping<AuthorMap>();
        mapper.AddMapping<PostMap>();
        mapper.AddMapping<TagMap>();
        mapper.AddMapping<CommentMap>();
        mapper.AddMapping<DocumentMap>();

        return mapper.CompileMappingForAllExplicitlyAddedEntities();
    }

    private sealed class ProductMap : ClassMapping<ProductRow>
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

    private sealed class AuthorMap : ClassMapping<AuthorRow>
    {
        public AuthorMap()
        {
            Schema("bench");
            Table("author");

            Id(
                x => x.Id,
                x =>
                {
                    x.Column("id");
                    x.Generator(Generators.Assigned);
                }
            );

            Property(x => x.Name, x => x.Column("name"));
        }
    }

    private sealed class PostMap : ClassMapping<PostRow>
    {
        public PostMap()
        {
            Schema("bench");
            Table("post");

            Id(
                x => x.Id,
                x =>
                {
                    x.Column("id");
                    x.Generator(Generators.Assigned);
                }
            );

            Property(x => x.Title, x => x.Column("title"));
            Property(x => x.Category, x => x.Column("category"));
            ManyToOne(x => x.Author, x => x.Column("author_id"));

            Bag(
                x => x.Tags,
                x =>
                {
                    x.Key(key => key.Column("post_id"));
                    x.Inverse(true);
                },
                x => x.OneToMany()
            );

            Bag(
                x => x.Comments,
                x =>
                {
                    x.Key(key => key.Column("post_id"));
                    x.Inverse(true);
                },
                x => x.OneToMany()
            );
        }
    }

    private sealed class TagMap : ClassMapping<TagRow>
    {
        public TagMap()
        {
            Schema("bench");
            Table("tag");

            Id(
                x => x.Id,
                x =>
                {
                    x.Column("id");
                    x.Generator(Generators.Assigned);
                }
            );

            Property(x => x.Label, x => x.Column("label"));

            Property(
                x => x.PostId,
                x =>
                {
                    x.Column("post_id");
                    x.Insert(false);
                    x.Update(false);
                }
            );
        }
    }

    private sealed class CommentMap : ClassMapping<CommentRow>
    {
        public CommentMap()
        {
            Schema("bench");
            Table("comment");

            Id(
                x => x.Id,
                x =>
                {
                    x.Column("id");
                    x.Generator(Generators.Assigned);
                }
            );

            Property(x => x.Body, x => x.Column("body"));
            Property(x => x.Score, x => x.Column("score"));

            Property(
                x => x.CreatedAt,
                x =>
                {
                    x.Column("created_at");
                    x.Type(NHibernateUtil.UtcDateTime);
                }
            );

            ManyToOne(x => x.Post, x => x.Column("post_id"));
            ManyToOne(x => x.Author, x => x.Column("author_id"));
        }
    }

    private sealed class DocumentMap : ClassMapping<DocumentRow>
    {
        public DocumentMap()
        {
            Schema("bench");
            Table("document");

            Id(
                x => x.Id,
                x =>
                {
                    x.Column("id");
                    x.Generator(Generators.Assigned);
                }
            );

            Property(x => x.Category, x => x.Column("category"));
            Property(x => x.Title, x => x.Column("title"));
            Property(x => x.Views, x => x.Column("views"));
        }
    }
}
