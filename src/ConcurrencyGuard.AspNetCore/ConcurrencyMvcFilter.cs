using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ConcurrencyGuard.AspNetCore;

/// <summary>Integrates native MVC results and SaveChanges with HTTP conditional requests.</summary>
internal sealed class ConcurrencyMvcFilter<TContext>(IServiceProvider services, ConcurrencyRequestState state, ConcurrencyContextRegistry registry) : IAsyncActionFilter, IAsyncResultFilter
    where TContext : DbContext
{
    /// <inheritdoc />
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var requirement = AttributeFor<RequireETagAttribute>(context);
        if (requirement is null || !AppliesToThisContext(requirement.ContextType)) { await next(); return; }
        try
        {
            var precondition = ConcurrencyHttp.Start<TContext>(context.HttpContext, state, requirement.EntityType, requirement.RouteKey);
            var executed = await next();
            if (executed.Exception is DbUpdateConcurrencyException conflict && ConcurrencyHttp.IsTargetConflict(conflict, precondition))
            {
                executed.ExceptionHandled = true;
                executed.Result = ConcurrencyHttp.Problem(new ConcurrencyPreconditionException(412, "The resource changed before the update completed."));
            }
            else if (executed.Exception is ConcurrencyPreconditionException failure)
            {
                executed.ExceptionHandled = true;
                executed.Result = ConcurrencyHttp.Problem(failure);
            }
            else if (executed.Exception is null && executed.Result is not NotFoundResult and not NotFoundObjectResult && !precondition.Evaluated &&
                     context.HttpContext.Response.StatusCode is >= 200 and < 300)
            {
                if (precondition.Tags is null)
                    executed.Result = ConcurrencyHttp.Problem(new ConcurrencyPreconditionException(428, "An If-Match header is required."));
                else
                    throw new InvalidOperationException("The endpoint completed without evaluating its required If-Match precondition.");
            }
        }
        catch (ConcurrencyPreconditionException error)
        {
            context.Result = ConcurrencyHttp.Problem(error);
        }
    }

    /// <inheritdoc />
    public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {
        var generation = AttributeFor<GenerateETagAttribute>(context);
        if (generation is null || !AppliesToThisContext(generation.ContextType) || !ConcurrencyHttp.CanEmitTag(context.HttpContext) ||
            context.Result is not ObjectResult { Value: not null } result || result.StatusCode is < 200 or >= 300)
        {
            await next();
            return;
        }
        try
        {
            var tag = ConcurrencyHttp.ResponseTag(services.GetRequiredService<TContext>(), result.Value,
                services.GetRequiredService<IETagAssociation>());
            if (ConcurrencyHttp.IsReadMethod(context.HttpContext) && ConcurrencyHttp.NotModified(context.HttpContext, tag))
            {
                context.Result = new StatusCodeResult(304);
            }
            else
            {
                context.HttpContext.Response.Headers.ETag = tag.ToString();
            }
        }
        catch (ConcurrencyPreconditionException error)
        {
            context.Result = ConcurrencyHttp.Problem(error);
        }
        await next();
    }

    private static TAttribute? AttributeFor<TAttribute>(FilterContext context) where TAttribute : Attribute
    {
        return (context.ActionDescriptor as ControllerActionDescriptor)?.MethodInfo.GetCustomAttribute<TAttribute>(true);
    }

    private bool AppliesToThisContext(Type? selected)
    {
        if (selected is not null) return selected == typeof(TContext);
        if (registry.Count == 1) return true;
        throw new InvalidOperationException("Multiple DbContexts use ConcurrencyGuard. Specify ContextType on the ETag attribute.");
    }
}
