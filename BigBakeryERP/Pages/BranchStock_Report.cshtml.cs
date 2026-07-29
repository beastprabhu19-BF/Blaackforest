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
    public class BranchStockReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<BranchStockReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;

        public List<SelectListItem> Branches { get; set; } = new();
        public List<SelectListItem> Categories { get; set; } = new();

        public BranchStockReportModel(IConfiguration configuration, ILogger<BranchStockReportModel> logger, ITenantAccessor tenantAccessor)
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

        public bool IsAdmin { get; set; }

        public async Task OnGetAsync()
        {
            var role = User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin";
            await LoadBranchesAsync();
            await LoadCategoriesAsync();
        }

        private async Task LoadBranchesAsync()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string sql;
                if (IsAdmin)
                {
                    sql = @"SELECT ""TenantId"", ""BranchName"" FROM public.tblbranchmaster WHERE ""CompanyId"" = @CompanyId ORDER BY ""BranchName""";
                }
                else
                {
                     // For non-admin, filter by their TenantId
                    sql = @"SELECT ""TenantId"", ""BranchName"" FROM public.tblbranchmaster WHERE ""CompanyId"" = @CompanyId AND ""TenantId"" = @TenantId ORDER BY ""BranchName""";
                }

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                if (!IsAdmin)
                {
                    var tenantId = _tenantAccessor.Current?.Id;
                    if (tenantId == null)
                    {
                         // Fallback check against user claims if accessor empty
                         var tClaim = User.FindFirst("TenantId"); 
                         if(tClaim != null && Guid.TryParse(tClaim.Value, out var guidT)) tenantId = guidT;
                    }

                    if (tenantId.HasValue)
                    {
                        cmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
                    }
                    else
                    {
                        // No tenant found? Show nothing or throw error. 
                        // Empty list means dropdown empty
                        return; 
                    }
                }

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

                const string sql = @"SELECT categoryid, category FROM public.tblcategory WHERE ""CompanyId"" = @CompanyId ORDER BY category";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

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

                // Query joins tblstock, tblitems, and tblcategory
                // Shows positive and negative stocks, excludes zero (0) quantity
                var sql = @"
                    SELECT 
                        c.category,
                        i.itemname,
                        s.quantity,
                        COALESCE(u.""UomName"", i.uom, 'Nos') as unit,
                        COALESCE(i.mrpprice, 0) as mrp
                    FROM public.tblstock s
                    JOIN public.tblitems i ON s.itemid = i.itemid
                    JOIN public.tblcategory c ON s.categoryid = c.categoryid
                    LEFT JOIN public.tbluom u ON (CASE WHEN i.uom ~ '^[0-9]+$' THEN CAST(i.uom AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = i.""CompanyId""
                    WHERE s.""TenantId"" = ANY(@TenantIds) AND CAST(s.quantity AS NUMERIC) <> 0";

                if (categoryId.HasValue && categoryId.Value > 0)
                {
                    sql += " AND s.categoryid = @CategoryId";
                }

                sql += " ORDER BY c.category, i.itemname";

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
                    decimal mrp = reader.IsDBNull(4) ? 0 : reader.GetDecimal(4);

                    rows.Add(new
                    {
                        category = reader.IsDBNull(0) ? "" : reader.GetString(0),
                        itemName = reader.IsDBNull(1) ? "" : reader.GetString(1),
                        quantity = qtyStr,
                        unit = reader.IsDBNull(3) ? "" : reader.GetString(3),
                        value = qty * mrp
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