using System.Net;
using System.Collections.Concurrent;
using ConcurrencyGuard.AspNetCore;
using ConcurrencyGuard.EntityFrameworkCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ConcurrencyGuard.Tests;

public sealed class HttpTests
{
    [Fact]
    public async Task Base_resource_route_emits_etag_for_derived_entity()
    {
        await using var fixture = await Fixture.Create();
        var response = await fixture.Client.GetAsync($"/resources/{fixture.Id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tag = response.Headers.ETag?.ToString();
        Assert.NotNull(tag);

        var update = new HttpRequestMessage(HttpMethod.Put, $"/resources/{fixture.Id}") { Content = JsonContent("Updated") };
        update.Headers.TryAddWithoutValidation("If-Match", tag);
        Assert.Equal(HttpStatusCode.NoContent, (await fixture.Client.SendAsync(update)).StatusCode);

        var stale = new HttpRequestMessage(HttpMethod.Put, $"/resources/{fixture.Id}") { Content = JsonContent("Stale") };
        stale.Headers.TryAddWithoutValidation("If-Match", tag);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await fixture.Client.SendAsync(stale)).StatusCode);
    }

    [Fact]
    public async Task Native_controller_results_emit_etag_and_reject_stale_update()
    {
        await using var fixture = await Fixture.Create();
        var get = await fixture.Client.GetAsync($"/products/{fixture.Id}");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        var tag = get.Headers.ETag?.ToString();
        Assert.NotNull(tag);

        var cached = new HttpRequestMessage(HttpMethod.Get, $"/products/{fixture.Id}");
        cached.Headers.TryAddWithoutValidation("If-None-Match", tag);
        Assert.Equal(HttpStatusCode.NotModified, (await fixture.Client.SendAsync(cached)).StatusCode);

        var update = new HttpRequestMessage(HttpMethod.Put, $"/products/{fixture.Id}") { Content = JsonContent("Updated") };
        update.Headers.TryAddWithoutValidation("If-Match", tag);
        var saved = await fixture.Client.SendAsync(update);
        Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);
        var refreshedTag = saved.Headers.ETag?.ToString();
        Assert.NotNull(refreshedTag);
        Assert.NotEqual(tag, refreshedTag);

        var stale = new HttpRequestMessage(HttpMethod.Put, $"/products/{fixture.Id}") { Content = JsonContent("Stale") };
        stale.Headers.TryAddWithoutValidation("If-Match", tag);
        var rejected = await fixture.Client.SendAsync(stale);
        Assert.Equal(HttpStatusCode.PreconditionFailed, rejected.StatusCode);
        Assert.Null(rejected.Headers.ETag);
        var refreshed = await fixture.Client.GetAsync($"/products/{fixture.Id}");
        Assert.Equal(refreshedTag, refreshed.Headers.ETag?.ToString());

        var next = new HttpRequestMessage(HttpMethod.Put, $"/products/{fixture.Id}") { Content = JsonContent("Updated again") };
        next.Headers.TryAddWithoutValidation("If-Match", refreshedTag);
        var nextSaved = await fixture.Client.SendAsync(next);
        Assert.Equal(HttpStatusCode.NoContent, nextSaved.StatusCode);
        Assert.NotEqual(refreshedTag, nextSaved.Headers.ETag?.ToString());
    }

    [Fact]
    public async Task Collection_without_route_id_uses_one_tracked_version_row()
    {
        await using var fixture = await Fixture.Create();
        var tag = (await fixture.Client.GetAsync("/sample-defaults")).Headers.ETag!.ToString();
        var request = new HttpRequestMessage(HttpMethod.Put, "/sample-defaults") { Content = JsonContent("Sample B") };
        request.Headers.TryAddWithoutValidation("If-Match", tag);
        var saved = await fixture.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);
        Assert.NotEqual(tag, saved.Headers.ETag?.ToString());
        var stale = new HttpRequestMessage(HttpMethod.Put, "/sample-defaults") { Content = JsonContent("Sample C") };
        stale.Headers.TryAddWithoutValidation("If-Match", tag);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await fixture.Client.SendAsync(stale)).StatusCode);
        Assert.Equal(saved.Headers.ETag?.ToString(), (await fixture.Client.GetAsync("/sample-defaults")).Headers.ETag!.ToString());
    }

    [Fact]
    public async Task Minimal_api_supports_collection_without_route_id()
    {
        await using var fixture = await Fixture.Create();
        var tag = (await fixture.Client.GetAsync("/minimal/sample-defaults")).Headers.ETag!.ToString();
        var request = new HttpRequestMessage(HttpMethod.Put, "/minimal/sample-defaults") { Content = JsonContent("Sample D") };
        request.Headers.TryAddWithoutValidation("If-Match", tag);
        var saved = await fixture.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);
        Assert.NotEqual(tag, saved.Headers.ETag?.ToString());
    }

    [Fact]
    public async Task Unidentified_resource_can_be_created_only_if_absent_then_updated_by_etag()
    {
        await using var fixture = await Fixture.Create();
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.Client.GetAsync("/sample-external-handle")).StatusCode);
        Assert.Equal((HttpStatusCode)428, (await fixture.Client.PutAsync("/sample-external-handle", JsonContent("example-user"))).StatusCode);
        var malformed = new HttpRequestMessage(HttpMethod.Put, "/sample-external-handle") { Content = JsonContent("example-user") };
        malformed.Headers.TryAddWithoutValidation("If-None-Match", "\"old\"");
        Assert.Equal(HttpStatusCode.BadRequest, (await fixture.Client.SendAsync(malformed)).StatusCode);
        var both = new HttpRequestMessage(HttpMethod.Put, "/sample-external-handle") { Content = JsonContent("example-user") };
        both.Headers.TryAddWithoutValidation("If-Match", "\"old\"");
        both.Headers.TryAddWithoutValidation("If-None-Match", "*");
        Assert.Equal(HttpStatusCode.BadRequest, (await fixture.Client.SendAsync(both)).StatusCode);
        var absentWithIfMatch = new HttpRequestMessage(HttpMethod.Put, "/sample-external-handle") { Content = JsonContent("other-user") };
        absentWithIfMatch.Headers.TryAddWithoutValidation("If-Match", "\"unused\"");
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await fixture.Client.SendAsync(absentWithIfMatch)).StatusCode);
        var create = new HttpRequestMessage(HttpMethod.Put, "/sample-external-handle") { Content = JsonContent("example-user") };
        create.Headers.TryAddWithoutValidation("If-None-Match", "*");
        var created = await fixture.Client.SendAsync(create);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.NotNull(created.Headers.ETag);
        var tag = (await fixture.Client.GetAsync("/sample-external-handle")).Headers.ETag!.ToString();
        Assert.Equal(created.Headers.ETag?.ToString(), tag);
        var duplicate = new HttpRequestMessage(HttpMethod.Put, "/sample-external-handle") { Content = JsonContent("other-user") };
        duplicate.Headers.TryAddWithoutValidation("If-None-Match", "*");
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await fixture.Client.SendAsync(duplicate)).StatusCode);
        var update = new HttpRequestMessage(HttpMethod.Put, "/sample-external-handle") { Content = JsonContent("other-user") };
        update.Headers.TryAddWithoutValidation("If-Match", tag);
        var saved = await fixture.Client.SendAsync(update);
        Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);
        Assert.NotEqual(tag, saved.Headers.ETag?.ToString());
        var stale = new HttpRequestMessage(HttpMethod.Put, "/sample-external-handle") { Content = JsonContent("third-user") };
        stale.Headers.TryAddWithoutValidation("If-Match", tag);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await fixture.Client.SendAsync(stale)).StatusCode);
    }

    [Fact]
    public async Task Missing_and_malformed_preconditions_are_rejected()
    {
        await using var fixture = await Fixture.Create();
        var missing = new HttpRequestMessage(HttpMethod.Put, $"/products/{fixture.Id}") { Content = JsonContent("Name") };
        Assert.Equal((HttpStatusCode)428, (await fixture.Client.SendAsync(missing)).StatusCode);
        var malformed = new HttpRequestMessage(HttpMethod.Put, $"/products/{fixture.Id}") { Content = JsonContent("Name") };
        malformed.Headers.TryAddWithoutValidation("If-Match", "bad-tag");
        Assert.Equal(HttpStatusCode.BadRequest, (await fixture.Client.SendAsync(malformed)).StatusCode);
        var absent = new HttpRequestMessage(HttpMethod.Put, $"/products/{Guid.NewGuid()}") { Content = JsonContent("Name") };
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.Client.SendAsync(absent)).StatusCode);
    }

    [Fact]
    public async Task Minimal_api_uses_native_results()
    {
        await using var fixture = await Fixture.Create();
        var get = await fixture.Client.GetAsync($"/minimal/products/{fixture.Id}");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        var tag = get.Headers.ETag?.ToString();
        Assert.NotNull(tag);
        var update = new HttpRequestMessage(HttpMethod.Put, $"/minimal/products/{fixture.Id}") { Content = JsonContent("Minimal") };
        update.Headers.TryAddWithoutValidation("If-Match", tag);
        var saved = await fixture.Client.SendAsync(update);
        Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);
        Assert.NotNull(saved.Headers.ETag);
        Assert.NotEqual(tag, saved.Headers.ETag?.ToString());
    }

    [Fact]
    public async Task Declared_resource_emits_etag_independent_of_response_value()
    {
        await using var fixture = await Fixture.Create();
        var expected = (await fixture.Client.GetAsync($"/products/{fixture.Id}")).Headers.ETag?.ToString();
        Assert.NotNull(expected);

        var empty = await fixture.Client.GetAsync($"/products/{fixture.Id}/empty");
        Assert.Equal(HttpStatusCode.OK, empty.StatusCode);
        Assert.Equal(expected, empty.Headers.ETag?.ToString());

        var dto = await fixture.Client.GetAsync($"/products/{fixture.Id}/dto-resource");
        Assert.Equal(expected, dto.Headers.ETag?.ToString());
        var minimal = await fixture.Client.GetAsync($"/minimal/products/{fixture.Id}/empty");
        Assert.Equal(expected, minimal.Headers.ETag?.ToString());

        var cached = new HttpRequestMessage(HttpMethod.Get, $"/products/{fixture.Id}/empty");
        cached.Headers.TryAddWithoutValidation("If-None-Match", expected);
        Assert.Equal(HttpStatusCode.NotModified, (await fixture.Client.SendAsync(cached)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.Client.GetAsync($"/products/{Guid.NewGuid()}/empty")).StatusCode);
        var wrongResource = await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Client.GetAsync($"/products/{fixture.Id}/wrong-resource"));
        Assert.Contains("exactly one tracked resource", wrongResource.Message);
    }

    [Fact]
    public async Task Post_mutation_requires_if_match_while_creation_returns_etag()
    {
        await using var fixture = await Fixture.Create();
        var url = $"/products/{fixture.Id}/post-mutation";
        var tag = (await fixture.Client.GetAsync($"/products/{fixture.Id}")).Headers.ETag?.ToString();
        Assert.NotNull(tag);

        var missing = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent("Missing") };
        Assert.Equal((HttpStatusCode)428, (await fixture.Client.SendAsync(missing)).StatusCode);

        var malformed = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent("Malformed") };
        malformed.Headers.TryAddWithoutValidation("If-Match", "bad-tag");
        Assert.Equal(HttpStatusCode.BadRequest, (await fixture.Client.SendAsync(malformed)).StatusCode);

        var update = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent("Updated") };
        update.Headers.TryAddWithoutValidation("If-Match", tag);
        var saved = await fixture.Client.SendAsync(update);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.NotNull(saved.Headers.ETag);
        Assert.NotEqual(tag, saved.Headers.ETag?.ToString());

        var stale = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent("Stale") };
        stale.Headers.TryAddWithoutValidation("If-Match", tag);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await fixture.Client.SendAsync(stale)).StatusCode);
    }
    [Fact]
    public async Task Minimal_api_post_mutation_requires_if_match_automatically()
    {
        await using var fixture = await Fixture.Create();
        var url = $"/minimal/products/{fixture.Id}/post-mutation";
        var tag = (await fixture.Client.GetAsync($"/minimal/products/{fixture.Id}")).Headers.ETag?.ToString();
        Assert.NotNull(tag);

        Assert.Equal((HttpStatusCode)428, (await fixture.Client.PostAsync(url, JsonContent("Missing"))).StatusCode);
        var update = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent("Updated") };
        update.Headers.TryAddWithoutValidation("If-Match", tag);
        var saved = await fixture.Client.SendAsync(update);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.NotNull(saved.Headers.ETag);
        Assert.NotEqual(tag, saved.Headers.ETag?.ToString());

        var stale = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent("Stale") };
        stale.Headers.TryAddWithoutValidation("If-Match", tag);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await fixture.Client.SendAsync(stale)).StatusCode);
    }
    [Fact]
    public async Task Combined_attribute_generates_on_get_and_requires_on_put()
    {
        await using var fixture = await Fixture.Create();
        var get = await fixture.Client.GetAsync($"/products/{fixture.Id}/combined");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        var tag = get.Headers.ETag?.ToString();
        Assert.NotNull(tag);

        var missing = new HttpRequestMessage(HttpMethod.Put, $"/products/{fixture.Id}/combined") { Content = JsonContent("Missing") };
        Assert.Equal((HttpStatusCode)428, (await fixture.Client.SendAsync(missing)).StatusCode);
        var update = new HttpRequestMessage(HttpMethod.Put, $"/products/{fixture.Id}/combined") { Content = JsonContent("Updated") };
        update.Headers.TryAddWithoutValidation("If-Match", tag);
        var saved = await fixture.Client.SendAsync(update);
        Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);
        Assert.NotNull(saved.Headers.ETag);
        Assert.NotEqual(tag, saved.Headers.ETag?.ToString());
        var stale = new HttpRequestMessage(HttpMethod.Put, $"/products/{fixture.Id}/combined") { Content = JsonContent("Stale") };
        stale.Headers.TryAddWithoutValidation("If-Match", tag);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await fixture.Client.SendAsync(stale)).StatusCode);
        Assert.Equal(saved.Headers.ETag?.ToString(),
            (await fixture.Client.GetAsync($"/products/{fixture.Id}/combined")).Headers.ETag?.ToString());

        var created = await fixture.Client.PostAsync("/products/combined", JsonContent("Created"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.NotNull(created.Headers.ETag);

        var createWithMatch = new HttpRequestMessage(HttpMethod.Post, "/products/combined") { Content = JsonContent("Rejected") };
        createWithMatch.Headers.TryAddWithoutValidation("If-Match", "\"existing\"");
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await fixture.Client.SendAsync(createWithMatch)).StatusCode);
    }

    [Fact]
    public async Task No_tracking_and_DTO_results_do_not_invent_etags()
    {
        await using var fixture = await Fixture.Create();
        var noTracking = await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Client.GetAsync($"/products/{fixture.Id}/no-tracking"));
        Assert.Contains("exactly one tracked resource", noTracking.Message);
        var dto = await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Client.GetAsync($"/products/{fixture.Id}/dto"));
        Assert.Contains("exactly one tracked resource", dto.Message);
    }

    [Fact]
    public async Task Explicit_DTO_projection_associates_its_token_without_hidden_query()
    {
        await using var fixture = await Fixture.Create();
        var response = await fixture.Client.GetAsync($"/products/{fixture.Id}/dto-associated");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tag = response.Headers.ETag?.ToString();
        Assert.NotNull(tag);
        var cached = new HttpRequestMessage(HttpMethod.Get, $"/products/{fixture.Id}/dto-associated");
        cached.Headers.TryAddWithoutValidation("If-None-Match", tag);
        Assert.Equal(HttpStatusCode.NotModified, (await fixture.Client.SendAsync(cached)).StatusCode);
    }

    [Fact]
    public async Task Background_save_does_not_require_http_header()
    {
        await using var fixture = await Fixture.Create();
        using var scope = fixture.Server.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TestContext>();
        var product = await db.Products.FindAsync(fixture.Id);
        Assert.NotNull(product);
        product.Name = "Background";
        product.Version = Guid.NewGuid().ToByteArray();
        Assert.Equal(1, await db.SaveChangesAsync());
    }

    [Fact]
    public async Task Scoped_observer_sees_http_save_conflict_and_background_phases()
    {
        await using var fixture = await Fixture.Create(observe: true);
        var recorder = fixture.Server.Services.GetRequiredService<ObservationRecorder>();
        recorder.Clear();

        var get = await fixture.Client.GetAsync($"/products/{fixture.Id}");
        var tag = get.Headers.ETag!.ToString();
        var getEvents = recorder.Drain();
        Assert.Equal(["Request", "Response"], getEvents.Select(item => item.Phase));
        Assert.Single(getEvents.Select(item => item.InstanceId).Distinct());
        Assert.Equal(tag, getEvents[1].Tag);

        var update = new HttpRequestMessage(HttpMethod.Put, $"/products/{fixture.Id}") { Content = JsonContent("Observed") };
        update.Headers.TryAddWithoutValidation("If-Match", tag);
        var updated = await fixture.Client.SendAsync(update);
        Assert.Equal(HttpStatusCode.NoContent, updated.StatusCode);
        var updateEvents = recorder.Drain();
        Assert.Equal(["Request", "SavingAsync", "Response"], updateEvents.Select(item => item.Phase));
        Assert.Equal(updated.Headers.ETag?.ToString(), updateEvents[2].Tag);
        Assert.Single(updateEvents.Select(item => item.InstanceId).Distinct());

        var stale = new HttpRequestMessage(HttpMethod.Put, $"/products/{fixture.Id}") { Content = JsonContent("Stale") };
        stale.Headers.TryAddWithoutValidation("If-Match", tag);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await fixture.Client.SendAsync(stale)).StatusCode);
        var staleEvents = recorder.Drain();
        Assert.Equal(["Request", "Conflict"], staleEvents.Select(item => item.Phase));
        Assert.Equal(ConcurrencyConflictKind.PreconditionFailed, staleEvents[1].Kind);

        using var scope = fixture.Server.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TestContext>();
        var product = await db.Products.FindAsync(fixture.Id);
        Assert.NotNull(product);
        product.Name = "Sync background";
        product.Version = Guid.NewGuid().ToByteArray();
        Assert.Equal(1, db.SaveChanges());
        var backgroundEvents = recorder.Drain();
        Assert.Equal(["Saving"], backgroundEvents.Select(item => item.Phase));
        Assert.False(backgroundEvents[0].HasHttpPrecondition);

        var minimal = await fixture.Client.GetAsync($"/minimal/products/{fixture.Id}");
        var minimalTag = minimal.Headers.ETag!.ToString();
        var minimalReadEvents = recorder.Drain();
        Assert.Equal(["Request", "Response"], minimalReadEvents.Select(item => item.Phase));
        Assert.Single(minimalReadEvents.Select(item => item.InstanceId).Distinct());
        var minimalUpdate = new HttpRequestMessage(HttpMethod.Put, $"/minimal/products/{fixture.Id}") { Content = JsonContent("Minimal observer") };
        minimalUpdate.Headers.TryAddWithoutValidation("If-Match", minimalTag);
        Assert.Equal(HttpStatusCode.NoContent, (await fixture.Client.SendAsync(minimalUpdate)).StatusCode);
        Assert.Equal(["Request", "SavingAsync", "Response"], recorder.Drain().Select(item => item.Phase));

        var created = await fixture.Client.PostAsync("/products/combined", JsonContent("Observed create"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var createEvents = recorder.Drain();
        Assert.Equal(["Request", "SavingAsync", "Response"], createEvents.Select(item => item.Phase));
        Assert.Single(createEvents.Select(item => item.InstanceId).Distinct());

        var syncTag = (await fixture.Client.GetAsync($"/products/{fixture.Id}")).Headers.ETag!.ToString();
        recorder.Clear();
        var syncUpdate = new HttpRequestMessage(HttpMethod.Put, $"/products/{fixture.Id}/sync-observer") { Content = JsonContent("Sync observer") };
        syncUpdate.Headers.TryAddWithoutValidation("If-Match", syncTag);
        Assert.Equal(HttpStatusCode.NoContent, (await fixture.Client.SendAsync(syncUpdate)).StatusCode);
        var syncEvents = recorder.Drain();
        Assert.Equal(["Request", "Saving", "Response"], syncEvents.Select(item => item.Phase));
        Assert.Single(syncEvents.Select(item => item.InstanceId).Distinct());
        Assert.True(syncEvents[1].HasHttpPrecondition);
    }

    [Fact]
    public async Task Observer_configured_for_one_context_does_not_run_for_another()
    {
        await using var fixture = await Fixture.Create(twoContexts: true, observe: true);
        var recorder = fixture.Server.Services.GetRequiredService<ObservationRecorder>();
        recorder.Clear();
        using var scope = fixture.Server.Services.CreateScope();
        var secondary = scope.ServiceProvider.GetRequiredService<SecondaryContext>();
        var product = await secondary.Products.FindAsync(fixture.Id);
        Assert.NotNull(product);
        product.Name = "Secondary context";
        product.Version = Guid.NewGuid().ToByteArray();
        Assert.Equal(1, await secondary.SaveChangesAsync());
        Assert.Empty(recorder.Drain());
    }

    [Fact]
    public async Task Multiple_modified_entities_fail_before_any_write()
    {
        await using var fixture = await Fixture.Create();
        var tag = (await fixture.Client.GetAsync($"/products/{fixture.Id}")).Headers.ETag!.ToString();
        var request = new HttpRequestMessage(HttpMethod.Put, $"/products/{fixture.Id}/bulk") { Content = JsonContent("Both") };
        request.Headers.TryAddWithoutValidation("If-Match", tag);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Client.SendAsync(request));
        Assert.Contains("multiple protected entities", error.Message);
        using var scope = fixture.Server.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TestContext>();
        Assert.Equal("Original", (await db.Products.FindAsync(fixture.Id))!.Name);
        Assert.Equal("Second", (await db.Products.FindAsync(fixture.OtherId))!.Name);
    }

    [Fact]
    public async Task Multiple_contexts_require_explicit_endpoint_selection()
    {
        await using var fixture = await Fixture.Create(twoContexts: true);
        var tracked = await fixture.Client.GetAsync($"/products/{fixture.Id}");
        Assert.Equal(HttpStatusCode.OK, tracked.StatusCode);
        Assert.NotNull(tracked.Headers.ETag);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Client.GetAsync($"/products/{fixture.Id}/ambiguous"));
        Assert.Contains("Specify ContextType", error.Message);
    }

    [Fact]
    public async Task Protected_save_detects_changes_when_automatic_detection_is_disabled()
    {
        await using var fixture = await Fixture.Create();
        var before = (await fixture.Client.GetAsync($"/products/{fixture.Id}")).Headers.ETag!.ToString();
        var update = new HttpRequestMessage(HttpMethod.Put, $"/products/{fixture.Id}/no-detect") { Content = JsonContent("Changed") };
        update.Headers.TryAddWithoutValidation("If-Match", before);
        Assert.Equal(HttpStatusCode.NoContent, (await fixture.Client.SendAsync(update)).StatusCode);
        Assert.NotEqual(before, (await fixture.Client.GetAsync($"/products/{fixture.Id}")).Headers.ETag!.ToString());
    }

    [Fact]
    public async Task Guid_route_key_accepts_equivalent_formats()
    {
        await using var fixture = await Fixture.Create();
        var compact = fixture.Id.ToString("N");
        var tag = (await fixture.Client.GetAsync($"/products/{compact}")).Headers.ETag!.ToString();
        var update = new HttpRequestMessage(HttpMethod.Put, $"/products/{compact}") { Content = JsonContent("Compact key") };
        update.Headers.TryAddWithoutValidation("If-Match", tag);
        Assert.Equal(HttpStatusCode.NoContent, (await fixture.Client.SendAsync(update)).StatusCode);
    }

    private static StringContent JsonContent(string name) => new(System.Text.Json.JsonSerializer.Serialize(name), System.Text.Encoding.UTF8, "application/json");

    public sealed class Product : IConcurrencyEntity
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public byte[] Version { get; set; } = [];
    }

    public sealed class SampleDefaultsVersion : IConcurrencyEntity
    {
        public int Id { get; set; }
        public string Value { get; set; } = string.Empty;
        public byte[] Version { get; set; } = [];
    }

    public sealed class SampleExternalHandle : IConcurrencyEntity
    {
        public int Id { get; set; }
        public string Handle { get; set; } = string.Empty;
        public byte[] Version { get; set; } = [];
    }

    public sealed record ProductDto(Guid Id, string Name);

    public abstract class BaseResource : IConcurrencyEntity
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public byte[] Version { get; set; } = [];
    }

    public sealed class DerivedResource : BaseResource;

    public sealed class TestContext(DbContextOptions<TestContext> options) : DbContext(options)
    {
        public DbSet<Product> Products => Set<Product>();
        public DbSet<SampleDefaultsVersion> SampleDefaults => Set<SampleDefaultsVersion>();
        public DbSet<SampleExternalHandle> SampleExternalHandles => Set<SampleExternalHandle>();
        public DbSet<BaseResource> Resources => Set<BaseResource>();
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Product>().Property(product => product.Version).IsConcurrencyToken();
            modelBuilder.Entity<SampleDefaultsVersion>().Property(item => item.Version).IsConcurrencyToken();
            modelBuilder.Entity<SampleExternalHandle>().Property(item => item.Version).IsConcurrencyToken();
            modelBuilder.Entity<BaseResource>().Property(resource => resource.Version).IsConcurrencyToken();
            modelBuilder.Entity<DerivedResource>();
        }
    }

    public sealed class SecondaryContext(DbContextOptions<SecondaryContext> options) : DbContext(options)
    {
        public DbSet<Product> Products => Set<Product>();
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Product>().Property(product => product.Version).IsConcurrencyToken();
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private Fixture(SqliteConnection connection, TestServer server, Guid id, Guid otherId)
        {
            Connection = connection;
            Server = server;
            Client = server.CreateClient();
            Id = id;
            OtherId = otherId;
        }

        public SqliteConnection Connection { get; }
        public TestServer Server { get; }
        public HttpClient Client { get; }
        public Guid Id { get; }
        public Guid OtherId { get; }

        public static async Task<Fixture> Create(bool twoContexts = false, bool observe = false)
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var server = new TestServer(new WebHostBuilder()
                .ConfigureServices(services =>
                {
                    services.AddRouting();
                    services.AddControllers().AddApplicationPart(typeof(ProductsController).Assembly);
                    if (observe)
                    {
                        services.AddSingleton<ObservationRecorder>();
                        services.AddConcurrencyGuard<TestContext>(options => options.AddInterceptor<RecordingInterceptor>());
                    }
                    else services.AddConcurrencyGuard<TestContext>();
                    services.AddDbContext<TestContext>((sp, options) => options.UseSqlite(connection).UseConcurrencyGuard(sp));
                    if (twoContexts)
                    {
                        services.AddConcurrencyGuard<SecondaryContext>();
                        services.AddDbContext<SecondaryContext>((sp, options) => options.UseSqlite(connection).UseConcurrencyGuard(sp));
                    }
                })
                .Configure(app =>
                {
                    app.UseRouting();
                    app.UseEndpoints(endpoints =>
                    {
                        endpoints.MapControllers();
                        endpoints.MapGet("/minimal/sample-defaults", async (TestContext db) =>
                        {
                            var row = await db.SampleDefaults.FindAsync(1);
                            return row is null ? Results.NotFound() : Results.Ok(row.Value);
                        }).WithConcurrencyETag<TestContext, SampleDefaultsVersion>(routeKey: "");
                        endpoints.MapPut("/minimal/sample-defaults", async (HttpRequest request, TestContext db) =>
                        {
                            var row = await db.SampleDefaults.FindAsync(1);
                            if (row is null) return Results.NotFound();
                            row.Value = (await request.ReadFromJsonAsync<string>())!;
                            row.Version = Guid.NewGuid().ToByteArray();
                            await db.SaveChangesAsync();
                            return Results.NoContent();
                        }).WithConcurrencyETag<TestContext, SampleDefaultsVersion>(routeKey: "");
                        endpoints.MapGet("/minimal/products/{id:guid}", async (Guid id, TestContext db) =>
                        {
                            var product = await db.Products.FindAsync(id);
                            return product is null ? Results.NotFound() : Results.Ok(product);
                        }).WithConcurrencyETag<TestContext, Product>();
                        endpoints.MapGet("/minimal/products/{id:guid}/empty", async (Guid id, TestContext db) =>
                        {
                            var product = await db.Products.FindAsync(id);
                            return product is null ? Results.NotFound() : Results.Ok();
                        }).WithConcurrencyETag<TestContext, Product>();
                        endpoints.MapPost("/minimal/products/{id:guid}/post-mutation", async (Guid id, HttpRequest request, TestContext db) =>
                        {
                            var product = await db.Products.FindAsync(id);
                            if (product is null) return Results.NotFound();
                            product.Name = (await request.ReadFromJsonAsync<string>())!;
                            product.Version = Guid.NewGuid().ToByteArray();
                            await db.SaveChangesAsync();
                            return Results.Ok(product);
                        }).WithConcurrencyETag<TestContext, Product>(); endpoints.MapPut("/minimal/products/{id:guid}", async (Guid id, HttpRequest request, TestContext db) =>
                        {
                            var product = await db.Products.FindAsync(id);
                            if (product is null) return Results.NotFound();
                            product.Name = (await request.ReadFromJsonAsync<string>())!;
                            product.Version = Guid.NewGuid().ToByteArray();
                            await db.SaveChangesAsync();
                            return Results.NoContent();
                        }).WithConcurrencyETag<TestContext, Product>();
                    });
                }));
            using var scope = server.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TestContext>();
            await db.Database.EnsureCreatedAsync();
            var id = Guid.NewGuid();
            var otherId = Guid.NewGuid();
            db.Products.Add(new Product { Id = id, Name = "Original", Version = Guid.NewGuid().ToByteArray() });
            db.SampleDefaults.Add(new SampleDefaultsVersion { Id = 1, Value = "Sample A", Version = Guid.NewGuid().ToByteArray() });
            db.Products.Add(new Product { Id = otherId, Name = "Second", Version = Guid.NewGuid().ToByteArray() });
            db.Resources.Add(new DerivedResource { Id = id, Name = "Original", Version = Guid.NewGuid().ToByteArray() });
            await db.SaveChangesAsync();
            return new Fixture(connection, server, id, otherId);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            Server.Dispose();
            await Connection.DisposeAsync();
        }
    }

    public sealed class ObservationRecorder
    {
        private readonly ConcurrentQueue<Observation> _events = new();

        public void Add(Observation item) => _events.Enqueue(item);

        public void Clear() => _ = Drain();

        public Observation[] Drain()
        {
            var items = new List<Observation>();
            while (_events.TryDequeue(out var item)) items.Add(item);
            return items.ToArray();
        }
    }

    public sealed record Observation(string Phase, Guid InstanceId, string? Tag = null,
        ConcurrencyConflictKind? Kind = null, bool HasHttpPrecondition = false);

    public sealed class RecordingInterceptor(ObservationRecorder recorder) : ConcurrencyGuardInterceptor
    {
        private readonly Guid _instanceId = Guid.NewGuid();

        public override ValueTask OnRequestAsync(ConcurrencyRequestContext context, CancellationToken cancellationToken)
        {
            recorder.Add(new Observation("Request", _instanceId));
            return ValueTask.CompletedTask;
        }

        public override void OnSavingChanges(ConcurrencySaveContext context) =>
            recorder.Add(new Observation("Saving", _instanceId, HasHttpPrecondition: context.HasHttpPrecondition));

        public override ValueTask OnSavingChangesAsync(ConcurrencySaveContext context, CancellationToken cancellationToken)
        {
            recorder.Add(new Observation("SavingAsync", _instanceId, HasHttpPrecondition: context.HasHttpPrecondition));
            return ValueTask.CompletedTask;
        }

        public override ValueTask OnResponseAsync(ConcurrencyResponseContext context, CancellationToken cancellationToken)
        {
            recorder.Add(new Observation("Response", _instanceId, context.ETag.ToString()));
            return ValueTask.CompletedTask;
        }

        public override ValueTask OnConflictAsync(ConcurrencyConflictContext context, CancellationToken cancellationToken)
        {
            recorder.Add(new Observation("Conflict", _instanceId, Kind: context.Kind));
            return ValueTask.CompletedTask;
        }
    }
}

