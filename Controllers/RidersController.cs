using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;
using System.Data;
using System.Security.Claims;
using TomatoLive.Data;
using TomatoLive.DTOs;
using TomatoLive.Models;

namespace TomatoLive.Controllers
{
    [ApiController]
    [Route("api/riders")]
    [Authorize(Roles = "Rider")]
    public class RidersController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly IConnectionMultiplexer _redis;

        public RidersController(
            AppDbContext context,
            IConnectionMultiplexer redis)
        {
            _context = context;
            _redis = redis;
        }

        private async Task<Rider?> GetCurrentRiderAsync()
        {
            var userIdValue = User.FindFirstValue(
                ClaimTypes.NameIdentifier);

            if (!int.TryParse(userIdValue, out var userId))
                return null;

            return await _context.Riders
                .FirstOrDefaultAsync(r => r.UserId == userId);
        }

        // POST /api/riders/{id}/location
        [HttpPost("{id:int}/location")]
        public async Task<IActionResult> UpdateLocation(
            int id,
            [FromBody] UpdateRiderLocationDto request)
        {
            var rider = await GetCurrentRiderAsync();

            if (rider == null || rider.Id != id)
                return NotFound(new { error = "Rider not found." });

            var redisDb = _redis.GetDatabase();

            await redisDb.GeoAddAsync(
                "riders:locations",
                request.Lng,
                request.Lat,
                id.ToString());

            var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            await redisDb.StringSetAsync(
                $"rider:{id}:last_seen",
                timestamp,
                TimeSpan.FromSeconds(120));

            return Ok(new
            {
                riderId = id,
                latitude = request.Lat,
                longitude = request.Lng,
                lastUpdated = DateTime.UtcNow,
                status = "ONLINE"
            });
        }

        // GET /api/riders/{id}/offers
        [HttpGet("{id:int}/offers")]
        public async Task<IActionResult> GetOffers(int id)
        {
            var rider = await GetCurrentRiderAsync();

            if (rider == null || rider.Id != id)
                return NotFound(new { error = "Rider not found." });

            var offers = await _context.RiderOffers
                .Where(o =>
                    o.RiderId == id &&
                    o.Status == "PENDING" &&
                    o.ExpiresAt > DateTime.UtcNow)
                .OrderByDescending(o => o.CreatedAt)
                .Select(o => new
                {
                    o.Id,
                    o.OrderId,
                    o.Status,
                    o.CreatedAt,
                    o.ExpiresAt
                })
                .ToListAsync();

            return Ok(offers);
        }

        // POST /api/riders/{id}/offers/{offerId}/accept
        [HttpPost("{id:int}/offers/{offerId:guid}/accept")]
        public async Task<IActionResult> AcceptOffer(
            int id,
            Guid offerId)
        {
            var rider = await GetCurrentRiderAsync();

            if (rider == null || rider.Id != id)
                return NotFound(new { error = "Rider not found." });

            await using var transaction =
                await _context.Database.BeginTransactionAsync(
                    IsolationLevel.Serializable);

            try
            {
                var offer = await _context.RiderOffers
                    .FirstOrDefaultAsync(o =>
                        o.Id == offerId &&
                        o.RiderId == id);

                if (offer == null)
                {
                    return NotFound(new { error = "Offer not found." });
                }

                if (offer.Status != "PENDING" ||
                    offer.ExpiresAt <= DateTime.UtcNow)
                {
                    return Conflict(new
                    {
                        error = "Offer is no longer available."
                    });
                }

                var order = await _context.Orders
                    .FirstOrDefaultAsync(o => o.Id == offer.OrderId);

                if (order == null || order.Status != "READY")
                {
                    return Conflict(new
                    {
                        error = "Order is no longer available."
                    });
                }

                var alreadyAssigned = await _context.OrderAssignments
                    .AnyAsync(a => a.OrderId == order.Id);

                if (alreadyAssigned)
                {
                    offer.Status = "EXPIRED";
                    offer.RespondedAt = DateTime.UtcNow;
                    await _context.SaveChangesAsync();
                    await transaction.CommitAsync();

                    return Conflict(new
                    {
                        error = "Order has already been assigned."
                    });
                }

                var activeOrders = await (
                    from assignment in _context.OrderAssignments
                    join assignedOrder in _context.Orders
                        on assignment.OrderId equals assignedOrder.Id
                    where assignment.RiderId == id
                        && assignedOrder.Status != "DELIVERED"
                        && assignedOrder.Status != "CANCELLED"
                    select assignment
                ).CountAsync();

                if (activeOrders >= rider.Capacity)
                {
                    return Conflict(new
                    {
                        error = "Rider capacity reached."
                    });
                }

                _context.OrderAssignments.Add(new OrderAssignment
                {
                    OrderId = order.Id,
                    RiderId = id,
                    AssignedAt = DateTime.UtcNow
                });

                offer.Status = "ACCEPTED";
                offer.RespondedAt = DateTime.UtcNow;

                // Invalidate other pending offers for this order.
                var otherOffers = await _context.RiderOffers
                    .Where(o =>
                        o.OrderId == order.Id &&
                        o.Id != offer.Id &&
                        o.Status == "PENDING")
                    .ToListAsync();

                foreach (var other in otherOffers)
                {
                    other.Status = "EXPIRED";
                    other.RespondedAt = DateTime.UtcNow;
                }

                await _context.SaveChangesAsync();
                await transaction.CommitAsync();

                return Ok(new
                {
                    message = "Order accepted successfully.",
                    orderId = order.Id,
                    riderId = id,
                    status = offer.Status
                });
            }
            catch (DbUpdateException)
            {
                await transaction.RollbackAsync();

                return Conflict(new
                {
                    error = "Order or rider assignment conflict. Please retry."
                });
            }
            catch (Exception)
            {
                await transaction.RollbackAsync();
                throw;
            }
        }
    }
}