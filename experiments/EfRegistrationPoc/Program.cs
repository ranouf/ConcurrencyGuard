using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Metadata.Conventions.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

#if NET8_0
var scenarios = new[] { "guard-first", "guard-after", "fallback-before", "fallback-after" };
#else
var scenarios = new[] { "guard-first", "guard-after" };
#endif
foreach (var scenario in scenarios)
{
#if NET8_0
    var expectedPass = scenario.StartsWith("fallback-", StringComparison.Ordinal);
#else
    var expectedPass = true;
#endif
    var services = new ServiceCollection();
    if (scenario == "guard-first") services.AddConcurrencyGuardUsingSecondDbContext<PocContext>();
    if (scenario == "fallback-before") services.AddConcurrencyGuard<PocContext>();
    services.AddDbContext<PocContext>((sp, options) =>
    {
        options.UseSqlite("Data Source=:memory:").AddInterceptors(new OtherInterceptor(sp.GetRequiredService<Counters>()));
        if (scenario.StartsWith("fallback-", StringComparison.Ordinal)) options.UseConcurrencyGuard(sp);
    });
    if (scenario == "guard-after") services.AddConcurrencyGuardUsingSecondDbContext<PocContext>();
    if (scenario == "fallback-after") services.AddConcurrencyGuard<PocContext>();
    if (scenario.StartsWith("fallback-", StringComparison.Ordinal)) services.AddConcurrencyGuard<PocContext>();
    else services.AddConcurrencyGuardUsingSecondDbContext<PocContext>();
    services.AddDbContext<OtherContext>(options => options.UseSqlite("Data Source=:memory:"));

    try
    {
    using var provider = services.BuildServiceProvider(validateScopes: true);
    using var scope = provider.CreateScope();
    using var db = scope.ServiceProvider.GetRequiredService<PocContext>();
    Check(db.Database.IsSqlite(), "provider preserved");
    Check(db.Database.GetDbConnection().ConnectionString == "Data Source=:memory:", "connection preserved");
    var token = db.Model.FindEntityType(typeof(Product))?.FindProperty("RowVersion");
    Check(token is not null, "shadow token added");
    Check(token!.IsShadowProperty(), "shadow metadata");
    Check(token.IsConcurrencyToken, "concurrency metadata");
    Check(token.ValueGenerated == ValueGenerated.OnAddOrUpdate, "value generation metadata");
    Check(db.Model.FindEntityType(typeof(ExistingToken))?.FindProperty("RowVersion") is null, "existing token preserved");
    var other = scope.ServiceProvider.GetRequiredService<OtherContext>();
    Check(other.Model.FindEntityType(typeof(Product))?.FindProperty("RowVersion") is null, "unrelated context unchanged");
    db.SaveChanges();
    await db.SaveChangesAsync();
    var hits = scope.ServiceProvider.GetRequiredService<Counters>();
    Check(hits.Guard == 2, $"guard interceptor count {hits.Guard}");
    Check(hits.Other == 2, $"existing interceptor count {hits.Other}");
    using var secondScope = provider.CreateScope();
    var secondHits = secondScope.ServiceProvider.GetRequiredService<Counters>();
    Check(!ReferenceEquals(hits, secondHits), "scope isolation");
    using var secondDb = secondScope.ServiceProvider.GetRequiredService<PocContext>();
    secondDb.SaveChanges();
    Check(secondHits.Guard == 1 && hits.Guard == 2, "interceptor scope isolation");
    if (!expectedPass) { Console.Error.WriteLine($"Unexpected success: {scenario}"); Environment.ExitCode = 1; }
    Console.WriteLine($"{scenario}: PASS");
    }
    catch (Exception error)
    {
        if (expectedPass) throw;
        Console.WriteLine($"{scenario}: FAIL {error.GetType().Name}: {error.Message}");
    }
}

static void Check(bool ok, string name)
{
    if (!ok) throw new Exception($"FAIL: {name}");
}

