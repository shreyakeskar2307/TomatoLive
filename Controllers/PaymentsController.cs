
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.Json.Serialization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TomatoLive.Data;
using TomatoLive.Models;

namespace TomatoLive.Controllers
{
    [ApiController]
    [Route("api/payments")]
    public class PaymentsController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly IConfiguration _configuration;

        public PaymentsController(
            AppDbContext context,
            IConfiguration configuration)
        {
            _context = context;
            _configuration = configuration;
        }

        [HttpPost("webhook")]
        [AllowAnonymous]
        public async Task<IActionResult> Webhook()
        {
            var secret = _configuration["Payments:WebhookSecret"];

            if (string.IsNullOrWhiteSpace(secret))
                return StatusCode(500, new { error = "Webhook secret is not configured." });

            using var reader = new StreamReader(
                Request.Body,
                Encoding.UTF8,
                leaveOpen: true);

            var rawBody = await reader.ReadToEndAsync();

            // Verify X-Signature header
            var signatureHeader = Request.Headers["X-Signature"].ToString();

            string? timestamp = null;
            string? signature = null;

            foreach (var part in signatureHeader.Split(','))
            {
                var pieces = part.Trim().Split('=', 2);

                if (pieces.Length != 2)
                    continue;

                if (pieces[0] == "t")
                    timestamp = pieces[1];

                if (pieces[0] == "v1")
                    signature = pieces[1];
            }

            if (!long.TryParse(timestamp, out var unixTimestamp) ||
                string.IsNullOrWhiteSpace(signature))
            {
                return Unauthorized(new { error = "Invalid signature header." });
            }

            var currentTimestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            if (Math.Abs(currentTimestamp - unixTimestamp) > 300)
                return Unauthorized(new { error = "Webhook timestamp expired." });

            var signedPayload = $"{timestamp}.{rawBody}";

            using var hmac = new HMACSHA256(
                Encoding.UTF8.GetBytes(secret));

            var expectedSignature = hmac.ComputeHash(
                Encoding.UTF8.GetBytes(signedPayload));

            byte[] receivedSignature;

            try
            {
                receivedSignature = Convert.FromHexString(signature);
            }
            catch (FormatException)
            {
                return Unauthorized(new { error = "Invalid signature format." });
            }

            if (!CryptographicOperations.FixedTimeEquals(
                expectedSignature,
                receivedSignature))
            {
                return Unauthorized(new { error = "Invalid webhook signature." });
            }

            PaymentWebhookRequest? webhook;

            try
            {
                webhook = JsonSerializer.Deserialize<PaymentWebhookRequest>(
                    rawBody,
                    new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true
                    });
            }
            catch (JsonException)
            {
                return BadRequest(new { error = "Invalid JSON payload." });
            }

            if (webhook == null ||
                string.IsNullOrWhiteSpace(webhook.Id) ||
                webhook.Type != "payment.succeeded" ||
                webhook.Data == null)
            {
                return BadRequest(new { error = "Invalid payment event." });
            }

            // Duplicate event protection
            var existingEvent = await _context.Payments
                .AnyAsync(p => p.EventId == webhook.Id);

            if (existingEvent)
                return Ok(new { message = "Webhook already processed." });

            var order = await _context.Orders
                .FirstOrDefaultAsync(o => o.Id == webhook.Data.OrderId);

            if (order == null)
                return NotFound(new { error = "Order not found." });

            if (order.Status != "PENDING_PAYMENT")
                return Conflict(new { error = "Order is not awaiting payment." });

            if (webhook.Data.Amount != order.Total)
                return BadRequest(new { error = "Payment amount does not match order total." });

            var paymentAlreadyExists = await _context.Payments
                .AnyAsync(p => p.OrderId == order.Id);

            if (paymentAlreadyExists)
                return Ok(new { message = "Payment already processed." });

            var payment = new Payment
            {
                OrderId = order.Id,
                EventId = webhook.Id,
                Amount = webhook.Data.Amount,
                Status = "SUCCEEDED",
                CreatedAt = DateTime.UtcNow
            };

            order.Status = "PLACED";
            order.UpdatedAt = DateTime.UtcNow;

            _context.Payments.Add(payment);

            await _context.SaveChangesAsync();

            return Ok(new
            {
                message = "Payment verified successfully.",
                orderId = order.Id,
                orderStatus = order.Status
            });
        }
    }

    public class PaymentWebhookRequest
    {
        public string Id { get; set; } = string.Empty;

        public string Type { get; set; } = string.Empty;

        public PaymentWebhookData? Data { get; set; }
    }

 public class PaymentWebhookData
{
    [JsonPropertyName("order_id")]
    public Guid OrderId { get; set; }

    [JsonPropertyName("amount")]
    public decimal Amount { get; set; }
}
}