[ApiController]
[Route("sample-defaults")]
public sealed class SampleDefaultsController(HttpTests.TestContext db) : ControllerBase
{
    [HttpGet]
    [ConcurrencyETag(typeof(HttpTests.SampleDefaultsVersion), RouteKey = "")]
    public async Task<IActionResult> Get()
    {
        var row = await db.SampleDefaults.FindAsync(1);
        return row is null ? NotFound() : Ok(row.Value);
    }

    [HttpPut]
    [ConcurrencyETag(typeof(HttpTests.SampleDefaultsVersion), RouteKey = "")]
    public async Task<IActionResult> Put([FromBody] string value)
    {
        var row = await db.SampleDefaults.FindAsync(1);
        if (row is null) return NotFound();
        row.Value = value;
        row.Version = Guid.NewGuid().ToByteArray();
        await db.SaveChangesAsync();
        return NoContent();
    }
}

[ApiController]
[Route("sample-external-handle")]
public sealed class SampleExternalHandleController(HttpTests.TestContext db) : ControllerBase
{
    [HttpGet]
    [ConcurrencyETag(typeof(HttpTests.SampleExternalHandle), RouteKey = "")]
    public async Task<IActionResult> Get()
    {
        var row = await db.SampleExternalHandles.FindAsync(1);
        return row is null ? NotFound() : Ok(row.Handle);
    }

