using AutoMapper;
using AutoMapper.QueryableExtensions;
using ConcurrencyGuard.AutoMapper;
using ConcurrencyGuard.AspNetCore;
using ConcurrencyGuard.EntityFrameworkCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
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
                    httpServices.AddConcurrencyGuardAutoMapper();
                    httpServices.AddDbContext<TestContext>((sp, options) => options.UseSqlServer(connection).UseConcurrencyGuard(sp));
                })
                .Configure(app =>
                {
                    app.UseRouting();
                    app.UseEndpoints(endpoints => endpoints.MapControllers());
                }));
            using var client = httpServer.CreateClient();
            var create = await client.PostAsync("/sql-products", new StringContent("\"Created\"", System.Text.Encoding.UTF8, "application/json"));
            Assert.Equal(System.Net.HttpStatusCode.Created, create.StatusCode);
            var createdTag = create.Headers.ETag?.ToString();
            Assert.NotNull(createdTag);
            using (var createdJson = System.Text.Json.JsonDocument.Parse(await create.Content.ReadAsStringAsync()))
            {
                var createdId = createdJson.RootElement.GetProperty("id").GetGuid();
                Assert.Equal(createdTag, (await client.GetAsync($"/sql-products/{createdId}")).Headers.ETag?.ToString());
            }
            var get = await client.GetAsync($"/sql-products/{id}");
            Assert.Equal(System.Net.HttpStatusCode.OK, get.StatusCode);
            var httpTag = get.Headers.ETag!.ToString();
            var dtoResponse = await client.GetAsync($"/sql-products/{id}/dto");
            Assert.Equal(httpTag, dtoResponse.Headers.ETag!.ToString());
            var noTrackingError = await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetAsync($"/sql-products/{id}/no-tracking"));
            Assert.Contains("not uniquely tracked", noTrackingError.Message);
            var mappedError = await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetAsync($"/sql-products/{id}/automapper"));
            Assert.Contains("not uniquely tracked", mappedError.Message);
            var projectToError = await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetAsync($"/sql-products/{id}/project-to"));
            Assert.Contains("not uniquely tracked", projectToError.Message);
            var mappedResponse = await client.GetAsync($"/sql-products/{id}/automapper-associated");
            Assert.Equal(httpTag, mappedResponse.Headers.ETag?.ToString());
            var mappedPut = new HttpRequestMessage(HttpMethod.Put, $"/sql-products/{id}/automapper")
            {
                Content = System.Net.Http.Json.JsonContent.Create(new MappedProductDto { Id = id, Name = "Mapped update" })
            };
            mappedPut.Headers.TryAddWithoutValidation("If-Match", httpTag);
            Assert.Equal(System.Net.HttpStatusCode.NoContent, (await client.SendAsync(mappedPut)).StatusCode);
            var mappedUpdated = await client.GetAsync($"/sql-products/{id}");
            Assert.NotEqual(httpTag, mappedUpdated.Headers.ETag?.ToString());
            httpTag = mappedUpdated.Headers.ETag!.ToString();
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
            Assert.Equal(System.Net.HttpStatusCode.NoContent, (await client.SendAsync(put)).StatusCode);
            var nextGet = await client.GetAsync($"/sql-products/{id}");
            Assert.NotEqual(httpTag, nextGet.Headers.ETag!.ToString());
            var staleHttp = new HttpRequestMessage(HttpMethod.Put, $"/sql-products/{id}")
            {
                Content = new StringContent("\"Stale HTTP\"", System.Text.Encoding.UTF8, "application/json")
            };
            staleHttp.Headers.TryAddWithoutValidation("If-Match", httpTag);
            Assert.Equal(System.Net.HttpStatusCode.PreconditionFailed, (await client.SendAsync(staleHttp)).StatusCode);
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

    public sealed class TestContext(DbContextOptions<TestContext> options) : DbContext(options)
    {
        public DbSet<Product> Products => Set<Product>();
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
    private static readonly MapperConfiguration Mapping = new(cfg => cfg.CreateMap<SqlServerTests.Product, MappedProductDto>(), NullLoggerFactory.Instance);
    private static readonly MapperConfiguration UpdateMapping = new(cfg => cfg.CreateMap<MappedProductDto, SqlServerTests.Product>(), NullLoggerFactory.Instance);
    private static readonly MapperConfiguration MappingWithGuard = new(
        cfg => cfg.CreateMap<SqlServerTests.Product, MappedProductDto>()
            .AfterMap<ConcurrencyGuardMappingAction<SqlServerTests.Product, MappedProductDto, SqlServerTests.TestContext>>(),
        NullLoggerFactory.Instance);

    [HttpPost]
    [GenerateETag]
    public async Task<IActionResult> Create([FromBody] string name)
    {
        var product = new SqlServerTests.Product { Id = Guid.NewGuid(), Name = name };
        db.Products.Add(product);
        await db.SaveChangesAsync();
        return CreatedAtAction(nameof(Get), new { id = product.Id }, product);
    }

    [HttpGet("{id:guid}")]
    [GenerateETag]
    public async Task<IActionResult> Get(Guid id)
    {
        var product = await db.Products.FindAsync(id);
        return product is null ? NotFound() : Ok(product);
    }

    [HttpGet("{id:guid}/no-tracking")]
    [GenerateETag]
    public async Task<IActionResult> GetNoTracking(Guid id)
    {
        var product = await db.Products.AsNoTracking().SingleOrDefaultAsync(product => product.Id == id);
        return product is null ? NotFound() : Ok(product);
    }

    [HttpGet("{id:guid}/dto")]
    [GenerateETag]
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

    [HttpGet("{id:guid}/automapper")]
    [GenerateETag]
    public async Task<IActionResult> GetAutoMapper(Guid id)
    {
        var product = await db.Products.FindAsync(id);
        return product is null ? NotFound() : Ok(Mapping.CreateMapper().Map<MappedProductDto>(product));
    }

    [HttpGet("{id:guid}/automapper-associated")]
    [GenerateETag]
    public async Task<IActionResult> GetAutoMapperAssociated(Guid id)
    {
        var product = await db.Products.FindAsync(id);
        if (product is null) return NotFound();
        var mapper = MappingWithGuard.CreateMapper(type => HttpContext.RequestServices.GetRequiredService(type));
        return Ok(mapper.Map<MappedProductDto>(product));
    }

    [HttpGet("{id:guid}/project-to")]
    [GenerateETag]
    public async Task<IActionResult> GetProjectTo(Guid id)
    {
        var dto = await db.Products.Where(product => product.Id == id)
            .ProjectTo<MappedProductDto>(Mapping).SingleOrDefaultAsync();
        return dto is null ? NotFound() : Ok(dto);
    }

    [HttpPut("{id:guid}/automapper")]
    [RequireETag(typeof(SqlServerTests.Product))]
    public async Task<IActionResult> PutAutoMapper(Guid id, [FromBody] MappedProductDto input)
    {
        var product = await db.Products.FindAsync(id);
        if (product is null) return NotFound();
        if (input.Id != id) return BadRequest();
        UpdateMapping.CreateMapper().Map(input, product);
        await db.SaveChangesAsync();
        return NoContent();
    }

    [HttpPut("{id:guid}")]
    [RequireETag(typeof(SqlServerTests.Product))]
    public async Task<IActionResult> Put(Guid id, [FromBody] string name)
    {
        var product = await db.Products.FindAsync(id);
        if (product is null) return NotFound();
        product.Name = name;
        await db.SaveChangesAsync();
        return NoContent();
    }

    [HttpPut("{id:guid}/detached")]
    [RequireETag(typeof(SqlServerTests.Product))]
    public async Task<IActionResult> PutDetached(Guid id, [FromBody] string name)
    {
        var product = new SqlServerTests.Product { Id = id, Name = name };
        db.Attach(product);
        db.Entry(product).State = EntityState.Modified;
        await db.SaveChangesAsync();
        return NoContent();
    }
}

public sealed record SqlProductDto(Guid Id, string Name);

public sealed class MappedProductDto : IConcurrencyEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
}
