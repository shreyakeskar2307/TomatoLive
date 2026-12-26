using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using TomatoLive.Data;
using TomatoLive.DTOs;
using TomatoLive.Models;
using TomatoLive.Services;

namespace TomatoLive.Controllers
{
    [ApiController]
    [Route("api/orders")]
    [Authorize]
    public class OrdersController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly DispatchQueue _dispatchQueue;

        public OrdersController(
            AppDbContext context,
            DispatchQueue dispatchQueue)
        {
            _context = context;
            _dispatchQueue = dispatchQueue;
        }

        [HttpPost]
        [Authorize(Roles = "User,Customer")]
        public async Task<IActionResult> CreateOrder(
            [FromBody] CreateOrderDto dto,
            [FromHeader(Name = "Idempotency-Key")] string? key)
        {
            if (string.IsNullOrWhiteSpace(key))
                return BadRequest(new { error = "Idempotency-Key is required." });

            var customerId = User.FindFirstValue(
                ClaimTypes.NameIdentifier);

            if (string.IsNullOrWhiteSpace(customerId))
                return Unauthorized();

            var existing = await _context.Orders
                .FirstOrDefaultAsync(o =>
                    o.CustomerId == customerId &&
                    o.IdempotencyKey == key);

            if (existing != null)
                return Ok(existing);

            var order = new Order
            {
                CustomerId = customerId,
                RestaurantId = dto.RestaurantId,
                Total = dto.Total,
                RestaurantLat = dto.RestaurantLat,
                RestaurantLng = dto.RestaurantLng,
                Status = "PENDING_PAYMENT",
                IdempotencyKey = key,
                CreatedAt = DateTime.UtcNow
            };

            _context.Orders.Add(order);

            try
            {
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                _context.Entry(order).State = EntityState.Detached;

                var duplicate = await _context.Orders
                    .FirstOrDefaultAsync(o =>
                        o.CustomerId == customerId &&
                        o.IdempotencyKey == key);

                if (duplicate != null)
                    return Ok(duplicate);

                throw;
            }

            return CreatedAtAction(
                nameof(GetOrder),
                new { id = order.Id },
                order);
        }

        [HttpGet("{id:guid}")]
        public async Task<IActionResult> GetOrder(Guid id)
        {
            var order = await _context.Orders
                .FirstOrDefaultAsync(o => o.Id == id);

            if (order == null)
                return NotFound(new { error = "Order not found." });

            var customerId = User.FindFirstValue(
                ClaimTypes.NameIdentifier);

            if (!User.IsInRole("Admin") &&
                order.CustomerId != customerId)
                return Forbid();

            return Ok(order);
        }

        [HttpPost("{id:guid}/status")]
        [Authorize(Roles = "Admin,Restaurant")]
        public async Task<IActionResult> UpdateStatus(
            Guid id,
            [FromBody] UpdateOrderStatusDto request)
        {
            var order = await _context.Orders.FindAsync(id);

            if (order == null)
                return NotFound(new { error = "Order not found." });

            var current = order.Status;
            var next = request.Status?.Trim().ToUpperInvariant();

            bool allowed = (current, next) switch
            {
                ("PLACED", "ACCEPTED") => true,
                ("ACCEPTED", "READY") => true,
                ("READY", "PICKED_UP") => true,
                ("PICKED_UP", "DELIVERED") => true,

                ("PLACED", "CANCELLED") => true,
                ("ACCEPTED", "CANCELLED") => true,
                ("READY", "CANCELLED") => true,

                _ => false
            };

            if (!allowed)
            {
                return BadRequest(new
                {
                    error = $"Invalid status transition: {current} to {next}"
                });
            }

            order.Status = next!;
            order.UpdatedAt = DateTime.UtcNow;

            await _context.SaveChangesAsync();

            // Queue dispatch only after READY is saved successfully.
            if (next == "READY")
                await _dispatchQueue.EnqueueAsync(order.Id);

            return Ok(order);
        }
    }

    public class UpdateOrderStatusDto
    {
        public string Status { get; set; } = string.Empty;
    }
}