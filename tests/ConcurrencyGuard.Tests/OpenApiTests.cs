using ConcurrencyGuard.AspNetCore;
using ConcurrencyGuard.OpenApi;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

#if NET8_0
using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.Swagger;
#endif

namespace ConcurrencyGuard.Tests;

public sealed class OpenApiTests
{
    [Fact]
    public async Task Documents_only_opted_in_endpoints()
    {
        using var server = new TestServer(new WebHostBuilder()
            .ConfigureServices(services =>
            {
                services.AddRouting();
                services.AddControllers().AddApplicationPart(typeof(ProductsController).Assembly);
                services.AddEndpointsApiExplorer();
                services.AddConcurrencyGuardOpenApi();
#if NET8_0
                services.AddSwaggerGen(options => options.SwaggerDoc("v1", new OpenApiInfo { Title = "ConcurrencyGuard test", Version = "v1" }));
#endif
            })
            .Configure(app =>
            {
                app.UseRouting();
                app.UseEndpoints(endpoints =>
                {
                    endpoints.MapControllers();
                    endpoints.MapGet("/guarded/{id}", (int id) => Results.Ok(id)).WithConcurrencyETag<DummyContext, DummyEntity>();
                    endpoints.MapPut("/guarded/{id}", (int id) => Results.NoContent()).WithConcurrencyETag<DummyContext, DummyEntity>();
                    endpoints.MapPost("/guarded/{id}/change", (int id) => Results.Ok(id)).WithConcurrencyETag<DummyContext, DummyEntity>();
                    endpoints.MapPost("/guarded", () => Results.Created()).WithConcurrencyETag<DummyContext, DummyEntity>();
                    endpoints.MapGet("/unrelated", () => Results.Ok("ok"));
#if NET10_0
                    endpoints.MapOpenApi();
#endif
                });
            }));

#if NET10_0
        using var client = server.CreateClient();
        var json = await client.GetStringAsync("/openapi/v1.json");
        using var document = System.Text.Json.JsonDocument.Parse(json);
        var paths = document.RootElement.GetProperty("paths");
        var get = paths.GetProperty("/guarded/{id}").GetProperty("get");
        var put = paths.GetProperty("/guarded/{id}").GetProperty("put");
        Assert.Contains(get.GetProperty("parameters").EnumerateArray(), parameter => parameter.GetProperty("name").GetString() == "If-None-Match");
        Assert.True(get.GetProperty("responses").GetProperty("200").GetProperty("headers").TryGetProperty("ETag", out _));
        Assert.True(get.GetProperty("responses").TryGetProperty("304", out _));
        Assert.Contains(put.GetProperty("parameters").EnumerateArray(), parameter => parameter.GetProperty("name").GetString() == "If-Match" && parameter.GetProperty("required").GetBoolean());
        Assert.True(put.GetProperty("responses").TryGetProperty("412", out _));
        Assert.True(put.GetProperty("responses").GetProperty("204").GetProperty("headers").TryGetProperty("ETag", out _));
        Assert.True(put.GetProperty("responses").TryGetProperty("428", out _));
        Assert.True(put.GetProperty("responses").GetProperty("412").GetProperty("content").TryGetProperty("application/problem+json", out _));
        var controllerGet = paths.GetProperty("/products/{id}").GetProperty("get");
        var controllerPut = paths.GetProperty("/products/{id}").GetProperty("put");
        Assert.Contains(controllerGet.GetProperty("parameters").EnumerateArray(), parameter => parameter.GetProperty("name").GetString() == "If-None-Match");
        Assert.True(controllerPut.GetProperty("responses").TryGetProperty("412", out _));
        var combined = paths.GetProperty("/products/{id}/combined");
        Assert.Contains(combined.GetProperty("get").GetProperty("parameters").EnumerateArray(), parameter => parameter.GetProperty("name").GetString() == "If-None-Match");
        Assert.Contains(combined.GetProperty("put").GetProperty("parameters").EnumerateArray(), parameter => parameter.GetProperty("name").GetString() == "If-Match");
        var post = paths.GetProperty("/guarded/{id}/change").GetProperty("post");
        Assert.Contains(post.GetProperty("parameters").EnumerateArray(), parameter => parameter.GetProperty("name").GetString() == "If-Match" && parameter.GetProperty("required").GetBoolean());
        Assert.True(post.GetProperty("responses").GetProperty("200").GetProperty("headers").TryGetProperty("ETag", out _));
        Assert.Contains(paths.GetProperty("/products/{id}/post-mutation").GetProperty("post").GetProperty("parameters").EnumerateArray(), parameter => parameter.GetProperty("name").GetString() == "If-Match" && parameter.GetProperty("required").GetBoolean());
        var create = paths.GetProperty("/products/combined").GetProperty("post");
        Assert.False(create.TryGetProperty("parameters", out var createParameters) && createParameters.EnumerateArray().Any(parameter => parameter.GetProperty("name").GetString() == "If-Match"));
        Assert.True(create.GetProperty("responses").GetProperty("201").GetProperty("headers").TryGetProperty("ETag", out _));
        Assert.False(create.GetProperty("responses").TryGetProperty("428", out _));
        var minimalCreate = paths.GetProperty("/guarded").GetProperty("post");
        Assert.False(minimalCreate.TryGetProperty("parameters", out var minimalCreateParameters) && minimalCreateParameters.EnumerateArray().Any(parameter => parameter.GetProperty("name").GetString() == "If-Match"));
        Assert.True(minimalCreate.GetProperty("responses").GetProperty("201").GetProperty("headers").TryGetProperty("ETag", out _));
        Assert.False(minimalCreate.GetProperty("responses").TryGetProperty("428", out _));
        var unrelated = paths.GetProperty("/unrelated").GetProperty("get");
        Assert.False(unrelated.TryGetProperty("parameters", out var unrelatedParameters) &&
                     unrelatedParameters.EnumerateArray().Any(parameter => parameter.GetProperty("name").GetString() is "If-Match" or "If-None-Match"));
#else
        var swagger = server.Services.GetRequiredService<ISwaggerProvider>().GetSwagger("v1");
        var get = swagger.Paths["/guarded/{id}"].Operations[OperationType.Get];
        var put = swagger.Paths["/guarded/{id}"].Operations[OperationType.Put];
        Assert.Contains(get.Parameters, parameter => parameter.Name == "If-None-Match");
        Assert.Contains("ETag", get.Responses["200"].Headers.Keys);
        Assert.Contains("304", get.Responses.Keys);
        Assert.Contains(put.Parameters, parameter => parameter.Name == "If-Match" && parameter.Required);
        Assert.Contains("412", put.Responses.Keys);
        Assert.Contains("ETag", put.Responses["204"].Headers.Keys);
        Assert.Contains("428", put.Responses.Keys);
        Assert.Contains("application/problem+json", put.Responses["412"].Content.Keys);
        Assert.Contains(swagger.Paths["/products/{id}"].Operations[OperationType.Get].Parameters, parameter => parameter.Name == "If-None-Match");
        Assert.Contains("412", swagger.Paths["/products/{id}"].Operations[OperationType.Put].Responses.Keys);
        Assert.Contains(swagger.Paths["/products/{id}/combined"].Operations[OperationType.Get].Parameters, parameter => parameter.Name == "If-None-Match");
        Assert.Contains(swagger.Paths["/products/{id}/combined"].Operations[OperationType.Put].Parameters, parameter => parameter.Name == "If-Match");
        Assert.Contains(swagger.Paths["/guarded/{id}/change"].Operations[OperationType.Post].Parameters, parameter => parameter.Name == "If-Match" && parameter.Required);
        Assert.Contains("ETag", swagger.Paths["/guarded/{id}/change"].Operations[OperationType.Post].Responses["200"].Headers.Keys);
        Assert.Contains(swagger.Paths["/products/{id}/post-mutation"].Operations[OperationType.Post].Parameters, parameter => parameter.Name == "If-Match" && parameter.Required);
        Assert.DoesNotContain(swagger.Paths["/products/combined"].Operations[OperationType.Post].Parameters, parameter => parameter.Name == "If-Match");
        Assert.Contains("ETag", swagger.Paths["/products/combined"].Operations[OperationType.Post].Responses["201"].Headers.Keys);
        Assert.DoesNotContain("428", swagger.Paths["/products/combined"].Operations[OperationType.Post].Responses.Keys);
        Assert.DoesNotContain(swagger.Paths["/guarded"].Operations[OperationType.Post].Parameters, parameter => parameter.Name == "If-Match");
        Assert.Contains("ETag", swagger.Paths["/guarded"].Operations[OperationType.Post].Responses["201"].Headers.Keys);
        Assert.DoesNotContain("428", swagger.Paths["/guarded"].Operations[OperationType.Post].Responses.Keys);
        Assert.DoesNotContain(swagger.Paths["/unrelated"].Operations[OperationType.Get].Parameters,
            parameter => parameter.Name is "If-Match" or "If-None-Match");
#endif
    }

    private sealed class DummyEntity : IConcurrencyEntity
    {
        public int Id { get; set; }
    }

    private sealed class DummyContext(DbContextOptions<DummyContext> options) : DbContext(options);
}
