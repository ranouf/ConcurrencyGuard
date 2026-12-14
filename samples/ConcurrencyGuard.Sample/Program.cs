using ConcurrencyGuard.AspNetCore;
using ConcurrencyGuard.EntityFrameworkCore;
using ConcurrencyGuard.Sample;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
var connectionString = builder.Configuration.GetConnectionString("Products")
    ?? throw new InvalidOperationException("Configure ConnectionStrings:Products before starting the sample.");

builder.Services.AddControllers();
builder.Services.AddConcurrencyGuard<ApplicationDbContext>(options =>
    options.AddInterceptor<LoggingConcurrencyInterceptor>());
builder.Services.AddDbContext<ApplicationDbContext>((services, options) =>
    options.UseSqlServer(connectionString).UseConcurrencyGuard(services));

var app = builder.Build();
app.MapControllers();
app.Run();

public partial class Program;
