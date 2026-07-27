using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace BigBakeryERP.Api.Middleware
{
    public class ReportRoleTransformationMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly ILogger<ReportRoleTransformationMiddleware> _logger;
        private readonly IConfiguration _configuration;

        public ReportRoleTransformationMiddleware(RequestDelegate next, ILogger<ReportRoleTransformationMiddleware> logger, IConfiguration configuration)
        {
            _next = next;
            _logger = logger;
            _configuration = configuration;
        }

        public async Task InvokeAsync(HttpContext context)
        {
            var path = context.Request.Path.Value ?? "";

            // Check if the current page request or AJAX call is for a report page
            if (path.Contains("_Report", StringComparison.OrdinalIgnoreCase))
            {
                var user = context.User;
                bool isAuthenticated = user?.Identity?.IsAuthenticated == true;

                if (isAuthenticated)
                {
                    // Find EmpRoleId and CompanyId claims
                    var empRoleIdClaim = user.FindFirst("EmpRoleId")?.Value;
                    var companyIdClaim = user.FindFirst("CompanyId")?.Value;

                    if (!string.IsNullOrEmpty(empRoleIdClaim) && !string.IsNullOrEmpty(companyIdClaim) &&
                        int.TryParse(empRoleIdClaim, out int roleId) && Guid.TryParse(companyIdClaim, out Guid companyId))
                    {
                        var connectionString = _configuration.GetConnectionString("MainDb");
                        string? roleName = await GetRoleNameAsync(roleId, companyId, connectionString);
                        
                        if (roleName != null && string.Equals(roleName.Trim(), "Accounts Manager", StringComparison.OrdinalIgnoreCase))
                        {
                            var originalIdentity = (ClaimsIdentity)user.Identity;
                            var modifiedClaims = new List<Claim>();

                            // Copy all existing claims except the role claim
                            foreach (var claim in originalIdentity.Claims)
                            {
                                if (claim.Type == ClaimTypes.Role)
                                {
                                    continue;
                                }
                                modifiedClaims.Add(claim);
                            }

                            // Add "Admin" as the primary role so that FindFirst(ClaimTypes.Role) returns "Admin"
                            modifiedClaims.Insert(0, new Claim(ClaimTypes.Role, "Admin"));
                            
                            // Retain "Accounts Manager" role claim as well, just in case it is queried elsewhere
                            modifiedClaims.Add(new Claim(ClaimTypes.Role, "Accounts Manager"));

                            var newIdentity = new ClaimsIdentity(
                                modifiedClaims, 
                                originalIdentity.AuthenticationType, 
                                originalIdentity.NameClaimType, 
                                originalIdentity.RoleClaimType
                            );
                            
                            context.User = new ClaimsPrincipal(newIdentity);
                        }
                    }
                }
            }

            await _next(context);
        }

        private async Task<string?> GetRoleNameAsync(int roleId, Guid companyId, string connectionString)
        {
            try
            {
                using var conn = new NpgsqlConnection(connectionString);
                await conn.OpenAsync();
                
                string query = "SELECT rolename FROM tblrole WHERE roleid = @roleid AND companyid = @companyid";
                using var cmd = new NpgsqlCommand(query, conn);
                cmd.Parameters.AddWithValue("@roleid", roleId);
                cmd.Parameters.AddWithValue("@companyid", companyId);
                
                var result = await cmd.ExecuteScalarAsync();
                return result?.ToString();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching role name for RoleId: {RoleId}, CompanyId: {CompanyId}", roleId, companyId);
                return null;
            }
        }
    }
}