    [HttpPut]
    [ConcurrencyETag(typeof(HttpTests.SampleExternalHandle), RouteKey = "", AllowCreateIfAbsent = true)]
    public async Task<IActionResult> Put([FromBody] string handle)
    {
        var row = await db.SampleExternalHandles.FindAsync(1);
        if (row is null)
        {
            db.SampleExternalHandles.Add(new HttpTests.SampleExternalHandle
            { Id = 1, Handle = handle, Version = Guid.NewGuid().ToByteArray() });
            await db.SaveChangesAsync();
            return StatusCode(201);
        }
        row.Handle = handle;
        row.Version = Guid.NewGuid().ToByteArray();
        await db.SaveChangesAsync();
        return NoContent();
    }
}

[ApiController]
[Route("resources")]
public sealed class ResourcesController(HttpTests.TestContext db) : ControllerBase
{
    [HttpGet("{id:guid}")]
    [ConcurrencyETag(typeof(HttpTests.BaseResource), ContextType = typeof(HttpTests.TestContext))]
    public async Task<IActionResult> Get(Guid id)
    {
        var resource = await db.Resources.FindAsync(id);
        return resource is null ? NotFound() : Ok(resource);
    }

    [HttpPut("{id:guid}")]
    [ConcurrencyETag(typeof(HttpTests.BaseResource), ContextType = typeof(HttpTests.TestContext))]
    public async Task<IActionResult> Put(Guid id, [FromBody] string name)
    {
        var resource = await db.Resources.FindAsync(id);
        if (resource is null) return NotFound();
        resource.Name = name;
        resource.Version = Guid.NewGuid().ToByteArray();
        await db.SaveChangesAsync();
        return NoContent();
    }
}

