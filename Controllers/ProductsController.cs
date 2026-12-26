
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using System.Text.Json;
using TomatoLive.Data;
using TomatoLive.DTOs;
using TomatoLive.Models;

namespace TomatoLive.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class ProductsController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly IDistributedCache _cache;
        private readonly ILogger<ProductsController> _logger;

        public ProductsController(
            AppDbContext context,
            IDistributedCache cache,
            ILogger<ProductsController> logger)
        {
            _context = context;
            _cache = cache;
            _logger = logger;
        }

        // GET: api/products
        // Search, Filter, Pagination and Sorting
        [HttpGet]
        public async Task<IActionResult> GetProducts(
            [FromQuery] string? search,
            [FromQuery] string? category,
            [FromQuery] decimal? minPrice,
            [FromQuery] decimal? maxPrice,
            [FromQuery] int pageNumber = 1,
            [FromQuery] int pageSize = 10,
            [FromQuery] string? sortBy = "id",
            [FromQuery] string? sortOrder = "asc")
        {
            if (pageNumber < 1 || pageSize < 1 || pageSize > 100)
            {
                _logger.LogWarning(
                    "Invalid pagination parameters. PageNumber: {PageNumber}, PageSize: {PageSize}",
                    pageNumber, pageSize);

                return BadRequest(
                    "Page number must be at least 1 and page size must be between 1 and 100.");
            }

            if (minPrice.HasValue && maxPrice.HasValue &&
                minPrice.Value > maxPrice.Value)
            {
                _logger.LogWarning("Invalid minimum and maximum price range.");

                return BadRequest(
                    "Minimum price cannot be greater than maximum price.");
            }

            if (sortOrder?.ToLower() != "asc" &&
                sortOrder?.ToLower() != "desc")
            {
                _logger.LogWarning("Invalid sort order: {SortOrder}", sortOrder);

                return BadRequest(
                    "Sort order must be 'asc' or 'desc'.");
            }

            if (!new[] { "id", "name", "price", "quantity" }
                .Contains(sortBy?.ToLower()))
            {
                _logger.LogWarning("Invalid sort field: {SortBy}", sortBy);

                return BadRequest("Invalid sort field.");
            }

            try
            {
                var query = _context.Products.AsQueryable();

                if (!string.IsNullOrWhiteSpace(search))
                {
                    query = query.Where(p =>
                        p.Name.ToLower().Contains(search.ToLower()));
                }

                if (!string.IsNullOrWhiteSpace(category))
                {
                    query = query.Where(p =>
                        p.Category.ToLower() == category.ToLower());
                }

                if (minPrice.HasValue)
                {
                    query = query.Where(p =>
                        p.Price >= minPrice.Value);
                }

                if (maxPrice.HasValue)
                {
                    query = query.Where(p =>
                        p.Price <= maxPrice.Value);
                }

                bool ascending = sortOrder!.ToLower() == "asc";

                switch (sortBy!.ToLower())
                {
                    case "name":
                        query = ascending
                            ? query.OrderBy(p => p.Name)
                            : query.OrderByDescending(p => p.Name);
                        break;

                    case "price":
                        query = ascending
                            ? query.OrderBy(p => p.Price)
                            : query.OrderByDescending(p => p.Price);
                        break;

                    case "quantity":
                        query = ascending
                            ? query.OrderBy(p => p.Quantity)
                            : query.OrderByDescending(p => p.Quantity);
                        break;

                    case "id":
                        query = ascending
                            ? query.OrderBy(p => p.Id)
                            : query.OrderByDescending(p => p.Id);
                        break;
                }

                var totalRecords = await query.CountAsync();

                var products = await query
                    .Skip((pageNumber - 1) * pageSize)
                    .Take(pageSize)
                    .ToListAsync();

                var totalPages = (int)Math.Ceiling(
                    (double)totalRecords / pageSize);

                _logger.LogInformation(
                    "Retrieved {Count} products. Page: {PageNumber}",
                    products.Count, pageNumber);

                var response = new
                {
                    PageNumber = pageNumber,
                    PageSize = pageSize,
                    TotalRecords = totalRecords,
                    TotalPages = totalPages,
                    Products = products
                };

                return Ok(response);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error retrieving product list.");
                throw;
            }
        }

        // GET: api/products/1
        // Get Product by ID with Redis caching
        [HttpGet("{id}")]
        public async Task<IActionResult> GetProduct(int id)
        {
            try
            {
                string cacheKey = $"product_{id}";

                var cachedProduct = await _cache.GetStringAsync(cacheKey);

                if (cachedProduct != null)
                {
                    _logger.LogInformation(
                        "Redis cache HIT for product ID: {ProductId}", id);

                    var productFromCache =
                        JsonSerializer.Deserialize<Product>(cachedProduct);

                    if (productFromCache == null)
                    {
                        _logger.LogWarning(
                            "Invalid cached product data for ID: {ProductId}", id);
                    }
                    else
                    {
                        return Ok(productFromCache);
                    }
                }

                _logger.LogInformation(
                    "Redis cache MISS for product ID: {ProductId}", id);

                var product = await _context.Products.FindAsync(id);

                if (product == null)
                {
                    _logger.LogWarning(
                        "Product not found. ID: {ProductId}", id);

                    return NotFound("Product not found");
                }

                var serializedProduct = JsonSerializer.Serialize(product);

                var cacheOptions = new DistributedCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow =
                        TimeSpan.FromMinutes(5)
                };

                await _cache.SetStringAsync(
                    cacheKey,
                    serializedProduct,
                    cacheOptions
                );

                _logger.LogInformation(
                    "Product {ProductId} retrieved from database and cached.",
                    id);

                return Ok(product);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex, "Error retrieving product ID: {ProductId}", id);

                throw;
            }
        }

        // POST: api/products
        // Create Product
        [Authorize(Roles = "Admin")]
        [HttpPost]
        public async Task<IActionResult> CreateProduct(
            CreateProductDto request)
        {
            try
            {
                var product = new Product
                {
                    Name = request.Name,
                    Price = request.Price,
                    Quantity = request.Quantity,
                    Category = request.Category
                };

                _context.Products.Add(product);
                await _context.SaveChangesAsync();

                await _cache.RemoveAsync("products_all");

                _logger.LogInformation(
                    "Product created successfully. ID: {ProductId}, Name: {ProductName}",
                    product.Id, product.Name);

                return CreatedAtAction(
                    nameof(GetProduct),
                    new { id = product.Id },
                    product
                );
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error creating product.");
                throw;
            }
        }

        // PUT: api/products/1
        // Update Product
        [Authorize(Roles = "Admin")]
        [HttpPut("{id}")]
        public async Task<IActionResult> UpdateProduct(
            int id,
            UpdateProductDto request)
        {
            try
            {
                var product = await _context.Products.FindAsync(id);

                if (product == null)
                {
                    _logger.LogWarning(
                        "Cannot update. Product not found. ID: {ProductId}", id);

                    return NotFound("Product not found");
                }

                product.Name = request.Name;
                product.Price = request.Price;
                product.Quantity = request.Quantity;
                product.Category = request.Category;

                await _context.SaveChangesAsync();

                await _cache.RemoveAsync("products_all");
                await _cache.RemoveAsync($"product_{id}");

                _logger.LogInformation(
                    "Product updated successfully. ID: {ProductId}", id);

                return Ok(product);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex, "Error updating product ID: {ProductId}", id);

                throw;
            }
        }

        // DELETE: api/products/1
        // Delete Product
        [Authorize(Roles = "Admin")]
        [HttpDelete("{id}")]
        public async Task<IActionResult> DeleteProduct(int id)
        {
            try
            {
                var product = await _context.Products.FindAsync(id);

                if (product == null)
                {
                    _logger.LogWarning(
                        "Cannot delete. Product not found. ID: {ProductId}", id);

                    return NotFound("Product not found");
                }

                _context.Products.Remove(product);

                await _context.SaveChangesAsync();

                await _cache.RemoveAsync("products_all");
                await _cache.RemoveAsync($"product_{id}");

                _logger.LogInformation(
                    "Product deleted successfully. ID: {ProductId}", id);

                return Ok("Product deleted successfully");
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex, "Error deleting product ID: {ProductId}", id);

                throw;
            }
        }
    }
}
