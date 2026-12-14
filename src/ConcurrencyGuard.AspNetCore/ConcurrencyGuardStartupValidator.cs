using ConcurrencyGuard.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ConcurrencyGuard.AspNetCore;

internal sealed class ConcurrencyGuardStartupValidator<TContext>(IServiceScopeFactory scopeFactory) : IHostedService
    where TContext : DbContext
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<TContext>>();
        if (!options.HasConcurrencyGuardInterceptor())
            throw new InvalidOperationException($"{typeof(TContext).Name} is registered with AddConcurrencyGuard but its AddDbContext options callback does not call UseConcurrencyGuard(services).");
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