[ApiController]
[Route("products")]
public sealed class ProductsController(HttpTests.TestContext db, IETagAssociation associations) : ControllerBase
{
    [HttpPut("{id:guid}/sync-observer")]
    [ConcurrencyETag(typeof(HttpTests.Product), ContextType = typeof(HttpTests.TestContext))]
    public async Task<IActionResult> PutSyncObserver(Guid id, [FromBody] string name)
    {
        var product = await db.Products.FindAsync(id);
        if (product is null) return NotFound();
        product.Name = name;
        product.Version = Guid.NewGuid().ToByteArray();
        db.SaveChanges();
        return NoContent();
    }

    [HttpPost("{id:guid}/post-mutation")]
    [ConcurrencyETag(typeof(HttpTests.Product), ContextType = typeof(HttpTests.TestContext))]
    public async Task<IActionResult> PostMutation(Guid id, [FromBody] string name)
    {
        var product = await db.Products.FindAsync(id);
        if (product is null) return NotFound();
        product.Name = name;
        product.Version = Guid.NewGuid().ToByteArray();
        await db.SaveChangesAsync();
        return Ok(product);
    }
    [HttpPost("combined")]
    [ConcurrencyETag(typeof(HttpTests.Product), ContextType = typeof(HttpTests.TestContext))]
    public async Task<IActionResult> CreateCombined([FromBody] string name)
    {
        var product = new HttpTests.Product { Id = Guid.NewGuid(), Name = name, Version = Guid.NewGuid().ToByteArray() };
        db.Products.Add(product);
        await db.SaveChangesAsync();
        return StatusCode(201);
    }

