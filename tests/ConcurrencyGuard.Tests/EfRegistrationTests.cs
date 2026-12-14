using ConcurrencyGuard.AspNetCore;
using ConcurrencyGuard.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace ConcurrencyGuard.Tests;

public sealed class EfRegistrationTests
{
    [Fact]
    public async Task Base_resource_precondition_accepts_a_modified_derived_entity()
    {
        var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using (connection)
        {
            var accessor = new MutablePreconditionAccessor();
            var interceptor = new ConcurrencySaveChangesInterceptor(accessor, new EmptyDispatcher());
            var options = new DbContextOptionsBuilder<InheritedContext>()
                .UseSqlite(connection)
                .AddInterceptors(interceptor)
                .Options;
            await using var db = new InheritedContext(options);
            await db.Database.EnsureCreatedAsync();
            var entity = new DerivedResource { Id = Guid.NewGuid(), Name = "Before", Version = Guid.NewGuid().ToByteArray() };
            db.Resources.Add(entity);
            await db.SaveChangesAsync();

            accessor.Current = new ConcurrencyPrecondition(typeof(InheritedContext), typeof(BaseResource), entity.Id.ToString(), null);
            entity.Name = "After";
            var error = await Assert.ThrowsAsync<ConcurrencyPreconditionException>(() => db.SaveChangesAsync());
            Assert.Equal(428, error.StatusCode);
        }
    }

    private sealed class MutablePreconditionAccessor : IConcurrencyPreconditionAccessor
    {
        public ConcurrencyPrecondition? Current { get; set; }
    }

    private sealed class EmptyDispatcher : IConcurrencyGuardInterceptorDispatcher
    {
        public IReadOnlyList<IConcurrencyGuardInterceptor> ForContext(Type dbContextType) => [];
    }

