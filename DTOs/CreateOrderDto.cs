using System.ComponentModel.DataAnnotations;

namespace TomatoLive.DTOs
{
    public class CreateOrderDto
    {
        [Required]
        public string RestaurantId { get; set; } = string.Empty;

        [Range(1, 100000)]
        public decimal Total { get; set; }

        [Range(-90, 90)]
        public double RestaurantLat { get; set; }

        [Range(-180, 180)]
        public double RestaurantLng { get; set; }
    }
}