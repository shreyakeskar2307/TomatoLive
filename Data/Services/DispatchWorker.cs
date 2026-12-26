
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;
using TomatoLive.Data;
using TomatoLive.Models;
using System.Collections.Concurrent;
using System.Globalization;

namespace TomatoLive.Services
{
    public class DispatchWorker : BackgroundService
    {
        private readonly DispatchQueue _queue;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IConnectionMultiplexer _redis;
        private readonly ILogger<DispatchWorker> _logger;

        private readonly ConcurrentDictionary<Guid, byte> _processing = new();

        public DispatchWorker(
            DispatchQueue queue,
            IServiceScopeFactory scopeFactory,
            IConnectionMultiplexer redis,
            ILogger<DispatchWorker> logger)
        {
            _queue = queue;
            _scopeFactory = scopeFactory;
            _redis = redis;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(
            CancellationToken stoppingToken)
        {
            _logger.LogInformation("DispatchWorker started.");

            var recoveryTask =
                RecoverReadyOrdersPeriodicallyAsync(stoppingToken);

            try
            {
                await foreach (var orderId in
                    _queue.ReadAllAsync(stoppingToken))
                {
                    if (!_processing.TryAdd(orderId, 0))
                        continue;

                    _ = ProcessOrderSafelyAsync(orderId, stoppingToken);
                }
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                // Application stopping.
            }

            await recoveryTask;
        }

        private async Task RecoverReadyOrdersPeriodicallyAsync(
            CancellationToken cancellationToken)
        {
            using var timer = new PeriodicTimer(
                TimeSpan.FromSeconds(10));

            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = _scopeFactory.CreateScope();

                    var db = scope.ServiceProvider
                        .GetRequiredService<AppDbContext>();

                    var pendingOrders = await db.Orders
                        .Where(o => o.Status == "READY")
                        .Where(o => !db.OrderAssignments
                            .Any(a => a.OrderId == o.Id))
                        .Select(o => o.Id)
                        .ToListAsync(cancellationToken);

                    foreach (var orderId in pendingOrders)
                    {
                        await _queue.EnqueueAsync(orderId);
                    }

                    if (pendingOrders.Count > 0)
                    {
                        _logger.LogInformation(
                            "Found {Count} READY orders awaiting riders.",
                            pendingOrders.Count);
                    }

                    await timer.WaitForNextTickAsync(cancellationToken);
                }
                catch (OperationCanceledException)
                    when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(
                        ex,
                        "Error while recovering READY orders.");

                    await Task.Delay(
                        TimeSpan.FromSeconds(10),
                        cancellationToken);
                }
            }
        }

        private async Task ProcessOrderSafelyAsync(
            Guid orderId,
            CancellationToken cancellationToken)
        {
            try
            {
                await ProcessOrderAsync(orderId, cancellationToken);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                // Application stopping.
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Dispatch failed for order {OrderId}",
                    orderId);
            }
            finally
            {
                _processing.TryRemove(orderId, out _);
            }
        }

        private async Task ProcessOrderAsync(
            Guid orderId,
            CancellationToken cancellationToken)
        {
            using var scope = _scopeFactory.CreateScope();

            var db = scope.ServiceProvider
                .GetRequiredService<AppDbContext>();

            var order = await db.Orders
                .FirstOrDefaultAsync(
                    o => o.Id == orderId,
                    cancellationToken);

            if (order == null || order.Status != "READY")
                return;

            if (await db.OrderAssignments.AnyAsync(
                a => a.OrderId == orderId,
                cancellationToken))
                return;

            var redisDb = _redis.GetDatabase();

            var redisResult = await redisDb.ExecuteAsync(
                "GEOSEARCH",
                "riders:locations",
                "FROMLONLAT",
                order.RestaurantLng.ToString(CultureInfo.InvariantCulture),
                order.RestaurantLat.ToString(CultureInfo.InvariantCulture),
                "BYRADIUS",
                "10",
                "km",
                "ASC",
                "COUNT",
                "50"
            );

            var nearbyRiderIds =
                (RedisResult[]?)redisResult ?? Array.Empty<RedisResult>();

            _logger.LogInformation(
                "Found {Count} nearby riders for order {OrderId}.",
                nearbyRiderIds.Length,
                orderId);

            foreach (var nearby in nearbyRiderIds)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!int.TryParse(nearby.ToString(), out var riderId))
                    continue;

                if (await db.OrderAssignments.AnyAsync(
                    a => a.OrderId == orderId,
                    cancellationToken))
                    return;

                var lastSeenValue = await redisDb.StringGetAsync(
                    $"rider:{riderId}:last_seen");

                if (!long.TryParse(lastSeenValue.ToString(), out var lastSeen))
                    continue;

                var age =
                    DateTimeOffset.UtcNow.ToUnixTimeSeconds() - lastSeen;

                if (age < 0 || age > 60)
                    continue;

                var rider = await db.Riders.FirstOrDefaultAsync(
                    r => r.Id == riderId,
                    cancellationToken);

                if (rider == null || !rider.IsAvailable)
                    continue;

                var activeOrders = await (
                    from assignment in db.OrderAssignments
                    join assignedOrder in db.Orders
                        on assignment.OrderId equals assignedOrder.Id
                    where assignment.RiderId == riderId
                        && assignedOrder.Status != "DELIVERED"
                        && assignedOrder.Status != "CANCELLED"
                    select assignment
                ).CountAsync(cancellationToken);

                if (activeOrders >= rider.Capacity)
                    continue;

                // Find existing offer for this rider and order.
                var existingOffer = await db.RiderOffers
                    .FirstOrDefaultAsync(
                        o => o.OrderId == orderId
                            && o.RiderId == riderId,
                        cancellationToken);

                if (existingOffer != null)
                {
                    if (existingOffer.Status == "ACCEPTED" ||
                        existingOffer.Status == "PENDING")
                        continue;

                    // Reuse expired/rejected offer after cooldown.
                    if (existingOffer.RespondedAt.HasValue &&
                        existingOffer.RespondedAt.Value >
                        DateTime.UtcNow.AddSeconds(-60))
                        continue;

                    existingOffer.Status = "PENDING";
                    existingOffer.CreatedAt = DateTime.UtcNow;
                    existingOffer.ExpiresAt =
                        DateTime.UtcNow.AddSeconds(120);
                    existingOffer.RespondedAt = null;
                }
                else
                {
                    existingOffer = new RiderOffer
                    {
                        OrderId = orderId,
                        RiderId = riderId,
                        Status = "PENDING",
                        CreatedAt = DateTime.UtcNow,
                        ExpiresAt = DateTime.UtcNow.AddSeconds(120)
                    };

                    db.RiderOffers.Add(existingOffer);
                }

                try
                {
                    await db.SaveChangesAsync(cancellationToken);
                }
                catch (DbUpdateException ex)
                {
                    _logger.LogWarning(
                        ex,
                        "Could not create offer for rider {RiderId}.",
                        riderId);

                    db.Entry(existingOffer).State = EntityState.Detached;
                    continue;
                }

                _logger.LogInformation(
                    "Offer {OfferId} sent to rider {RiderId} for order {OrderId}",
                    existingOffer.Id,
                    riderId,
                    orderId);

                // Wait until offer expires or rider responds.
                await Task.Delay(
                    TimeSpan.FromSeconds(120),
                    cancellationToken);

                var latestOffer = await db.RiderOffers
                    .FirstOrDefaultAsync(
                        o => o.Id == existingOffer.Id,
                        cancellationToken);

                if (latestOffer == null)
                    continue;

                if (latestOffer.Status == "ACCEPTED")
                    return;

                if (latestOffer.Status == "PENDING")
                {
                    latestOffer.Status = "EXPIRED";
                    latestOffer.RespondedAt = DateTime.UtcNow;

                    await db.SaveChangesAsync(cancellationToken);
                }

                if (await db.OrderAssignments.AnyAsync(
                    a => a.OrderId == orderId,
                    cancellationToken))
                    return;

                order = await db.Orders.FirstOrDefaultAsync(
                    o => o.Id == orderId,
                    cancellationToken);

                if (order == null || order.Status != "READY")
                    return;
            }

            _logger.LogWarning(
                "No eligible rider accepted order {OrderId}.",
                orderId);
        }
    }
}
