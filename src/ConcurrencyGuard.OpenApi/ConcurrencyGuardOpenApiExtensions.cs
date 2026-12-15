using ConcurrencyGuard.AspNetCore;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

#if NET10_0
using Microsoft.OpenApi;
#else
using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;
#endif

namespace ConcurrencyGuard.OpenApi;

/// <summary>Registers endpoint-specific OpenAPI documentation for conditional requests.</summary>
public static class ConcurrencyGuardOpenApiExtensions
{
    /// <summary>Registers a native OpenAPI transformer on .NET 10 or a Swashbuckle operation filter on .NET 8.</summary>
    public static IServiceCollection AddConcurrencyGuardOpenApi(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
#if NET10_0
        services.AddOpenApi(options => options.AddOperationTransformer(async (operation, context, cancellationToken) =>
        {
            var metadata = context.Description.ActionDescriptor.EndpointMetadata;
            var method = context.Description.HttpMethod ?? string.Empty;
            var read = HttpMethods.IsGet(method) || HttpMethods.IsHead(method);
            var post = HttpMethods.IsPost(method);
            var generates = metadata.OfType<IConcurrencyETagMetadata>().Any() &&
                            (read || post || HttpMethods.IsPut(method));
            var requires = metadata.OfType<IConcurrencyETagMetadata>().Any() &&
                           (HttpMethods.IsPut(method) || HttpMethods.IsPatch(method) || HttpMethods.IsDelete(method) || post);
            var creates = HttpMethods.IsPut(method) && metadata.OfType<IConcurrencyCreationMetadata>().Any(item => item.AllowCreateIfAbsent);
            if (!generates && !requires) return;
            operation.Responses ??= new OpenApiResponses();
            if (generates)
            {
                if (read) AddHeaderParameter(operation, "If-None-Match", false);
                AddResponseHeader(operation, post ? "201" : "200", "ETag");
                if (post) AddResponseHeader(operation, "200", "ETag");
                if (HttpMethods.IsPut(method))
                {
                    AddResponseHeader(operation, "204", "ETag");
                    if (creates) AddResponseHeader(operation, "201", "ETag");
                }
                if (read) operation.Responses["304"] = new OpenApiResponse { Description = "Not Modified" };
            }
            if (requires)
            {
                AddHeaderParameter(operation, "If-Match", !creates && !post,
                    post ? "Required when POST modifies an existing resource; omit for creation" : null);
                if (creates) AddHeaderParameter(operation, "If-None-Match", false, "Send * to create only when absent; otherwise send If-Match for updates");
                var problemSchema = await context.GetOrCreateSchemaAsync(typeof(Microsoft.AspNetCore.Mvc.ProblemDetails), null, cancellationToken);
                foreach (var (status, description) in new[] { ("400", "Malformed conditional header"), ("412", "Precondition Failed"), ("428", "Precondition Required") })
                    operation.Responses[status] = new OpenApiResponse
                    {
                        Description = description,
                        Content = new Dictionary<string, OpenApiMediaType>
                        {
                            ["application/problem+json"] = new OpenApiMediaType { Schema = problemSchema }
                        }
                    };
            }
        }));
#else
        services.AddSwaggerGen(options => options.OperationFilter<ConcurrencyGuardOperationFilter>());
#endif
        return services;
    }

#if NET10_0
    private static void AddHeaderParameter(OpenApiOperation operation, string name, bool required, string? description = null)
    {
        operation.Parameters ??= [];
        if (operation.Parameters.Any(parameter => parameter.Name == name)) return;
        operation.Parameters.Add(new OpenApiParameter
        {
            Name = name,
            In = ParameterLocation.Header,
            Required = required,
            Schema = new OpenApiSchema { Type = JsonSchemaType.String },
            Description = description ?? (name == "If-Match" ? "Strong ETag of the existing resource" : "ETag of a cached representation")
        });
    }

