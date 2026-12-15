using ConcurrencyGuard.AspNetCore;
using ConcurrencyGuard.EntityFrameworkCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Data.SqlClient;
using System.Data.Common;
using Xunit;

namespace ConcurrencyGuard.Tests;

public sealed class SqlServerTests
{
    [Fact]
    public async Task Database_generates_shadow_and_clr_rowversions_and_rejects_racing_updates()
    {
        var server = Environment.GetEnvironmentVariable("CONCURRENCYGUARD_SQLSERVER");
        if (string.IsNullOrWhiteSpace(server)) return;
        var masterConnection = new SqlConnectionStringBuilder(server) { InitialCatalog = "master" }.ConnectionString;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await using var readiness = new SqlConnection(masterConnection);
                await readiness.OpenAsync();
                break;
            }
            catch (SqlException) when (attempt < 59)
            {
                await Task.Delay(TimeSpan.FromSeconds(1));
            }
        }
        var databaseName = "ConcurrencyGuard_" + Guid.NewGuid().ToString("N");
        var connection = $"{server};Database={databaseName}";
        var commands = new CommandCapture();
        var services = new ServiceCollection();
        services.AddConcurrencyGuard<TestContext>();
        services.AddDbContext<TestContext>((sp, options) =>
            options.UseSqlServer(connection).AddInterceptors(commands).UseConcurrencyGuard(sp));
        using var provider = services.BuildServiceProvider(validateScopes: true);

        using var setupScope = provider.CreateScope();
        var setup = setupScope.ServiceProvider.GetRequiredService<TestContext>();
        try
        {
            await setup.Database.EnsureCreatedAsync();
            var id = Guid.NewGuid();
            setup.Products.Add(new Product { Id = id, Name = "Original" });
            setup.ClrProducts.Add(new ClrProduct { Id = Guid.NewGuid(), Name = "CLR" });
            await setup.SaveChangesAsync();
            Assert.NotEmpty((byte[])setup.Entry(setup.Products.Local.Single()).Property("RowVersion").CurrentValue!);
            Assert.NotEmpty(setup.ClrProducts.Local.Single().RowVersion);

            using var firstScope = provider.CreateScope();
            using var secondScope = provider.CreateScope();
            var first = firstScope.ServiceProvider.GetRequiredService<TestContext>();
            var second = secondScope.ServiceProvider.GetRequiredService<TestContext>();
            var firstProduct = await first.Products.FindAsync(id);
            var secondProduct = await second.Products.FindAsync(id);
            Assert.NotNull(firstProduct);
            Assert.NotNull(secondProduct);
            var before = ConcurrencyTokenResolver.GetCurrentETag(first.Entry(firstProduct));
            first.ChangeTracker.AutoDetectChangesEnabled = false;
            firstProduct.Name = "First";
            first.ChangeTracker.DetectChanges();
            Assert.Equal(EntityState.Modified, first.Entry(firstProduct).State);
            Assert.Equal(1, await first.SaveChangesAsync());
            var after = ConcurrencyTokenResolver.GetCurrentETag(first.Entry(firstProduct));
            Assert.NotEqual(before, after);
            secondProduct.Name = "Stale";
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
            Assert.Contains(commands.Commands, sql => sql.Contains("UPDATE [Products]", StringComparison.OrdinalIgnoreCase) &&
                                                     sql.Contains("[RowVersion]", StringComparison.OrdinalIgnoreCase) &&
                                                     sql.Contains("WHERE", StringComparison.OrdinalIgnoreCase));

            using var httpServer = new TestServer(new WebHostBuilder()
                .ConfigureServices(httpServices =>
                {
                    httpServices.AddRouting();
                    httpServices.AddControllers().AddApplicationPart(typeof(SqlProductsController).Assembly);
                    httpServices.AddConcurrencyGuard<TestContext>();
                    httpServices.AddDbContext<TestContext>((sp, options) => options.UseSqlServer(connection).UseConcurrencyGuard(sp));
                })
                .Configure(app =>
                {
                    app.UseRouting();
                    app.UseEndpoints(endpoints => endpoints.MapControllers());
                }));
            using var client = httpServer.CreateClient();
            using var verificationScope = provider.CreateScope();
            var verification = verificationScope.ServiceProvider.GetRequiredService<TestContext>();
            var create = await client.PostAsync("/sql-products", new StringContent("\"Created\"", System.Text.Encoding.UTF8, "application/json"));
            Assert.Equal(System.Net.HttpStatusCode.Created, create.StatusCode);
            var createdTag = create.Headers.ETag?.ToString();
            Assert.NotNull(createdTag);
            using (var createdJson = System.Text.Json.JsonDocument.Parse(await create.Content.ReadAsStringAsync()))
            {
                var createdId = createdJson.RootElement.GetProperty("id").GetGuid();
                Assert.Equal(createdTag, (await client.GetAsync($"/sql-products/{createdId}")).Headers.ETag?.ToString());
                Assert.Equal(createdTag, ETag.FromToken(await verification.Products.Where(product => product.Id == createdId)
                    .Select(product => EF.Property<byte[]>(product, "RowVersion")).SingleAsync()).ToString());
            }
            var get = await client.GetAsync($"/sql-products/{id}");
            Assert.Equal(System.Net.HttpStatusCode.OK, get.StatusCode);
            var httpTag = get.Headers.ETag!.ToString();
            var dtoResponse = await client.GetAsync($"/sql-products/{id}/dto");
            Assert.Equal(httpTag, dtoResponse.Headers.ETag!.ToString());
            var noTrackingError = await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetAsync($"/sql-products/{id}/no-tracking"));
            Assert.Contains("exactly one tracked resource", noTrackingError.Message);
            var trackedDto = await client.GetAsync($"/sql-products/{id}/dto-tracked");
            Assert.Equal(httpTag, trackedDto.Headers.ETag?.ToString());
            var emptyByResource = await client.GetAsync($"/sql-products/{id}/empty");
            Assert.Equal(httpTag, emptyByResource.Headers.ETag?.ToString());
            var dtoPut = new HttpRequestMessage(HttpMethod.Put, $"/sql-products/{id}/dto")
            {
                Content = System.Net.Http.Json.JsonContent.Create(new SqlProductDto(id, "DTO update"))
            };
            dtoPut.Headers.TryAddWithoutValidation("If-Match", httpTag);
            var dtoSaved = await client.SendAsync(dtoPut);
            Assert.Equal(System.Net.HttpStatusCode.NoContent, dtoSaved.StatusCode);
            Assert.NotNull(dtoSaved.Headers.ETag);
            Assert.NotEqual(httpTag, dtoSaved.Headers.ETag?.ToString());
            var dtoUpdated = await client.GetAsync($"/sql-products/{id}");
            Assert.Equal(dtoSaved.Headers.ETag?.ToString(), dtoUpdated.Headers.ETag?.ToString());
            httpTag = dtoUpdated.Headers.ETag!.ToString();
            var detachedRequest = new HttpRequestMessage(HttpMethod.Put, $"/sql-products/{id}/detached")
            {
                Content = new StringContent("\"Detached\"", System.Text.Encoding.UTF8, "application/json")
            };
            detachedRequest.Headers.TryAddWithoutValidation("If-Match", httpTag);
            var detachedError = await Assert.ThrowsAsync<InvalidOperationException>(() => client.SendAsync(detachedRequest));
            Assert.Contains("no trustworthy concurrency token", detachedError.Message);
            var put = new HttpRequestMessage(HttpMethod.Put, $"/sql-products/{id}")
            {
                Content = new StringContent("\"HTTP update\"", System.Text.Encoding.UTF8, "application/json")
            };
            put.Headers.TryAddWithoutValidation("If-Match", httpTag);
            var putSaved = await client.SendAsync(put);
            Assert.Equal(System.Net.HttpStatusCode.NoContent, putSaved.StatusCode);
            Assert.NotEqual(httpTag, putSaved.Headers.ETag?.ToString());
            Assert.Equal(putSaved.Headers.ETag?.ToString(), ETag.FromToken(await verification.Products
                .Where(product => product.Id == id).Select(product => EF.Property<byte[]>(product, "RowVersion")).SingleAsync()).ToString());
            var nextGet = await client.GetAsync($"/sql-products/{id}");
            Assert.Equal(putSaved.Headers.ETag?.ToString(), nextGet.Headers.ETag!.ToString());
            var staleHttp = new HttpRequestMessage(HttpMethod.Put, $"/sql-products/{id}")
            {
                Content = new StringContent("\"Stale HTTP\"", System.Text.Encoding.UTF8, "application/json")
            };
            staleHttp.Headers.TryAddWithoutValidation("If-Match", httpTag);
            Assert.Equal(System.Net.HttpStatusCode.PreconditionFailed, (await client.SendAsync(staleHttp)).StatusCode);

            var postUrl = $"/sql-products/{id}/refresh";
            Assert.Equal((System.Net.HttpStatusCode)428,
                (await client.PostAsync(postUrl, new StringContent("\"Missing\"", System.Text.Encoding.UTF8, "application/json"))).StatusCode);
            var currentTag = nextGet.Headers.ETag!.ToString();
            var refresh = new HttpRequestMessage(HttpMethod.Post, postUrl)
            {
                Content = new StringContent("\"Refreshed\"", System.Text.Encoding.UTF8, "application/json")
            };
            refresh.Headers.TryAddWithoutValidation("If-Match", currentTag);
            var refreshed = await client.SendAsync(refresh);
            Assert.Equal(System.Net.HttpStatusCode.OK, refreshed.StatusCode);
            Assert.NotEqual(currentTag, refreshed.Headers.ETag?.ToString());
            Assert.Equal(refreshed.Headers.ETag?.ToString(), ETag.FromToken(await verification.Products
                .Where(product => product.Id == id).Select(product => EF.Property<byte[]>(product, "RowVersion")).SingleAsync()).ToString());
            Assert.Equal(refreshed.Headers.ETag?.ToString(),
                (await client.GetAsync($"/sql-products/{id}")).Headers.ETag?.ToString());
            var staleRefresh = new HttpRequestMessage(HttpMethod.Post, postUrl)
            {
                Content = new StringContent("\"Stale\"", System.Text.Encoding.UTF8, "application/json")
            };
            staleRefresh.Headers.TryAddWithoutValidation("If-Match", currentTag);
            Assert.Equal(System.Net.HttpStatusCode.PreconditionFailed, (await client.SendAsync(staleRefresh)).StatusCode);

            var approveUrl = $"/sql-products/{id}/approve";
            var approved = new HttpRequestMessage(HttpMethod.Post, approveUrl)
            {
                Content = new StringContent("\"Approved\"", System.Text.Encoding.UTF8, "application/json")
            };
            approved.Headers.TryAddWithoutValidation("If-Match", refreshed.Headers.ETag!.ToString());
            var approval = await client.SendAsync(approved);
            Assert.Equal(System.Net.HttpStatusCode.OK, approval.StatusCode);
            Assert.Equal(approval.Headers.ETag?.ToString(), ETag.FromToken(await verification.Products
                .Where(product => product.Id == id).Select(product => EF.Property<byte[]>(product, "RowVersion")).SingleAsync()).ToString());
            Assert.Equal(approval.Headers.ETag?.ToString(),
                (await client.GetAsync($"/sql-products/{id}")).Headers.ETag?.ToString());
            Assert.Equal(1, await verification.ApprovalAttempts.CountAsync(attempt => attempt.ProductId == id));
            var staleApproval = new HttpRequestMessage(HttpMethod.Post, approveUrl)
            {
                Content = new StringContent("\"Stale approval\"", System.Text.Encoding.UTF8, "application/json")
            };
            staleApproval.Headers.TryAddWithoutValidation("If-Match", refreshed.Headers.ETag!.ToString());
            Assert.Equal(System.Net.HttpStatusCode.PreconditionFailed, (await client.SendAsync(staleApproval)).StatusCode);
            Assert.Equal(1, await verification.ApprovalAttempts.CountAsync(attempt => attempt.ProductId == id));
        }
        finally
        {
            await setup.Database.EnsureDeletedAsync();
        }
    }

    public sealed class Product : IConcurrencyEntity
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = string.Empty;
    }

    public sealed class ClrProduct : IConcurrencyEntity
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public byte[] RowVersion { get; set; } = [];
    }

    public sealed class ApprovalAttempt : IConcurrencyEntity
    {
        public Guid Id { get; set; }
        public Guid ProductId { get; set; }
    }

    public sealed class TestContext(DbContextOptions<TestContext> options) : DbContext(options)
    {
        public DbSet<Product> Products => Set<Product>();
        public DbSet<ApprovalAttempt> ApprovalAttempts => Set<ApprovalAttempt>();
        public DbSet<ClrProduct> ClrProducts => Set<ClrProduct>();
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<ClrProduct>().Property(entity => entity.RowVersion).IsRowVersion();
    }

    private sealed class CommandCapture : DbCommandInterceptor
    {
        public List<string> Commands { get; } = [];

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Commands.Add(command.CommandText);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }
}