    [HttpGet("{id:guid}/combined")]
    [ConcurrencyETag(typeof(HttpTests.Product), ContextType = typeof(HttpTests.TestContext))]
    public async Task<IActionResult> GetCombined(Guid id)
    {
        var product = await db.Products.FindAsync(id);
        return product is null ? NotFound() : Ok();
    }

    [HttpPut("{id:guid}/combined")]
    [ConcurrencyETag(typeof(HttpTests.Product), ContextType = typeof(HttpTests.TestContext))]
    public async Task<IActionResult> PutCombined(Guid id, [FromBody] string name)
    {
        var product = await db.Products.FindAsync(id);
        if (product is null) return NotFound();
        product.Name = name;
        product.Version = Guid.NewGuid().ToByteArray();
        await db.SaveChangesAsync();
        return NoContent();
    }

    [HttpGet("{id:guid}/empty")]
    [ConcurrencyETag(typeof(HttpTests.Product), ContextType = typeof(HttpTests.TestContext))]
    public async Task<IActionResult> GetEmpty(Guid id)
    {
        var product = await db.Products.FindAsync(id);
        return product is null ? NotFound() : Ok();
    }

    [HttpGet("{id:guid}/dto-resource")]
    [ConcurrencyETag(typeof(HttpTests.Product), ContextType = typeof(HttpTests.TestContext))]
    public async Task<IActionResult> GetDtoResource(Guid id)
    {
        var product = await db.Products.FindAsync(id);
        return product is null ? NotFound() : Ok(new HttpTests.ProductDto(product.Id, product.Name));
    }

