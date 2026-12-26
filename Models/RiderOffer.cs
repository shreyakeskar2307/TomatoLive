namespace TomatoLive.Models
{
    public class RiderOffer
    {
        public Guid Id { get; set; } = Guid.NewGuid();

        public Guid OrderId { get; set; }

        public int RiderId { get; set; }

        public string Status { get; set; } = "PENDING";

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime ExpiresAt { get; set; } =
            DateTime.UtcNow.AddSeconds(30);

        public DateTime? RespondedAt { get; set; }
    }
}