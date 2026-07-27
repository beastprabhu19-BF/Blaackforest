using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BigBakeryERP.Models;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using BCrypt.Net;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class UserManagementModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<UserManagementModel> _logger;
        private readonly IPermissionService _permissionService;

        public UserManagementModel(IConfiguration configuration, ILogger<UserManagementModel> logger, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb")!;
            _logger = logger;
            _permissionService = permissionService;
        }

        public List<UserModel> UserList { get; set; } = new List<UserModel>();
        public List<BranchMaster> BranchList { get; set; } = new List<BranchMaster>();

        [BindProperty]
        public UserUpdateModel Form { get; set; } = new UserUpdateModel();

        public class UserModel
        {
            public Guid UserId { get; set; }
            public string UserName { get; set; }
            public string Role { get; set; }
            public string BranchName { get; set; }
            public Guid? TenantId { get; set; }
            public string Email { get; set; }
        }

        public class UserUpdateModel
        {
            public Guid UserId { get; set; }
            public string UserName { get; set; }
            public string Password { get; set; }
        }

        private Guid GetCompanyId()
        {
            var claim = User.FindFirst("CompanyId");
            if (claim != null && Guid.TryParse(claim.Value, out Guid companyId))
                return companyId;
            return Guid.Empty;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!User.IsInRole("Admin"))
            {
                return RedirectToPage("/AccessDenied");
            }

            LoadBranches();
            LoadUsers();
            return Page();
        }

        private void LoadBranches()
        {
            BranchList.Clear();
            using var con = new NpgsqlConnection(_conn);
            con.Open();
            string query = "SELECT \"TenantId\", \"BranchName\" FROM tblbranchmaster WHERE \"CompanyId\" = @CompanyId ORDER BY \"BranchName\"";
            using var cmd = new NpgsqlCommand(query, con);
            cmd.Parameters.AddWithValue("@CompanyId", GetCompanyId());
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                BranchList.Add(new BranchMaster
                {
                    TenantId = reader.GetGuid(0),
                    BranchName = reader.IsDBNull(1) ? "" : reader.GetString(1)
                });
            }
        }

        private void LoadUsers()
        {
            UserList.Clear();
            using var con = new NpgsqlConnection(_conn);
            con.Open();
            string query = @"
                SELECT u.""UserId"", u.""UserName"", u.""Role"", u.""TenantId"", u.""Email"", b.""BranchName""
                FROM public.""Users"" u
                LEFT JOIN tblbranchmaster b ON u.""TenantId"" = b.""TenantId""
                WHERE u.""CompanyId"" = @CompanyId
                ORDER BY u.""UserName""";
            
            using var cmd = new NpgsqlCommand(query, con);
            cmd.Parameters.AddWithValue("@CompanyId", GetCompanyId());
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                UserList.Add(new UserModel
                {
                    UserId = reader.GetGuid(0),
                    UserName = reader.IsDBNull(1) ? "Unknown" : reader.GetString(1),
                    Role = reader.IsDBNull(2) ? "" : reader.GetString(2),
                    TenantId = reader.IsDBNull(3) ? (Guid?)null : reader.GetGuid(3),
                    Email = reader.IsDBNull(4) ? "" : reader.GetString(4),
                    BranchName = reader.IsDBNull(5) ? "System / Company Admin" : reader.GetString(5)
                });
            }
        }

        public async Task<IActionResult> OnPostUpdateAsync()
        {
            if (!User.IsInRole("Admin")) return RedirectToPage("/AccessDenied");

            if (Form.UserId == Guid.Empty || string.IsNullOrWhiteSpace(Form.UserName))
            {
                TempData["ErrorMessage"] = "Invalid request.";
                return RedirectToPage();
            }

            try
            {
                using var con = new NpgsqlConnection(_conn);
                con.Open();

                string query = "UPDATE public.\"Users\" SET \"UserName\" = @UserName";
                if (!string.IsNullOrWhiteSpace(Form.Password))
                {
                    query += ", \"PasswordHash\" = @PasswordHash";
                }
                query += " WHERE \"UserId\" = @UserId AND \"CompanyId\" = @CompanyId";

                using var cmd = new NpgsqlCommand(query, con);
                cmd.Parameters.AddWithValue("@UserName", Form.UserName);
                cmd.Parameters.AddWithValue("@UserId", Form.UserId);
                cmd.Parameters.AddWithValue("@CompanyId", GetCompanyId());

                if (!string.IsNullOrWhiteSpace(Form.Password))
                {
                    string hashedPassword = BCrypt.Net.BCrypt.HashPassword(Form.Password);
                    cmd.Parameters.AddWithValue("@PasswordHash", hashedPassword);
                }

                int rowsAffected = await cmd.ExecuteNonQueryAsync();
                if (rowsAffected > 0)
                {
                    TempData["SuccessMessage"] = "User updated successfully!";
                }
                else
                {
                    TempData["ErrorMessage"] = "User not found or access denied.";
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating user.");
                TempData["ErrorMessage"] = "Error updating user.";
            }

            return RedirectToPage();
        }
    }
}