    [HttpGet("{id:guid}/wrong-resource")]
    [ConcurrencyETag(typeof(HttpTests.Product), ContextType = typeof(HttpTests.TestContext))]
    public async Task<IActionResult> GetWrongResource(Guid id)
    {
        _ = await db.Products.SingleAsync(product => product.Id != id);
        return Ok();
    }

    [HttpGet("{id:guid}")]
    [ConcurrencyETag(typeof(HttpTests.Product), ContextType = typeof(HttpTests.TestContext))]
    public async Task<IActionResult> Get(Guid id)
    {
        var product = await db.Products.FindAsync(id);
        return product is null ? NotFound() : Ok(product);
    }

    [HttpGet("{id:guid}/ambiguous")]
    [ConcurrencyETag(typeof(HttpTests.Product))]
    public async Task<IActionResult> GetAmbiguous(Guid id)
    {
        var product = await db.Products.FindAsync(id);
        return product is null ? NotFound() : Ok(product);
    }

    [HttpGet("{id:guid}/no-tracking")]
    [ConcurrencyETag(typeof(HttpTests.Product), ContextType = typeof(HttpTests.TestContext))]
    public async Task<IActionResult> GetNoTracking(Guid id)
    {
        var product = await db.Products.AsNoTracking().SingleOrDefaultAsync(product => product.Id == id);
        return product is null ? NotFound() : Ok(product);
    }

