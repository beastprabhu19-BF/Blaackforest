using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using System.Linq; // Added for .Any()

namespace BigBakeryERP.Pages
{
    public class StoreBranchStockReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<StoreBranchStockReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;

        public List<SelectListItem> Branches { get; set; } = new();
        public List<SelectListItem> Categories { get; set; } = new();
        
        [BindProperty]
        public string? SelectedBranch { get; set; }
        
        public bool IsAdmin { get; set; }

        public StoreBranchStockReportModel(IConfiguration configuration, ILogger<StoreBranchStockReportModel> logger, ITenantAccessor tenantAccessor)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
        }

        private Guid GetCompanyId()
        {
            var companyId = _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
            if (companyId == Guid.Empty)
            {
                var claim = User.FindFirst("CompanyId");
                if (claim != null && Guid.TryParse(claim.Value, out var id))
                {
                    companyId = id;
                }
            }
            return companyId;
        }

        public async Task OnGetAsync()
        {
            await LoadBranchesAsync();
            await LoadCategoriesAsync();
            
            // Set default branch for non-admin users
            IsAdmin = User.IsInRole("Admin");
            if (!IsAdmin)
            {
                var tenantId = _tenantAccessor.Current?.Id;
                if (tenantId != null && tenantId != Guid.Empty)
                {
                    SelectedBranch = tenantId.ToString();
                }
            }
        }

        private async Task LoadBranchesAsync()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT ""TenantId"", ""BranchName"" FROM public.tblbranchmaster WHERE ""CompanyId"" = @CompanyId ORDER BY ""BranchName""";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    Branches.Add(new SelectListItem
                    {
                        Value = reader.GetGuid(0).ToString(),
                        Text = reader.GetString(1)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading branches.");
            }
        }

        private async Task LoadCategoriesAsync()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            Categories.Add(new SelectListItem { Value = "", Text = "-- Select Category --" });

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"SELECT ""IngCatID"", ""IngreCategory"" FROM public.tblingridentscategory ORDER BY ""IngreCategory""";
                await using var cmd = new NpgsqlCommand(sql, con);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    Categories.Add(new SelectListItem
                    {
                        Value = reader.GetInt32(0).ToString(),
                        Text = reader.GetString(1)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading categories.");
            }
        }

        // --- Updated Handler: Removes 'searchTerm', filters by Branch & Category ---
        public async Task<JsonResult> OnGetGenerateReportAsync(string branchTenantId, int? categoryId)
        {
            var companyId = GetCompanyId();
            var rows = new List<object>();

            if (companyId == Guid.Empty) return new JsonResult(rows);

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                var tenantIds = new List<Guid>();

                if (!string.IsNullOrEmpty(branchTenantId) && Guid.TryParse(branchTenantId, out var tId))
                {
                    tenantIds.Add(tId);
                }
                else
                {
                    // Fetch all tenants for this company
                    const string tenantSql = @"SELECT ""TenantId"" FROM public.tblbranchmaster WHERE ""CompanyId"" = @CompanyId";
                    await using var tenantCmd = new NpgsqlCommand(tenantSql, con);
                    tenantCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await using var tenantReader = await tenantCmd.ExecuteReaderAsync();
                    while (await tenantReader.ReadAsync())
                    {
                        tenantIds.Add(tenantReader.GetGuid(0));
                    }
                    await tenantReader.CloseAsync();
                }

                if (!tenantIds.Any())
                {
                    return new JsonResult(rows);
                }

                // Query joins tblstorestock, tblingridents, and tblingridentscategory
                // We use the fetched TenantIds and CategoryId to filter
                var sql = @"
                    SELECT 
                        c.""IngreCategory"" as category,
                        i.""IngredientName"" as itemname,
                        s.quantity,
                        COALESCE(u.""UomName"", i.""Units"", 'Nos') as unit,
                        COALESCE(i.""LastPurRate"", 0) as rate
                    FROM public.tblstorestock s
                    JOIN public.tblingridents i ON s.itemid = i.""IngridID""
                    JOIN public.tblingridentscategory c ON i.""IngCatID"" = c.""IngCatID""
                    LEFT JOIN public.tbluom u ON (CASE WHEN i.""Units"" ~ '^[0-9]+$' THEN CAST(i.""Units"" AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = i.""CompanyId""
                    WHERE s.""TenantId"" = ANY(@TenantIds)";

                if (categoryId.HasValue && categoryId.Value > 0)
                {
                    sql += @" AND i.""IngCatID"" = @CategoryId";
                }

                sql += @" ORDER BY c.""IngreCategory"", i.""IngredientName""";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@TenantIds", tenantIds.ToArray());
                
                if (categoryId.HasValue && categoryId.Value > 0)
                {
                    cmd.Parameters.AddWithValue("@CategoryId", categoryId.Value);
                }

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    // Fix for InvalidCastException: Read quantity as string/object and parse safely
                    string qtyStr = "0";
                    if (!reader.IsDBNull(2))
                    {
                        var val = reader.GetValue(2);
                        qtyStr = val?.ToString() ?? "0";
                    }
                    
                    decimal.TryParse(qtyStr, out decimal qty);
                    decimal rate = reader.IsDBNull(4) ? 0 : reader.GetDecimal(4);

                    rows.Add(new
                    {
                        category = reader.IsDBNull(0) ? "" : reader.GetString(0),
                        itemName = reader.IsDBNull(1) ? "" : reader.GetString(1),
                        quantity = qtyStr,
                        unit = reader.IsDBNull(3) ? "" : reader.GetString(3),
                        value = qty * rate
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating branch stock report.");
            }

            return new JsonResult(rows);
        }
    }
}