public interface IConcurrencyEntity { }
public sealed class Product : IConcurrencyEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
}
public sealed class ExistingToken : IConcurrencyEntity
{
    public Guid Id { get; set; }
    public byte[] Version { get; set; } = [];
}
public sealed class PocContext(DbContextOptions<PocContext> options) : DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();
    public DbSet<ExistingToken> ExistingTokens => Set<ExistingToken>();
    protected override void OnModelCreating(ModelBuilder builder) => builder.Entity<ExistingToken>().Property(x => x.Version).IsConcurrencyToken();
}
public sealed class OtherContext(DbContextOptions<OtherContext> options) : DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();
}
public sealed class Counters
{
    public int Guard;
    public int Other;
}
public sealed class GuardInterceptor(Counters counts) : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    { counts.Guard++; return result; }
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    { counts.Guard++; return ValueTask.FromResult(result); }
}
public sealed class OtherInterceptor(Counters counts) : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    { counts.Other++; return result; }
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    { counts.Other++; return ValueTask.FromResult(result); }
}
public static class Registration
{
    public static IServiceCollection AddConcurrencyGuard<TContext>(this IServiceCollection services) where TContext : DbContext
    {
        if (services.Any(d => d.ServiceType == typeof(GuardFullRegistrationMarker<TContext>))) return services;
        services.AddSingleton<GuardFullRegistrationMarker<TContext>>();
        services.AddConcurrencyGuardServices<TContext>();
#if NET10_0
        services.ConfigureDbContext<TContext>((sp, options) =>
        {
            options.UseConcurrencyGuard();
            options.AddInterceptors(sp.GetRequiredService<GuardInterceptor>());
        });
#endif
        return services;
    }
    public static IServiceCollection AddConcurrencyGuardUsingSecondDbContext<TContext>(this IServiceCollection services) where TContext : DbContext
    {
#if NET10_0
        return services.AddConcurrencyGuard<TContext>();
#else
        services.AddConcurrencyGuardServices<TContext>();
        if (services.Any(d => d.ServiceType == typeof(GuardSecondRegistrationMarker<TContext>))) return services;
        services.AddSingleton<GuardSecondRegistrationMarker<TContext>>();
        services.AddDbContext<TContext>((sp, options) => options.UseConcurrencyGuard(sp));
        return services;
#endif
    }
    public static IServiceCollection AddConcurrencyGuardServices<TContext>(this IServiceCollection services) where TContext : DbContext
    {
        if (services.Any(d => d.ServiceType == typeof(GuardRegistrationMarker<TContext>))) return services;
        services.AddSingleton<GuardRegistrationMarker<TContext>>();
        services.AddScoped<Counters>();
        services.AddScoped<GuardInterceptor>();
        return services;
    }
    public static DbContextOptionsBuilder UseConcurrencyGuard(this DbContextOptionsBuilder options)
    {
        ((IDbContextOptionsBuilderInfrastructure)options).AddOrUpdateExtension(new GuardOptionsExtension());
        return options;
    }
    public static DbContextOptionsBuilder UseConcurrencyGuard(this DbContextOptionsBuilder options, IServiceProvider services)
    {
        options.UseConcurrencyGuard();
        options.AddInterceptors(services.GetRequiredService<GuardInterceptor>());
        return options;
    }
}
public sealed class GuardRegistrationMarker<TContext> where TContext : DbContext;
public sealed class GuardFullRegistrationMarker<TContext> where TContext : DbContext;
public sealed class GuardSecondRegistrationMarker<TContext> where TContext : DbContext;
public sealed class GuardOptionsExtension : IDbContextOptionsExtension
{
    public DbContextOptionsExtensionInfo Info => new ExtensionInfo(this);
    public void ApplyServices(IServiceCollection services) => services.AddSingleton<IConventionSetPlugin, GuardConventionSetPlugin>();
    public void Validate(IDbContextOptions options) { }
    private sealed class ExtensionInfo(IDbContextOptionsExtension extension) : DbContextOptionsExtensionInfo(extension)
    {
        public override bool IsDatabaseProvider => false;
        public override string LogFragment => "using ConcurrencyGuard ";
        public override int GetServiceProviderHashCode() => 0;
        public override void PopulateDebugInfo(IDictionary<string, string> debugInfo) => debugInfo["ConcurrencyGuard"] = "1";
        public override bool ShouldUseSameServiceProvider(DbContextOptionsExtensionInfo other) => other is ExtensionInfo;
    }
}
public sealed class GuardConventionSetPlugin : IConventionSetPlugin
{
    public ConventionSet ModifyConventions(ConventionSet set)
    { set.ModelFinalizingConventions.Add(new GuardConvention()); return set; }
}
public sealed class GuardConvention : IModelFinalizingConvention
{
    public void ProcessModelFinalizing(IConventionModelBuilder builder, IConventionContext<IConventionModelBuilder> context)
    {
        foreach (var entity in builder.Metadata.GetEntityTypes())
        {
            if (!typeof(IConcurrencyEntity).IsAssignableFrom(entity.ClrType) || entity.GetProperties().Any(p => p.IsConcurrencyToken)) continue;
            var property = entity.Builder.Property(typeof(byte[]), "RowVersion");
            property?.IsConcurrencyToken(true)?.ValueGenerated(ValueGenerated.OnAddOrUpdate);
        }
    }
}
