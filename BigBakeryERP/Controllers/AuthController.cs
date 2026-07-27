using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using BigBakeryERP.Api.Data;
using Microsoft.EntityFrameworkCore;
using System.IdentityModel.Tokens.Jwt;
using Microsoft.IdentityModel.Tokens;
using System.Text;
using System.Security.Claims;
using Microsoft.Extensions.Configuration;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Models;
using BigBakeryERP.Services;
using Microsoft.Extensions.Logging;
using System.Linq;

namespace BigBakeryERP.Api.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class AuthController : ControllerBase
    {
        private readonly MainDbContext _db;
        private readonly IConfiguration _config;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly ILogger<AuthController> _logger;
        private readonly ActiveTokenManager _tokenManager;

        public AuthController(MainDbContext db, IConfiguration config, ITenantAccessor tenantAccessor, ILogger<AuthController> logger, ActiveTokenManager tokenManager)
        {
            _db = db; _config = config; _tenantAccessor = tenantAccessor; _logger = logger; _tokenManager = tokenManager;
        }

        [HttpPost("login")]
        public async Task<IActionResult> Login([FromBody] LoginDto dto)
        {
            var user = await _db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Email == dto.Email);
            if (user == null || !BCrypt.Net.BCrypt.Verify(dto.Password, user.PasswordHash)) return Unauthorized();

            var branchMaster = await _db.BranchMasters.FindAsync(user.TenantId);
            var token = GenerateToken(user, branchMaster?.TenantId);
            return Ok(new { token, tenantId = user.TenantId });
        }

        [HttpPost("logout")]
        [AllowAnonymous] // Allow anonymous to handle expired tokens
        public IActionResult Logout()
        {
            try
            {
                // Get the token from the cookie
                var token = Request.Cookies["X-Access-Token"];
                
                if (!string.IsNullOrEmpty(token))
                {
                    try
                    {
                        var tokenHandler = new JwtSecurityTokenHandler();
                        var jsonToken = tokenHandler.ReadJwtToken(token);
                        
                        // Extract claims from token
                        var userName = jsonToken.Claims.FirstOrDefault(c => c.Type == "UserName")?.Value;
                        var role = jsonToken.Claims.FirstOrDefault(c => c.Type == "Role")?.Value;
                        var companyIdClaim = jsonToken.Claims.FirstOrDefault(c => c.Type == "CompanyId")?.Value;
                        var tenantIdClaim = jsonToken.Claims.FirstOrDefault(c => c.Type == "TenantId")?.Value;

                        _logger.LogInformation("Logout attempt. Username: {UserName}, Role: {Role}", userName ?? "Unknown", role ?? "Unknown");

                        // Determine key based on role
                        string key = "";
                        if (role == "Admin" && !string.IsNullOrEmpty(companyIdClaim))
                        {
                            key = $"Admin_{companyIdClaim}";
                        }
                        else if (role == "User" && !string.IsNullOrEmpty(tenantIdClaim))
                        {
                            key = $"User_{tenantIdClaim}";
                        }

                        if (!string.IsNullOrEmpty(key))
                        {
                            // Remove the active token
                            _tokenManager.RemoveToken(key);
                            _logger.LogInformation("User {UserName} logged out successfully. Removed token for key: {Key}", userName, key);
                        }
                        else
                        {
                            _logger.LogWarning("Could not determine key for logout. Username: {UserName}. Clearing all tokens.", userName);
                            // Clear all tokens as a fallback
                            _tokenManager.ClearAllTokens();
                        }
                    }
                    catch (Exception tokenEx)
                    {
                        _logger.LogError(tokenEx, "Error parsing token during logout. Clearing all tokens.");
                        // If we can't parse the token, clear all tokens
                        _tokenManager.ClearAllTokens();
                    }
                }
                else
                {
                    _logger.LogInformation("No token found during logout. Clearing all tokens as fallback.");
                    // Clear all tokens if no token found
                    _tokenManager.ClearAllTokens();
                }

                return Ok(new { message = "Logged out successfully" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during logout");
                // Even if everything fails, clear all tokens to ensure logout works
                _tokenManager.ClearAllTokens();
                return Ok(new { message = "Logged out successfully" });
            }
        }

        private string GenerateToken(Models.User user, Guid? tenantId)
        {
            var key = Encoding.ASCII.GetBytes(_config["Jwt:Key"]!); // Use null-forgiving operator
            var tokenHandler = new JwtSecurityTokenHandler();
            var claims = new List<Claim> { new Claim(ClaimTypes.Name, user.Email), new Claim("uid", user.UserId.ToString()) }; // Use user.UserId
            if (tenantId.HasValue) claims.Add(new Claim("tid", tenantId.Value.ToString()));
            if (!string.IsNullOrEmpty(user.Role)) claims.Add(new Claim(ClaimTypes.Role, user.Role)); // Add role claim

            var tokenDescriptor = new SecurityTokenDescriptor
            {
                Subject = new ClaimsIdentity(claims),
                Expires = DateTime.UtcNow.AddHours(double.Parse(_config["Jwt:ExpireHours"]!)), // Use null-forgiving operator
                Issuer = _config["Jwt:Issuer"]!, // Use null-forgiving operator
                SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(key), SecurityAlgorithms.HmacSha256Signature)
            };
            var token = tokenHandler.CreateToken(tokenDescriptor);
            return tokenHandler.WriteToken(token);
        }
    }

    public class LoginDto { public string Email { get; set; } public string Password { get; set; } }
}
