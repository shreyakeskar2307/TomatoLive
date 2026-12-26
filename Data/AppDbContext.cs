using Microsoft.EntityFrameworkCore;
using TomatoLive.Models;

namespace TomatoLive.Data
{
    public class AppDbContext : DbContext
    {
        public AppDbContext(DbContextOptions<AppDbContext> options)
            : base(options)
        {
        }

        public DbSet<Product> Products { get; set; }
        public DbSet<User> Users { get; set; }
        public DbSet<Order> Orders { get; set; }
        public DbSet<Payment> Payments { get; set; }
        public DbSet<Rider> Riders { get; set; }
        public DbSet<RiderOffer> RiderOffers { get; set; }
        public DbSet<OrderAssignment> OrderAssignments { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            modelBuilder.Entity<User>()
                .HasIndex(u => u.Email)
                .IsUnique();

            modelBuilder.Entity<Order>()
                .HasIndex(o => new { o.CustomerId, o.IdempotencyKey })
                .IsUnique();

            modelBuilder.Entity<Payment>()
                .HasIndex(p => p.EventId)
                .IsUnique();

            modelBuilder.Entity<Payment>()
                .HasIndex(p => p.OrderId)
                .IsUnique();

            modelBuilder.Entity<Order>()
                .Property(o => o.Total)
                .HasPrecision(10, 2);

            modelBuilder.Entity<Payment>()
                .Property(p => p.Amount)
                .HasPrecision(10, 2);

            modelBuilder.Entity<Rider>()
                .HasIndex(r => r.UserId)
                .IsUnique();

            modelBuilder.Entity<RiderOffer>()
                .HasIndex(o => new { o.OrderId, o.RiderId })
                .IsUnique();

            modelBuilder.Entity<OrderAssignment>()
                .HasIndex(a => a.OrderId)
                .IsUnique();

            modelBuilder.Entity<OrderAssignment>()
                .HasIndex(a => a.RiderId);
        }
    }
}