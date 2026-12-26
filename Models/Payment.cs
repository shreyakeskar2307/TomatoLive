
namespace TomatoLive.Models
{
    public class Payment
    {
        public Guid Id { get; set; } = Guid.NewGuid();

        public Guid OrderId { get; set; }

        public string EventId { get; set; } = string.Empty;

        public decimal Amount { get; set; }

        public string Status { get; set; } = "SUCCEEDED";

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }
}
