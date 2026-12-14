using ConcurrencyGuard.AspNetCore;
using Microsoft.AspNetCore.Mvc;

namespace ConcurrencyGuard.Sample;

[ApiController]
[Route("products")]
public sealed class ProductsController(ApplicationDbContext db) : ControllerBase
{
    [HttpGet("{id:guid}")]
    [ConcurrencyETag(typeof(Product))]
    public async Task<IActionResult> Get(Guid id)
    {
        var product = await db.Products.FindAsync(id);
        return product is null ? NotFound() : Ok(product);
    }

    [HttpPut("{id:guid}")]
    [ConcurrencyETag(typeof(Product))]
    public async Task<IActionResult> Put(Guid id, UpdateProduct input)
    {
        var product = await db.Products.FindAsync(id);
        if (product is null) return NotFound();
        product.Name = input.Name;
        await db.SaveChangesAsync();
        return NoContent();
    }
}

public sealed record UpdateProduct(string Name);