[ApiController]
[Route("sql-products")]
public sealed class SqlProductsController(SqlServerTests.TestContext db, IETagAssociation associations) : ControllerBase
{

    [HttpPost("{id:guid}/approve")]
    [ConcurrencyETag(typeof(SqlServerTests.Product))]
    public async Task<IActionResult> Approve(Guid id, [FromBody] string name)
    {
        var product = await db.Products.FindAsync(id);
        if (product is null) return NotFound();
        product.Name = name;
        db.ApprovalAttempts.Add(new SqlServerTests.ApprovalAttempt { Id = Guid.NewGuid(), ProductId = id });
        await db.SaveChangesAsync();
        return Ok();
    }

    [HttpPost]
    [ConcurrencyETag(typeof(SqlServerTests.Product))]
    public async Task<IActionResult> Create([FromBody] string name)
    {
        var product = new SqlServerTests.Product { Id = Guid.NewGuid(), Name = name };
        db.Products.Add(product);
        await db.SaveChangesAsync();
        return CreatedAtAction(nameof(Get), new { id = product.Id }, product);
    }

    [HttpGet("{id:guid}")]
    [ConcurrencyETag(typeof(SqlServerTests.Product))]
    public async Task<IActionResult> Get(Guid id)
    {
        var product = await db.Products.FindAsync(id);
        return product is null ? NotFound() : Ok(product);
    }

