namespace TomatoLive.Models
{
    public class OrderAssignment
    {
        public Guid Id { get; set; } = Guid.NewGuid();

        public Guid OrderId { get; set; }

        public int RiderId { get; set; }

        public DateTime AssignedAt { get; set; } = DateTime.UtcNow;
    }
}