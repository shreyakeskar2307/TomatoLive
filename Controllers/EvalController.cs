
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using StackExchange.Redis;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using System.Text.Json.Serialization;
using TomatoLive.Data;
using TomatoLive.Models;

namespace TomatoLive.Controllers
{
    [ApiController]
    [Route("api/eval")]
    public class EvalController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly IConfiguration _configuration;
        private readonly IConnectionMultiplexer _redis;
        private readonly PasswordHasher<User> _hasher = new();

        public EvalController(
            AppDbContext context,
            IConfiguration configuration,
            IConnectionMultiplexer redis)
        {
            _context = context;
            _configuration = configuration;
            _redis = redis;
        }

        [HttpPost("actors")]
        public async Task<IActionResult> CreateActors(
            [FromBody] CreateActorsRequest request)
        {
            if (request.Customers < 0 ||
                request.Restaurants < 0 ||
                request.Riders < 0 ||
                request.Customers > 50 ||
                request.Restaurants > 50 ||
                request.Riders > 50 ||
                request.RiderCapacity < 1 ||
                request.RiderCapacity > 10 ||
                request.Near == null ||
                request.Near.Lat < -90 ||
                request.Near.Lat > 90 ||
                request.Near.Lng < -180 ||
                request.Near.Lng > 180)
            {
                return BadRequest(new
                {
                    error = "Invalid actor counts, capacity, or location."
                });
            }

            var jwtKey = _configuration["Jwt:Key"];
            var issuer = _configuration["Jwt:Issuer"];
            var audience = _configuration["Jwt:Audience"];

            if (string.IsNullOrWhiteSpace(jwtKey) ||
                string.IsNullOrWhiteSpace(issuer) ||
                string.IsNullOrWhiteSpace(audience))
            {
                return StatusCode(500, new
                {
                    error = "JWT configuration is missing."
                });
            }

            var customers = new List<object>();
            var restaurants = new List<object>();
            var riders = new List<object>();

            var riderLocations = new List<(int Id, double Lat, double Lng)>();

            await using var transaction =
                await _context.Database.BeginTransactionAsync();

            try
            {
                await CreateGroup(
                    "Customer",
                    request.Customers,
                    customers,
                    null);

                await CreateGroup(
                    "Restaurant",
                    request.Restaurants,
                    restaurants,
                    null);

                for (int i = 0; i < request.Riders; i++)
                {
                    var user = CreateUser("Rider", i);
                    _context.Users.Add(user);
                    await _context.SaveChangesAsync();

                    var rider = new Rider
                    {
                        UserId = user.Id,
                        Capacity = request.RiderCapacity,
                        IsAvailable = true
                    };

                    _context.Riders.Add(rider);
                    await _context.SaveChangesAsync();

                    // Keep riders close to the requested location.
                    double lat = request.Near.Lat + (i * 0.0005);
                    double lng = request.Near.Lng + (i * 0.0005);

                    riders.Add(new
                    {
                        id = rider.Id,
                        userId = user.Id,
                        name = user.Name,
                        email = user.Email,
                        role = user.Role,
                        token = GenerateToken(user, jwtKey, issuer, audience)
                    });

                    riderLocations.Add((rider.Id, lat, lng));
                }

                await transaction.CommitAsync();
            }
            catch
            {
                await transaction.RollbackAsync();
                throw;
            }

            // Store rider locations in Redis GEO.
            var redisDb = _redis.GetDatabase();

            foreach (var location in riderLocations)
            {
                await redisDb.GeoAddAsync(
    "riders:locations",
    new GeoEntry(
        location.Lng,
        location.Lat,
        location.Id.ToString()
    )
);

                await redisDb.StringSetAsync(
                    $"rider:{location.Id}:last_seen",
                    DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(),
                    TimeSpan.FromSeconds(120)
                );
            }

            return Ok(new
            {
                customers,
                restaurants,
                riders
            });
        }

        private async Task CreateGroup(
            string role,
            int count,
            List<object> result,
            object? unused)
        {
            for (int i = 0; i < count; i++)
            {
                var user = CreateUser(role, i);

                _context.Users.Add(user);
                await _context.SaveChangesAsync();

                result.Add(new
                {
                    id = user.Id,
                    userId = user.Id,
                    name = user.Name,
                    email = user.Email,
                    role = user.Role,
                    token = GenerateToken(
                        user,
                        _configuration["Jwt:Key"]!,
                        _configuration["Jwt:Issuer"]!,
                        _configuration["Jwt:Audience"]!)
                });
            }
        }

        private User CreateUser(string role, int index)
        {
            var user = new User
            {
                Name = $"Eval {role} {Guid.NewGuid().ToString("N")[..6]}",
                Email = $"eval-{role.ToLower()}-{Guid.NewGuid():N}@tomatolive.test",
                Role = role
            };

            user.PasswordHash = _hasher.HashPassword(
                user,
                Guid.NewGuid().ToString("N"));

            return user;
        }

        private string GenerateToken(
            User user,
            string jwtKey,
            string issuer,
            string audience)
        {
            var claims = new[]
            {
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new Claim(ClaimTypes.Name, user.Name),
                new Claim(ClaimTypes.Email, user.Email),
                new Claim(ClaimTypes.Role, user.Role)
            };

            var credentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
                SecurityAlgorithms.HmacSha256);

            var expiry = _configuration.GetValue<int>(
                "Jwt:ExpiryMinutes", 60);

            var token = new JwtSecurityToken(
                issuer: issuer,
                audience: audience,
                claims: claims,
                expires: DateTime.UtcNow.AddMinutes(expiry),
                signingCredentials: credentials);

            return new JwtSecurityTokenHandler().WriteToken(token);
        }
    }

    public class CreateActorsRequest
    {
        [JsonPropertyName("customers")]
        public int Customers { get; set; }

        [JsonPropertyName("restaurants")]
        public int Restaurants { get; set; }

        [JsonPropertyName("riders")]
        public int Riders { get; set; }

        [JsonPropertyName("rider_capacity")]
        public int RiderCapacity { get; set; } = 2;

        [JsonPropertyName("near")]
        public NearLocation Near { get; set; } = new();
    }

    public class NearLocation
    {
        [JsonPropertyName("lat")]
        public double Lat { get; set; }

        [JsonPropertyName("lng")]
        public double Lng { get; set; }
    }
}
