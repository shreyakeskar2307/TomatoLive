namespace TomatoLive.Models
{
    public class Order
    {
        public Guid Id { get; set; } = Guid.NewGuid();

        public string CustomerId { get; set; } = string.Empty;

        public string RestaurantId { get; set; } = string.Empty;

        public decimal Total { get; set; }

        public double RestaurantLat { get; set; }

        public double RestaurantLng { get; set; }

        public string Status { get; set; } = "PENDING_PAYMENT";

        public string IdempotencyKey { get; set; } = string.Empty;

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime? UpdatedAt { get; set; }
    }
}