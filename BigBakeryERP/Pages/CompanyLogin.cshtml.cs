using System;
using System.ComponentModel.DataAnnotations;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using System.Threading.Tasks;
using BigBakeryERP.Api.Models; 
using BigBakeryERP.Models;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using System.Collections.Generic;
using Npgsql;
using System.Linq;

namespace BigBakeryERP.Pages
{
    [ValidateAntiForgeryToken]
    public class CompanyLoginModel : PageModel
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<CompanyLoginModel> _logger;
        private readonly ActiveTokenManager _tokenManager;
        private readonly IPermissionService _permissionService;
        private readonly string _connectionString;

        public CompanyLoginModel(IConfiguration configuration, ILogger<CompanyLoginModel> logger, ActiveTokenManager tokenManager, IPermissionService permissionService)
        {
            _configuration = configuration;
            _logger = logger;
            _tokenManager = tokenManager;
            _permissionService = permissionService;
            _connectionString = _configuration.GetConnectionString("MainDb");
        }

        [BindProperty, Required]
        public string UserName { get; set; } = string.Empty;

        [BindProperty, Required, DataType(DataType.Password)]
        public string Password { get; set; } = string.Empty;

        public string ErrorMessage { get; set; } = string.Empty;

        public void OnGet()
        {
        }

