namespace TomatoLive.Models
{
    public class Rider
    {
        public int Id { get; set; }

        public int UserId { get; set; }

        public int Capacity { get; set; } = 2;

        public bool IsAvailable { get; set; } = true;

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }
}