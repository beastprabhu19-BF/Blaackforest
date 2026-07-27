using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace BigBakeryERP.Pages
{
    public class RegisteredUsersModel : PageModel
    {
        private readonly IConfiguration _configuration;
        private readonly string _connectionString;

        public RegisteredUsersModel(IConfiguration configuration)
        {
            _configuration = configuration;
            _connectionString = _configuration.GetConnectionString("MainDb");
        }

        public List<Registration> Registrations { get; set; } = new List<Registration>();
        
        [BindProperty(SupportsGet = true)]
        public string SearchTerm { get; set; }
        
        [BindProperty(SupportsGet = true)]
        public string PlanFilter { get; set; }
        
        [BindProperty(SupportsGet = true)]
        public DateTime? FromDate { get; set; } = DateTime.Today;
        
        [BindProperty(SupportsGet = true)]
        public DateTime? ToDate { get; set; } = DateTime.Today;

        public async Task<IActionResult> OnGetAsync()
        {
            var isSuperAdminStr = User.FindFirst("IsSuperAdmin")?.Value;
            if (!string.Equals(isSuperAdminStr, "true", StringComparison.OrdinalIgnoreCase))
            {
                return RedirectToPage("/Dashboard");
            }

            try
            {
                await using var conn = new NpgsqlConnection(_connectionString);
                await conn.OpenAsync();

                // Build query with filters
                var sql = "SELECT id, company_name, mobile_no, email, city, no_of_branches, plan, created_at FROM tblregistration WHERE 1=1";
                var parameters = new List<NpgsqlParameter>();

                // Search filter
                if (!string.IsNullOrWhiteSpace(SearchTerm))
                {
                    sql += " AND (LOWER(company_name) LIKE @search OR LOWER(email) LIKE @search OR LOWER(mobile_no) LIKE @search OR LOWER(city) LIKE @search)";
                    parameters.Add(new NpgsqlParameter("@search", $"%{SearchTerm.ToLower()}%"));
                }

                // Plan filter
                if (!string.IsNullOrWhiteSpace(PlanFilter))
                {
                    sql += " AND LOWER(plan) = @plan";
                    parameters.Add(new NpgsqlParameter("@plan", PlanFilter.ToLower()));
                }

                // Date range filter
                if (FromDate.HasValue)
                {
                    sql += " AND created_at >= @fromDate";
                    parameters.Add(new NpgsqlParameter("@fromDate", FromDate.Value.Date));
                }

                if (ToDate.HasValue)
                {
                    sql += " AND created_at <= @toDate";
                    parameters.Add(new NpgsqlParameter("@toDate", ToDate.Value.Date.AddDays(1).AddSeconds(-1)));
                }

                sql += " ORDER BY created_at DESC";

                await using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddRange(parameters.ToArray());

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    Registrations.Add(new Registration
                    {
                        Id = reader.GetInt32(0),
                        CompanyName = reader.IsDBNull(1) ? "" : reader.GetString(1),
                        MobileNo = reader.IsDBNull(2) ? "" : reader.GetString(2),
                        Email = reader.IsDBNull(3) ? "" : reader.GetString(3),
                        City = reader.IsDBNull(4) ? "" : reader.GetString(4),
                        NoOfBranches = reader.IsDBNull(5) ? 0 : reader.GetInt32(5),
                        Plan = reader.IsDBNull(6) ? "" : reader.GetString(6),
                        CreatedAt = reader.IsDBNull(7) ? (DateTime?)null : reader.GetDateTime(7)
                    });
                }

                return Page();
            }
            catch (Exception ex)
            {
                ModelState.AddModelError(string.Empty, $"Error loading registrations: {ex.Message}");
                return Page();
            }
        }
    }

    public class Registration
    {
        public int Id { get; set; }
        public string CompanyName { get; set; }
        public string MobileNo { get; set; }
        public string Email { get; set; }
        public string City { get; set; }
        public int NoOfBranches { get; set; }
        public string Plan { get; set; }
        public DateTime? CreatedAt { get; set; }
    }
}