    [HttpGet("{id:guid}/dto")]
    [ConcurrencyETag(typeof(HttpTests.Product), ContextType = typeof(HttpTests.TestContext))]
    public async Task<IActionResult> GetDto(Guid id)
    {
        var dto = await db.Products.Where(product => product.Id == id)
            .Select(product => new { product.Id, product.Name }).SingleOrDefaultAsync();
        return dto is null ? NotFound() : Ok(dto);
    }

    [HttpGet("{id:guid}/dto-associated")]
    [ConcurrencyETag(typeof(HttpTests.Product), ContextType = typeof(HttpTests.TestContext))]
    public async Task<IActionResult> GetDtoAssociated(Guid id)
    {
        var projection = await db.Products.AsNoTracking().Where(product => product.Id == id)
            .Select(product => new { product.Id, product.Name, product.Version }).SingleOrDefaultAsync();
        if (projection is null) return NotFound();
        var dto = new HttpTests.ProductDto(projection.Id, projection.Name);
        associations.Associate(dto, projection.Version);
        return Ok(dto);
    }

    [HttpPut("{id:guid}")]
    [ConcurrencyETag(typeof(HttpTests.Product), ContextType = typeof(HttpTests.TestContext))]
    public async Task<IActionResult> Put(Guid id, [FromBody] string name)
    {
        var product = await db.Products.FindAsync(id);
        if (product is null) return NotFound();
        product.Name = name;
        product.Version = Guid.NewGuid().ToByteArray();
        await db.SaveChangesAsync();
        return NoContent();
    }

    [HttpPut("{id:guid}/bulk")]
    [ConcurrencyETag(typeof(HttpTests.Product), ContextType = typeof(HttpTests.TestContext))]
    public async Task<IActionResult> PutTwo(Guid id, [FromBody] string name)
    {
        var product = await db.Products.FindAsync(id);
        if (product is null) return NotFound();
        var other = await db.Products.SingleAsync(candidate => candidate.Id != id);
        product.Name = name;
        other.Name = name;
        product.Version = Guid.NewGuid().ToByteArray();
        other.Version = Guid.NewGuid().ToByteArray();
        await db.SaveChangesAsync();
        return NoContent();
    }

    [HttpPut("{id:guid}/no-detect")]
    [ConcurrencyETag(typeof(HttpTests.Product), ContextType = typeof(HttpTests.TestContext))]
    public async Task<IActionResult> PutWithoutAutomaticDetection(Guid id, [FromBody] string name)
    {
        var product = await db.Products.FindAsync(id);
        if (product is null) return NotFound();
        db.ChangeTracker.AutoDetectChangesEnabled = false;
        product.Name = name;
        product.Version = Guid.NewGuid().ToByteArray();
        await db.SaveChangesAsync();
        return NoContent();
    }
}
