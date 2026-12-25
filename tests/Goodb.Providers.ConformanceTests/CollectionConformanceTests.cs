using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Catalog;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Collections in shapes (018): an element holds exactly what the child's own columns hold, whatever the
/// database and however the collection travels.
/// </summary>
public sealed class CollectionConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Element_equals_the_entity_for_every_value_type(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var batch = await CreateBatch(session, "extremes");
        var inspector = await CreateInspector(session);
        await CreateFullSample(session, batch, inspector, SampleValues.Smallest);
        await CreateFullSample(session, batch, inspector, SampleValues.Largest);
        await CreateFullSample(session, batch, inspector, SampleValues.Precise);
        await CreateBareSample(session, batch, SampleValues.Bare);

        var elements = (await Single(session.BatchSamples(batch))).Samples;

        await Assert.That(elements.Count).IsEqualTo(4);

        foreach (var element in elements)
        {
            var entity = await Single(session.SamplesByWhole(element.Whole));
            await Assert.That(element).IsEqualTo(ElementOf(entity));
            await Assert.That(element.Moment.Kind).IsEqualTo(entity.Moment.Kind);
        }
    }

    // JSON has no literal for either. SQLite cannot store NaN.
    [Test]
    [Arguments("postgres", float.NaN)]
    [Arguments("postgres", float.PositiveInfinity)]
    [Arguments("sqlite", float.PositiveInfinity)]
    [Arguments("sqlite", float.NegativeInfinity)]
    public async Task Element_carries_numbers_that_are_not_finite(string provider, float value)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var batch = await CreateBatch(session, "not finite");

        await CreateBareSample(
            session,
            batch,
            SampleValues.Bare with
            {
                Single = value,
                Ratio = value,
            }
        );

        var element = (await Single(session.BatchSamples(batch))).Samples.Single();

        await Assert.That(element.Single.Equals(value)).IsTrue();
        await Assert.That(element.Ratio.Equals(value)).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Parent_without_children_has_an_empty_collection(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var batch = await CreateBatch(session, "empty");

        await Assert.That((await Single(session.BatchSamples(batch))).Samples).IsEmpty();
        await Assert.That((await Single(session.BatchInspections(batch))).Samples).IsEmpty();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Element_navigates_references_and_survives_an_absent_one(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var batch = await CreateBatch(session, "inspected");
        var inspector = await CreateInspector(session);
        await CreateFullSample(session, batch, inspector, SampleValues.Largest);
        await CreateBareSample(session, batch, SampleValues.Bare);

        var elements = (await Single(session.BatchInspections(batch)))
            .Samples.OrderBy(x => x.Whole)
            .ToList();

        await Assert.That(elements.Count).IsEqualTo(2);
        await Assert.That(elements[0].Inspector).IsNull();
        await Assert.That(elements[1].Inspector!.Name).IsEqualTo("Ada");
        await Assert.That(elements[1].Inspector!.Level).IsEqualTo(7);
        await Assert.That(elements[1].Inspector!.Company.Name).IsEqualTo("Acme");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Required_reference_below_an_absent_one_keeps_the_row(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var batch = await CreateBatch(session, "uninspected");
        await CreateBareSample(session, batch, SampleValues.Bare);

        var sample = await Single(session.SampleCompany(SampleValues.Bare.Whole));

        await Assert.That(sample.Inspector).IsNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Ordered_parents_keep_their_own_children(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        for (var i = 1; i <= 3; i++)
        {
            var batch = new Guid(i, 0, 0, new byte[8]);
            await session.CreateBatch(batch, "ordered");
            await CreateBareSample(session, batch, SampleValues.Bare with { Whole = i * 10 });
            await CreateBareSample(session, batch, SampleValues.Bare with { Whole = i * 10 + 1 });
        }

        var batches = new List<string>();

        await foreach (var batch in session.BatchesByName("ordered"))
        {
            batches.Add(string.Join(',', batch.Samples.Select(x => x.Whole).Order()));
        }

        await Assert.That(string.Join(';', batches)).IsEqualTo("10,11;20,21;30,31");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Two_collections_and_the_member_after_them_keep_their_own_values(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var batch = await CreateBatch(session, "overview");
        await CreateBareSample(session, batch, SampleValues.Bare with { Whole = 1, Amount = 1.5m });
        await CreateBareSample(session, batch, SampleValues.Bare with { Whole = 2, Amount = 2.5m });
        await session.CreateLabel(Guid.NewGuid(), batch, "fragile");

        var overview = await Single(session.BatchOverview(batch));

        var samples = overview.Samples.OrderBy(x => x.Whole).Select(x => (x.Whole, x.Amount));

        await Assert.That(samples.SequenceEqual([(1, 1.5m), (2, 2.5m)])).IsTrue();
        await Assert.That(overview.Labels.Single().Text).IsEqualTo("fragile");
        await Assert.That(overview.Name).IsEqualTo("overview");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Collection_below_a_reference_follows_whether_it_is_absent(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var batch = await CreateBatch(session, "colleagues");
        var inspector = await CreateInspector(session);
        await CreateFullSample(session, batch, inspector, SampleValues.Largest);
        await CreateFullSample(session, batch, inspector, SampleValues.Precise);
        await CreateBareSample(session, batch, SampleValues.Bare);

        var inspected = await Single(session.SampleColleagues(SampleValues.Precise.Whole));
        var uninspected = await Single(session.SampleColleagues(SampleValues.Bare.Whole));

        await Assert.That(inspected.Inspector!.Samples.Count).IsEqualTo(2);
        await Assert.That(inspected.Whole).IsEqualTo(SampleValues.Precise.Whole);
        await Assert.That(uninspected.Inspector).IsNull();
        await Assert.That(uninspected.Whole).IsEqualTo(SampleValues.Bare.Whole);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Entity_that_contains_itself_finds_its_children(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var (root, chapter) = (Guid.NewGuid(), Guid.NewGuid());
        await session.CreateRootSection(root, "book");
        await session.CreateSection(chapter, "chapter", root);
        await session.CreateSection(Guid.NewGuid(), "paragraph", chapter);

        var tree = await Single(session.SectionTree(chapter));

        await Assert.That(tree.Parent!.Title).IsEqualTo("book");
        await Assert.That(tree.Sections.Single().Title).IsEqualTo("paragraph");
        await Assert.That(tree.Sections.Single().Parent!.Title).IsEqualTo("chapter");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Shape_filters_by_the_member_the_path_leads_to(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var root = Guid.NewGuid();
        await session.CreateRootSection(root, "book");
        await session.CreateSection(Guid.NewGuid(), "chapter", root);

        var below = await Single(session.SectionsBelow("book"));

        await Assert.That(below.Title).IsEqualTo("chapter");
        await Assert.That(below.Parent!.Title).IsEqualTo("book");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Shape_filters_by_references_it_does_not_select(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var batch = await CreateBatch(session, "of a company");
        await CreateFullSample(
            session,
            batch,
            await CreateInspector(session),
            SampleValues.Precise
        );
        await CreateBareSample(session, batch, SampleValues.Bare);

        var sample = await Single(session.SamplesOfCompany("Acme"));

        await Assert.That(sample.Whole).IsEqualTo(SampleValues.Precise.Whole);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Composition_keeps_the_row_when_a_reference_on_the_path_is_absent(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var batch = await CreateBatch(session, "origins");
        await CreateFullSample(
            session,
            batch,
            await CreateInspector(session),
            SampleValues.Precise
        );
        await CreateBareSample(session, batch, SampleValues.Bare);

        var inspected = await Single(session.SampleOrigin(SampleValues.Precise.Whole));
        var uninspected = await Single(session.SampleOrigin(SampleValues.Bare.Whole));

        await Assert.That(inspected).IsEqualTo(new SampleOriginResult(1, "Ada", 7, "Acme"));
        await Assert.That(uninspected).IsEqualTo(new SampleOriginResult(2, null, null, null));

        var record = await Single(session.SampleOriginDto(SampleValues.Bare.Whole));

        await Assert.That(record).IsEqualTo(new SampleOriginDto(2, null, null));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Reference_named_like_a_path_is_not_that_path(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var batch = await CreateBatch(session, "two companies");
        var owner = Guid.NewGuid();
        await session.CreateCompany(owner, "Owner");
        await CreateFullSample(
            session,
            batch,
            await CreateInspector(session),
            SampleValues.Precise
        );
        await session.AssignCompany(SampleValues.Precise.Whole, owner);

        var composed = await Single(session.SampleCompanies(SampleValues.Precise.Whole));
        var shaped = await Single(session.SampleCompanyShapes("Owner"));

        await Assert.That(composed).IsEqualTo(new SampleCompaniesResult("Owner", "Acme"));
        await Assert.That(shaped.Inspector!.Company.Name).IsEqualTo("Acme");
    }

    internal static async Task<Guid> CreateBatch(ISession session, string name)
    {
        var id = Guid.NewGuid();
        await session.CreateBatch(id, name);

        return id;
    }

    private static async Task<Guid> CreateInspector(ISession session)
    {
        var (company, inspector) = (Guid.NewGuid(), Guid.NewGuid());
        await session.CreateCompany(company, "Acme");
        await session.CreateInspector(inspector, "Ada", 7, company);

        return inspector;
    }

    private static async Task CreateFullSample(
        ISession session,
        Guid batch,
        Guid inspector,
        SampleValues values
    ) =>
        await session.CreateFullSample(
            Guid.NewGuid(),
            batch,
            inspector,
            values.Text,
            values.Letter,
            values.Tiny,
            values.Small,
            values.Whole,
            values.Large,
            values.Single,
            values.Ratio,
            values.Amount,
            values.Flag,
            values.Code,
            values.Moment,
            values.Day,
            values.Hour,
            values.Document,
            values.Text,
            values.Whole,
            values.Amount,
            values.Flag,
            values.Moment,
            values.Letter,
            values.Tiny,
            values.Small,
            values.Large,
            values.Single,
            values.Ratio,
            values.Code,
            values.Day,
            values.Hour,
            values.Document
        );

    internal static async Task CreateBareSample(
        ISession session,
        Guid batch,
        SampleValues values
    ) =>
        await session.CreateBareSample(
            Guid.NewGuid(),
            batch,
            values.Text,
            values.Letter,
            values.Tiny,
            values.Small,
            values.Whole,
            values.Large,
            values.Single,
            values.Ratio,
            values.Amount,
            values.Flag,
            values.Code,
            values.Moment,
            values.Day,
            values.Hour,
            values.Document
        );

    private static BatchSamplesResultSamples ElementOf(Sample entity) =>
        new(
            entity.Id,
            entity.Text,
            entity.Letter,
            entity.Tiny,
            entity.Small,
            entity.Whole,
            entity.Large,
            entity.Single,
            entity.Ratio,
            entity.Amount,
            entity.Flag,
            entity.Code,
            entity.Moment,
            entity.Day,
            entity.Hour,
            entity.Document,
            entity.MaybeText,
            entity.MaybeWhole,
            entity.MaybeAmount,
            entity.MaybeFlag,
            entity.MaybeMoment,
            entity.MaybeLetter,
            entity.MaybeTiny,
            entity.MaybeSmall,
            entity.MaybeLarge,
            entity.MaybeSingle,
            entity.MaybeRatio,
            entity.MaybeCode,
            entity.MaybeDay,
            entity.MaybeHour,
            entity.MaybeDocument
        );

    private static async Task<T> Single<T>(IAsyncEnumerable<T> rows)
    {
        var all = new List<T>();

        await foreach (var row in rows)
        {
            all.Add(row);
        }

        return all.Single();
    }
}