    public abstract class BaseResource : IConcurrencyEntity
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public byte[] Version { get; set; } = [];
    }

    public sealed class DerivedResource : BaseResource;

    public sealed class InheritedContext(DbContextOptions<InheritedContext> options) : DbContext(options)
    {
        public DbSet<BaseResource> Resources => Set<BaseResource>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<BaseResource>().Property(entity => entity.Version).IsConcurrencyToken();
            modelBuilder.Entity<DerivedResource>();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Sql_server_discovers_marker_and_configures_shadow_rowversion(bool guardFirst)
    {
        var services = new ServiceCollection();
        if (guardFirst) services.AddConcurrencyGuard<TestContext>();
        services.AddDbContext<TestContext>((sp, options) =>
            options.UseSqlServer("Server=localhost;Database=ConcurrencyGuardTests;Trusted_Connection=True;TrustServerCertificate=True")
                   .UseConcurrencyGuard(sp));
        if (!guardFirst) services.AddConcurrencyGuard<TestContext>();
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        using var db = scope.ServiceProvider.GetRequiredService<TestContext>();
        var property = db.Model.FindEntityType(typeof(Product))!.FindProperty("RowVersion")!;
        Assert.True(property.IsShadowProperty());
        Assert.True(property.IsConcurrencyToken);
        Assert.Equal(ValueGenerated.OnAddOrUpdate, property.ValueGenerated);
        Assert.Equal("rowversion", property.GetColumnType());
        Assert.Null(db.Model.FindEntityType(typeof(Unmarked))!.FindProperty("RowVersion"));
        Assert.Null(db.Model.FindEntityType(typeof(ExistingToken))!.FindProperty("RowVersion"));
        Assert.True(db.Model.FindEntityType(typeof(ExistingToken))!.FindProperty(nameof(ExistingToken.Version))!.IsConcurrencyToken);
        var existingClr = db.Model.FindEntityType(typeof(PlainClrRowVersion))!.FindProperty("RowVersion")!;
        Assert.False(existingClr.IsShadowProperty());
        Assert.True(existingClr.IsConcurrencyToken);
        Assert.Equal("rowversion", existingClr.GetColumnType());
        Assert.Contains("[RowVersion] rowversion", db.Database.GenerateCreateScript(), StringComparison.OrdinalIgnoreCase);
        var designTimeModel = db.GetService<IDesignTimeModel>().Model;
        var operations = db.GetService<IMigrationsModelDiffer>().GetDifferences(null, designTimeModel.GetRelationalModel());
        var productTable = Assert.Single(operations.OfType<CreateTableOperation>(), operation => operation.Name == "Products");
        Assert.Equal("rowversion", Assert.Single(productTable.Columns, column => column.Name == "RowVersion").ColumnType);
    }

    [Fact]
    public void Registration_is_idempotent_and_preserves_existing_context_options()
    {
        var services = new ServiceCollection();
        services.AddConcurrencyGuard<TestContext>();
        services.AddConcurrencyGuard<TestContext>();
        services.AddDbContext<TestContext>((sp, options) =>
        {
            options.UseSqlite("Data Source=:memory:");
            options.UseConcurrencyGuard(sp).UseConcurrencyGuard(sp);
        });
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        using var db = scope.ServiceProvider.GetRequiredService<TestContext>();
        Assert.True(db.Database.IsSqlite());
        Assert.Equal("Data Source=:memory:", db.Database.GetDbConnection().ConnectionString);
        Assert.True(db.Model.FindEntityType(typeof(ExistingToken))!.FindProperty(nameof(ExistingToken.Version))!.IsConcurrencyToken);
    }

    [Fact]
    public void Observer_registration_is_scoped_and_idempotent()
    {
        var services = new ServiceCollection();
        services.AddConcurrencyGuard<TestContext>(options => options.AddInterceptor<NoopObserver>());
        services.AddConcurrencyGuard<TestContext>(options => options.AddInterceptor<NoopObserver>());
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IConcurrencyGuardInterceptorDispatcher>();
        Assert.Single(dispatcher.ForContext(typeof(TestContext)));
        Assert.Same(scope.ServiceProvider.GetRequiredService<NoopObserver>(), dispatcher.ForContext(typeof(TestContext))[0]);
    }

    [Fact]
    public void Observer_registration_rejects_singleton_lifetime()
    {
        var services = new ServiceCollection();
        services.AddSingleton<NoopObserver>();
        var error = Assert.Throws<InvalidOperationException>(() =>
            services.AddConcurrencyGuard<TestContext>(options => options.AddInterceptor<NoopObserver>()));
        Assert.Contains("must be scoped", error.Message);
    }

    [Fact]
    public async Task Missing_options_call_fails_at_host_start()
    {
        using var host = new HostBuilder().ConfigureServices(services =>
        {
            services.AddConcurrencyGuard<TestContext>();
            services.AddDbContext<TestContext>(options => options.UseSqlite("Data Source=:memory:"));
        }).Build();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync());
        Assert.Contains("UseConcurrencyGuard(services)", error.Message);
    }

    [Fact]
    public void Independent_design_time_options_install_the_model_convention()
    {
        var options = new DbContextOptionsBuilder<TestContext>()
            .UseSqlServer("Server=localhost;Database=DesignTimeOnly;Trusted_Connection=True;TrustServerCertificate=True")
            .UseConcurrencyGuard().Options;
        using var db = new TestContext((DbContextOptions<TestContext>)options);
        Assert.True(db.Model.FindEntityType(typeof(Product))!.FindProperty("RowVersion")!.IsShadowProperty());
        Assert.False(options.HasConcurrencyGuardInterceptor());
    }

    public sealed class Product : IConcurrencyEntity
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = string.Empty;
    }

    public sealed class NoopObserver : ConcurrencyGuardInterceptor;

    public sealed class ExistingToken : IConcurrencyEntity
    {
        public Guid Id { get; set; }
        public byte[] Version { get; set; } = [];
    }

    public sealed class Unmarked
    {
        public Guid Id { get; set; }
    }

    public sealed class PlainClrRowVersion : IConcurrencyEntity
    {
        public Guid Id { get; set; }
        public byte[] RowVersion { get; set; } = [];
    }

    public sealed class TestContext(DbContextOptions<TestContext> options) : DbContext(options)
    {
        public DbSet<Product> Products => Set<Product>();
        public DbSet<ExistingToken> ExistingTokens => Set<ExistingToken>();
        public DbSet<Unmarked> Unmarked => Set<Unmarked>();
        public DbSet<PlainClrRowVersion> PlainClrRowVersions => Set<PlainClrRowVersion>();
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<ExistingToken>().Property(entity => entity.Version).IsConcurrencyToken();
    }
}