        public async Task<IActionResult> OnPostAsync()
        {
            if (string.IsNullOrWhiteSpace(UserName) || string.IsNullOrWhiteSpace(Password))
            {
                ModelState.AddModelError(string.Empty, "Please enter both username and password.");
                return Page();
            }

            User? user = null;
            try
            {
                await using var conn = new NpgsqlConnection(_connectionString);
                await conn.OpenAsync();

                // 1. Fetch User
                // Using quoted identifiers to match EF Core default behavior
                var userSql = "SELECT * FROM \"Users\" WHERE LOWER(\"UserName\") = LOWER(@UserName)"; 
                await using (var cmd = new NpgsqlCommand(userSql, conn))
                {
                    cmd.Parameters.AddWithValue("UserName", UserName);
                    await using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        if (await reader.ReadAsync())
                        {
                            user = new User
                            {
                                UserId = reader.GetGuid(reader.GetOrdinal("UserId")),
                                UserName = reader.GetString(reader.GetOrdinal("UserName")),
                                PasswordHash = reader.GetString(reader.GetOrdinal("PasswordHash")),
                                Role = reader.IsDBNull(reader.GetOrdinal("Role")) ? null : reader.GetString(reader.GetOrdinal("Role")),
                                CompanyId = reader.GetGuid(reader.GetOrdinal("CompanyId")),
                                TenantId = reader.IsDBNull(reader.GetOrdinal("TenantId")) ? (Guid?)null : reader.GetGuid(reader.GetOrdinal("TenantId")),
                                EmpRoleId = reader.IsDBNull(reader.GetOrdinal("EmpRoleId")) ? null : reader["EmpRoleId"].ToString()
                            };
                        }
                    }
                }

                if (user == null)
                {
                    ModelState.AddModelError(string.Empty, "Invalid username or password.");
                    return Page();
                }

                bool isPasswordValid = BCrypt.Net.BCrypt.Verify(Password, user.PasswordHash);
                if (!isPasswordValid)
                {
                    ModelState.AddModelError(string.Empty, "Invalid username or password.");
                    return Page();
                }

                // --- Check for Trial Expiration and Company Status ---
                bool isTrial = false;
                DateTime? trialEndDate = null;
                bool isSuperAdmin = false;
                bool isActive = true;

                var trialCheckSql = "SELECT \"IsTrial\", \"TrialEndDate\", \"IsSuperAdmin\", \"IsActive\" FROM tblsubcompany WHERE \"CompanyId\" = @CompanyId";
                await using (var trialCmd = new NpgsqlCommand(trialCheckSql, conn))
                {
                    trialCmd.Parameters.AddWithValue("CompanyId", user.CompanyId);
                    await using (var reader = await trialCmd.ExecuteReaderAsync())
                    {
                        if (await reader.ReadAsync())
                        {
                            isTrial = reader.IsDBNull(reader.GetOrdinal("IsTrial")) ? false : reader.GetBoolean(reader.GetOrdinal("IsTrial"));
                            trialEndDate = reader.IsDBNull(reader.GetOrdinal("TrialEndDate")) ? (DateTime?)null : reader.GetDateTime(reader.GetOrdinal("TrialEndDate"));
                            isSuperAdmin = !reader.IsDBNull(reader.GetOrdinal("IsSuperAdmin")) && reader.GetBoolean(reader.GetOrdinal("IsSuperAdmin"));
                            isActive = !reader.IsDBNull(reader.GetOrdinal("IsActive")) && reader.GetBoolean(reader.GetOrdinal("IsActive"));
                        }
                    }
                }

                if (!isActive)
                {
                    ModelState.AddModelError(string.Empty, "Please contact Administrator - Bigdbiz Solutions.");
                    return Page();
                }

                if (isTrial && trialEndDate.HasValue && DateTime.Now.Date > trialEndDate.Value.Date)
                {
                    ModelState.AddModelError(string.Empty, "Your Free Trial has expired. Please upgrade your plan to continue accessing your data.");
                    return Page();
                }

                if (user.Role == "Admin")
                {
                     // Admin Logic
                     var adminKey = $"Admin_{user.CompanyId}";
                     _tokenManager.RemoveToken(adminKey);

                     // Fetch TenantIds for this Company
                     var tenantIds = new List<Guid>();
                     var tenantSql = "SELECT \"TenantId\" FROM tblbranchmaster WHERE \"CompanyId\" = @CompanyId";
                     
                     await using (var cmd = new NpgsqlCommand(tenantSql, conn))
                     {
                         cmd.Parameters.AddWithValue("CompanyId", user.CompanyId);
                         await using (var reader = await cmd.ExecuteReaderAsync())
                         {
                             while (await reader.ReadAsync())
                             {
                                 tenantIds.Add(reader.GetGuid(0));
                             }
                         }
                     }

                     foreach (var tenantId in tenantIds)
                     {
                         _tokenManager.RemoveToken($"User_{tenantId}");
                     }

                     var token = await GenerateJwtTokenAsync(user, isSuperAdmin);
                     _tokenManager.TrySetActiveToken(adminKey, token);

                     Response.Cookies.Append("X-Access-Token", token, new CookieOptions
                     {
                        HttpOnly = true,
                        SameSite = SameSiteMode.Lax,
                        Secure = false 
                     });

                     return Redirect("/Home");
                }
                else if (user.Role == "User")
                {
                    // User Logic
                     var adminKey = $"Admin_{user.CompanyId}";
                     if (_tokenManager.HasActiveToken(adminKey))
                     {
                         _tokenManager.RemoveToken(adminKey);
                     }

                     var userKey = $"User_{user.TenantId}";
                     var token = await GenerateJwtTokenAsync(user, isSuperAdmin);
                     _tokenManager.TrySetActiveToken(userKey, token);

                     string redirectUrl = "/Home";
                     string cookieDomain = null;

                     if (user.TenantId.HasValue)
                     {
                         // Fetch SubDomain
                         string subDomain = null;
                         var branchSql = "SELECT \"SubDomain\" FROM tblbranchmaster WHERE \"TenantId\" = @TenantId";
                         await using (var cmd = new NpgsqlCommand(branchSql, conn))
                         {
                             cmd.Parameters.AddWithValue("TenantId", user.TenantId.Value);
                             var result = await cmd.ExecuteScalarAsync();
                             if (result != null && result != DBNull.Value)
                             {
                                 subDomain = result.ToString();
                             }
                         }

                         if (!string.IsNullOrEmpty(subDomain))
                         {
                             var request = HttpContext.Request;
                             var host = request.Host.Host;
                             var port = request.Host.Port;
                             var scheme = request.Scheme;
                             
                             bool isIpOrLocalhost = host.Contains("localhost") || System.Net.IPAddress.TryParse(host, out _);

                             if (isIpOrLocalhost)
                             {
                                 cookieDomain = null;
                                 redirectUrl = "/Home";
                             }
                             else
                             {
                                 // Extract base domain (e.g., example.com from www.example.com or subdomain.example.com)
                                 var parts = host.Split('.');
                                 string baseDomain;
                                 
                                 if (parts.Length >= 2)
                                 {
                                     // Get the last two parts (domain.tld)
                                     baseDomain = string.Join(".", parts.Skip(parts.Length - 2));
                                     cookieDomain = baseDomain;
                                 }
                                 else
                                 {
                                     baseDomain = host;
                                     cookieDomain = null;
                                 }
                                 
                                 // Construct the new host with subdomain
                                 string newHost = $"{subDomain}.{baseDomain}";
                                 if (port.HasValue) newHost += $":{port}";
                                 redirectUrl = $"{scheme}://{newHost}/Home";
                             }
                         }
                     }

                     var cookieOptions = new CookieOptions
                     {
                         HttpOnly = true,
                         SameSite = SameSiteMode.Lax,
                         Secure = Request.Scheme == "https"
                     };
                     if (!string.IsNullOrEmpty(cookieDomain)) cookieOptions.Domain = cookieDomain;

                     Response.Cookies.Append("X-Access-Token", token, cookieOptions);
                     return Redirect(redirectUrl);
                }
                else if (user.Role == "Employee")
                {
                     var adminKey = $"Admin_{user.CompanyId}";
                     if (_tokenManager.HasActiveToken(adminKey)) _tokenManager.RemoveToken(adminKey);

                     if (string.IsNullOrEmpty(user.EmpRoleId) || !int.TryParse(user.EmpRoleId, out int empRoleId) || empRoleId <= 0)
                     {
                         ModelState.AddModelError(string.Empty, "Employee does not have a valid role assigned.");
                         return Page();
                     }

                     var token = await GenerateJwtTokenAsync(user, isSuperAdmin);
                     if (user.TenantId != null)
                     {
                         _tokenManager.TrySetActiveToken($"User_{user.TenantId}", token);
                     }
                     
                     await _permissionService.PreloadPermissionsAsync(empRoleId);

                     Response.Cookies.Append("X-Access-Token", token, new CookieOptions
                     {
                         HttpOnly = true,
                         SameSite = SameSiteMode.Lax,
                         Secure = false
                     });

                     return Redirect("/Home");
                }

                ModelState.AddModelError(string.Empty, "Unsupported role.");
                return Page();

            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Login error");
                ModelState.AddModelError(string.Empty, "Database error occurred.");
                return Page();
            }
        }
        
        private async Task<string> GenerateJwtTokenAsync(User user, bool isSuperAdmin)
        {
            var keyString = _configuration["Jwt:Key"];
            if (string.IsNullOrEmpty(keyString) || keyString.Length < 32)
            {
                throw new InvalidOperationException("Jwt:Key is missing or too short.");
            }

            var claims = new List<Claim>
            {
                new Claim(ClaimTypes.Name, user.UserName),
                new Claim("UserName", user.UserName),
                new Claim(ClaimTypes.Role, user.Role ?? ""),
                new Claim("CompanyId", user.CompanyId.ToString()),
                new Claim("TenantId", user.TenantId?.ToString() ?? string.Empty),
                new Claim("UserId", user.UserId.ToString()),
                new Claim("EmpRoleId", user.EmpRoleId?.ToString() ?? ""),
                new Claim("IsSuperAdmin", isSuperAdmin.ToString())
            };

            if (user.Role == "Employee")
            {
                try
                {
                    await using var con = new NpgsqlConnection(_connectionString);
                    await con.OpenAsync();

                    var sql = @"SELECT d.""DepartmentName"", dg.""Designation""
                                FROM ""Users"" u
                                INNER JOIN tblRole r ON u.""EmpRoleId"" = CAST(r.RoleId AS VARCHAR)
                                LEFT JOIN tblDepartment d ON r.DeptId = d.""DepartmentId""
                                LEFT JOIN tblDesignation dg ON r.DesgnId = dg.""DesignationId""
                                WHERE u.""UserId"" = @UserId 
                                LIMIT 1";

                    await using var cmd = new NpgsqlCommand(sql, con);
                    cmd.Parameters.AddWithValue("@UserId", user.UserId);

                    await using var reader = await cmd.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        var department = reader.IsDBNull(0) ? "" : reader.GetString(0);
                        var designation = reader.IsDBNull(1) ? "" : reader.GetString(1);

                        claims.Add(new Claim("Department", department));
                        claims.Add(new Claim("Designation", designation));
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to retrieve department/designation for user: {UserName}", user.UserName);
                }
            }

            if (user.TenantId != null)
            {
                try
                {
                    await using var con = new NpgsqlConnection(_connectionString);
                    await con.OpenAsync();
                    var sql = "SELECT \"BranchType\", \"BranchName\" FROM tblbranchmaster WHERE \"TenantId\" = @TenantId LIMIT 1";
                    await using var cmd = new NpgsqlCommand(sql, con);
                    cmd.Parameters.AddWithValue("@TenantId", user.TenantId.Value);
                    await using var reader = await cmd.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        var branchType = reader.IsDBNull(0) ? "" : reader.GetString(0);
                        var branchName = reader.IsDBNull(1) ? "" : reader.GetString(1);
                        claims.Add(new Claim("BranchType", branchType));
                        claims.Add(new Claim("BranchName", branchName));
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to retrieve branch info for user: {UserName}", user.UserName);
                }
            }

            var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(keyString));
            var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

            var expireHours = _configuration.GetValue<double>("Jwt:ExpireHours", 2);
            var expires = DateTime.UtcNow.AddHours(expireHours);

            var jwtToken = new JwtSecurityToken(
                issuer: _configuration["Jwt:Issuer"],
                audience: _configuration["Jwt:Issuer"],
                claims: claims,
                expires: expires,
                signingCredentials: creds
            );

            return new JwtSecurityTokenHandler().WriteToken(jwtToken);
        }

    }
}