    private static void AddResponseHeader(OpenApiOperation operation, string status, string name)
    {
        operation.Responses ??= new OpenApiResponses();
        if (!operation.Responses.TryGetValue(status, out var response))
            operation.Responses[status] = response = new OpenApiResponse
            {
                Description = status switch { "201" => "Created", "204" => "No Content", _ => "OK" }
            };
        if (response is not OpenApiResponse concrete)
            throw new InvalidOperationException("ConcurrencyGuard cannot update this OpenAPI response implementation.");
        concrete.Headers ??= new Dictionary<string, IOpenApiHeader>();
        concrete.Headers[name] = new OpenApiHeader { Schema = new OpenApiSchema { Type = JsonSchemaType.String } };
    }
#else
    private sealed class ConcurrencyGuardOperationFilter : IOperationFilter
    {
        public void Apply(OpenApiOperation operation, OperationFilterContext context)
        {
            var metadata = context.ApiDescription.ActionDescriptor.EndpointMetadata;
            var method = context.ApiDescription.HttpMethod ?? string.Empty;
            var read = HttpMethods.IsGet(method) || HttpMethods.IsHead(method);
            var post = HttpMethods.IsPost(method);
            var generates = metadata.OfType<IConcurrencyETagMetadata>().Any() &&
                            (read || post || HttpMethods.IsPut(method));
            var requires = metadata.OfType<IConcurrencyETagMetadata>().Any() &&
                           (HttpMethods.IsPut(method) || HttpMethods.IsPatch(method) || HttpMethods.IsDelete(method) || post);
            var creates = HttpMethods.IsPut(method) && metadata.OfType<IConcurrencyCreationMetadata>().Any(item => item.AllowCreateIfAbsent);
            if (!generates && !requires) return;
            if (generates)
            {
                if (read) AddHeaderParameter(operation, "If-None-Match", false);
                var status = post ? "201" : "200";
                if (!operation.Responses.TryGetValue(status, out var response))
                    operation.Responses[status] = response = new OpenApiResponse { Description = status == "201" ? "Created" : "OK" };
                response.Headers ??= new Dictionary<string, OpenApiHeader>();
                response.Headers["ETag"] = new OpenApiHeader { Schema = new OpenApiSchema { Type = "string" } };
                if (post) AddResponseHeader(operation, "200");
                if (HttpMethods.IsPut(method))
                {
                    AddResponseHeader(operation, "204");
                    if (creates) AddResponseHeader(operation, "201");
                }
                if (read) operation.Responses["304"] = new OpenApiResponse { Description = "Not Modified" };
            }
            if (requires)
            {
                AddHeaderParameter(operation, "If-Match", !creates && !post,
                    post ? "Required when POST modifies an existing resource; omit for creation" : null);
                if (creates) AddHeaderParameter(operation, "If-None-Match", false, "Send * to create only when absent; otherwise send If-Match for updates");
                var schema = context.SchemaGenerator.GenerateSchema(typeof(Microsoft.AspNetCore.Mvc.ProblemDetails), context.SchemaRepository);
                foreach (var (status, description) in new[] { ("400", "Malformed conditional header"), ("412", "Precondition Failed"), ("428", "Precondition Required") })
                    operation.Responses[status] = new OpenApiResponse
                    {
                        Description = description,
                        Content = new Dictionary<string, OpenApiMediaType>
                        {
                            ["application/problem+json"] = new OpenApiMediaType { Schema = schema }
                        }
                    };
            }
        }

        private static void AddHeaderParameter(OpenApiOperation operation, string name, bool required, string? description = null)
        {
            operation.Parameters ??= [];
            if (operation.Parameters.Any(parameter => parameter.Name == name)) return;
            operation.Parameters.Add(new OpenApiParameter
            {
                Name = name,
                In = ParameterLocation.Header,
                Required = required,
                Schema = new OpenApiSchema { Type = "string" },
                Description = description ?? (name == "If-Match" ? "Strong ETag of the existing resource" : "ETag of a cached representation")
            });
        }

        private static void AddResponseHeader(OpenApiOperation operation, string status)
        {
            if (!operation.Responses.TryGetValue(status, out var response))
                operation.Responses[status] = response = new OpenApiResponse
                {
                    Description = status switch { "201" => "Created", "204" => "No Content", _ => "OK" }
                };
            response.Headers ??= new Dictionary<string, OpenApiHeader>();
            response.Headers["ETag"] = new OpenApiHeader { Schema = new OpenApiSchema { Type = "string" } };
        }
    }
#endif
}