    [HttpGet("{id:guid}/no-tracking")]
    [ConcurrencyETag(typeof(SqlServerTests.Product))]
    public async Task<IActionResult> GetNoTracking(Guid id)
    {
        var product = await db.Products.AsNoTracking().SingleOrDefaultAsync(product => product.Id == id);
        return product is null ? NotFound() : Ok(product);
    }

    [HttpGet("{id:guid}/dto")]
    [ConcurrencyETag(typeof(SqlServerTests.Product))]
    public async Task<IActionResult> GetDto(Guid id)
    {
        var row = await db.Products.AsNoTracking().Where(product => product.Id == id)
            .Select(product => new { product.Id, product.Name, Token = EF.Property<byte[]>(product, "RowVersion") })
            .SingleOrDefaultAsync();
        if (row is null) return NotFound();
        var dto = new SqlProductDto(row.Id, row.Name);
        associations.Associate(dto, row.Token);
        return Ok(dto);
    }

    [HttpGet("{id:guid}/dto-tracked")]
    [ConcurrencyETag(typeof(SqlServerTests.Product))]
    public async Task<IActionResult> GetTrackedDto(Guid id)
    {
        var product = await db.Products.FindAsync(id);
        return product is null ? NotFound() : Ok(new SqlProductDto(product.Id, product.Name));
    }

