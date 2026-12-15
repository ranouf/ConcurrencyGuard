using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ConcurrencyGuard.AspNetCore;

/// <summary>Integrates native MVC results and SaveChanges with HTTP conditional requests.</summary>
internal sealed class ConcurrencyMvcFilter<TContext>(
    IServiceProvider services,
    ConcurrencyRequestState state,
    ConcurrencyContextRegistry registry,
    IConcurrencyGuardInterceptorDispatcher observers) : IAsyncActionFilter, IAsyncResultFilter
    where TContext : DbContext
{
    /// <inheritdoc />
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var attribute = AttributeFor<ConcurrencyETagAttribute>(context);
        if (attribute is null)
        {
            await next();
            return;
        }
        if (!AppliesToThisContext(attribute.ContextType)) { await next(); return; }
        await ConcurrencyGuardObserverNotifications.RequestAsync(observers, context.HttpContext,
            typeof(TContext), attribute.EntityType, attribute.RouteKey);
        if (!ConcurrencyHttp.IsMutationMethod(context.HttpContext)) { await next(); return; }
        try
        {
            var precondition = ConcurrencyHttp.Start<TContext>(context.HttpContext, state, attribute.EntityType,
                attribute.RouteKey, attribute.AllowCreateIfAbsent);
            var executed = await next();
            if (executed.Exception is DbUpdateConcurrencyException conflict && ConcurrencyHttp.IsTargetConflict(conflict, precondition))
            {
                await ConcurrencyGuardObserverNotifications.ConflictAsync(observers, context.HttpContext,
                    typeof(TContext), attribute.EntityType, attribute.RouteKey, ConcurrencyConflictKind.DatabaseConflict);
                executed.ExceptionHandled = true;
                executed.Result = ConcurrencyHttp.Problem(new ConcurrencyPreconditionException(412, "The resource changed before the update completed."));
            }
            else if (executed.Exception is ConcurrencyPreconditionException failure)
            {
                if (failure.StatusCode == 412)
                    await ConcurrencyGuardObserverNotifications.ConflictAsync(observers, context.HttpContext,
                        typeof(TContext), attribute.EntityType, attribute.RouteKey, ConcurrencyConflictKind.PreconditionFailed);
                executed.ExceptionHandled = true;
                executed.Result = ConcurrencyHttp.Problem(failure);
            }
            else if (executed.Exception is null && executed.Result is not NotFoundResult and not NotFoundObjectResult && !precondition.Evaluated &&
                     context.HttpContext.Response.StatusCode is >= 200 and < 300)
            {
                if (precondition.Tags is null && !precondition.CreateIfAbsent)
                    executed.Result = ConcurrencyHttp.Problem(new ConcurrencyPreconditionException(428, "An If-Match header is required."));
                else if (precondition.CreateIfAbsent && services.GetRequiredService<TContext>().ChangeTracker.Entries()
                             .Any(entry => attribute.EntityType.IsAssignableFrom(entry.Metadata.ClrType) &&
                                           entry.State != EntityState.Detached))
                    executed.Result = ConcurrencyHttp.Problem(new ConcurrencyPreconditionException(412, "The resource already exists."));
                else if (precondition.PostAuto && precondition.Tags is null)
                    throw new InvalidOperationException("The POST completed without saving a protected resource.");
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
        var attribute = AttributeFor<ConcurrencyETagAttribute>(context);
        if (attribute is null || !ConcurrencyHttp.CanEmitTag(context.HttpContext) ||
            !AppliesToThisContext(attribute.ContextType) ||
            context.Result is not IStatusCodeActionResult result || result.StatusCode is < 200 or >= 300)
        {
            await next();
            return;
        }
        try
        {
            var db = services.GetRequiredService<TContext>();
            var associations = services.GetRequiredService<IETagAssociation>();
            var tag = !HttpMethods.IsPut(context.HttpContext.Request.Method) &&
                      context.Result is ObjectResult { Value: not null } body && associations.TryGet(body.Value, out var associated)
                ? associated
                : ConcurrencyHttp.ResourceTag(db, context.HttpContext, attribute.EntityType, attribute.RouteKey);
            var notModified = ConcurrencyHttp.IsReadMethod(context.HttpContext) && ConcurrencyHttp.NotModified(context.HttpContext, tag);
            await ConcurrencyGuardObserverNotifications.ResponseAsync(observers, context.HttpContext,
                typeof(TContext), attribute.EntityType, attribute.RouteKey, notModified ? 304 : result.StatusCode ?? 200, tag);
            if (notModified)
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