    [HttpGet("{id:guid}/empty")]
    [ConcurrencyETag(typeof(SqlServerTests.Product))]
    public async Task<IActionResult> GetEmpty(Guid id)
    {
        var product = await db.Products.FindAsync(id);
        return product is null ? NotFound() : Ok();
    }

    [HttpPut("{id:guid}/dto")]
    [ConcurrencyETag(typeof(SqlServerTests.Product))]
    public async Task<IActionResult> PutDto(Guid id, [FromBody] SqlProductDto input)
    {
        var product = await db.Products.FindAsync(id);
        if (product is null) return NotFound();
        if (input.Id != id) return BadRequest();
        product.Name = input.Name;
        await db.SaveChangesAsync();
        return NoContent();
    }

    [HttpPost("{id:guid}/refresh")]
    [ConcurrencyETag(typeof(SqlServerTests.Product))]
    public async Task<IActionResult> Refresh(Guid id, [FromBody] string name)
    {
        var product = await db.Products.FindAsync(id);
        if (product is null) return NotFound();
        product.Name = name;
        await db.SaveChangesAsync();
        return Ok();
    }

    [HttpPut("{id:guid}")]
    [ConcurrencyETag(typeof(SqlServerTests.Product))]
    public async Task<IActionResult> Put(Guid id, [FromBody] string name)
    {
        var product = await db.Products.FindAsync(id);
        if (product is null) return NotFound();
        product.Name = name;
        await db.SaveChangesAsync();
        return NoContent();
    }

    [HttpPut("{id:guid}/detached")]
    [ConcurrencyETag(typeof(SqlServerTests.Product))]
    public async Task<IActionResult> PutDetached(Guid id, [FromBody] string name)
    {
        var product = new SqlServerTests.Product { Id = id, Name = name };
        db.Attach(product);
        db.Entry(product).State = EntityState.Modified;
        await db.SaveChangesAsync();
        return NoContent();
    }
}

public sealed record SqlProductDto(Guid Id, string Name) : IConcurrencyEntity;
