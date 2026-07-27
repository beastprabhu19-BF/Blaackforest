using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using Microsoft.AspNetCore.Mvc.Rendering;
using System.Security.Claims;

namespace BigBakeryERP.Pages
{
    public class ProductionStockReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<ProductionStockReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;

        public ProductionStockReportModel(IConfiguration configuration, ILogger<ProductionStockReportModel> logger, ITenantAccessor tenantAccessor)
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
        public List<SelectListItem> ProductionList { get; set; } = new List<SelectListItem>();
        public List<SelectListItem> Categories { get; set; } = new List<SelectListItem>();

        public async Task OnGetAsync()
        {
            var role = User.FindFirst(ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin";

            // Always load list for dropdown
            LoadProductionList();
            await LoadCategoriesAsync();
        }

        private void LoadProductionList()
        {
            try
            {
                using var con = new NpgsqlConnection(_conn);
                con.Open();
                var companyId = GetCompanyId();

                if (IsAdmin)
                {
                    var sql = "SELECT productionid, productionname FROM tblproduction WHERE companyid = @cid ORDER BY productionname";
                    using var cmd = new NpgsqlCommand(sql, con);
                    cmd.Parameters.AddWithValue("cid", companyId);
                    using var rdr = cmd.ExecuteReader();
                    while (rdr.Read())
                    {
                        ProductionList.Add(new SelectListItem
                        {
                            Value = rdr.GetGuid(0).ToString(),
                            Text = rdr.GetString(1)
                        });
                    }
                }
                else
                {
                    // Non-Admin: Load only their assigned production
                    var userProdId = GetProductionIdForUser();
                    if (userProdId.HasValue)
                    {
                        var sql = "SELECT productionid, productionname FROM tblproduction WHERE productionid = @pid";
                        using var cmd = new NpgsqlCommand(sql, con);
                        cmd.Parameters.AddWithValue("pid", userProdId.Value);
                        using var rdr = cmd.ExecuteReader();
                        if (rdr.Read())
                        {
                            ProductionList.Add(new SelectListItem
                            {
                                Value = rdr.GetGuid(0).ToString(),
                                Text = rdr.GetString(1),
                                Selected = true
                            });
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading production list");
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

        private Guid? GetProductionIdForUser()
        {
            try
            {
                var tenantId = _tenantAccessor.Current?.Id;
                if (tenantId == null) return null;

                using var con = new NpgsqlConnection(_conn);
                con.Open();
                var sql = @"SELECT productionid FROM tblbranchmaster WHERE ""TenantId"" = @tid";
                using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@tid", tenantId);
                var res = cmd.ExecuteScalar();
                if (res != null && res != DBNull.Value)
                {
                    return (Guid)res;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching user production id");
            }
            return null;
        }

        // --- ONLY ONE HANDLER ALLOWED ---
        // This fetches ALL items. The filtering happens in the Browser (JavaScript).
        public async Task<JsonResult> OnGetGenerateReportAsync(Guid? productionId, int? categoryId)
        {
            var role = User.FindFirst(ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin";

            var companyId = GetCompanyId();
            var rows = new List<object>();

            if (companyId == Guid.Empty) return new JsonResult(rows);

            _logger.LogInformation("Generating Production Stock Report (All Items).");

            string selectedProdName = "All Production Units";
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                if (productionId.HasValue && productionId != Guid.Empty)
                {
                    using (var cmdName = new NpgsqlCommand("SELECT productionname FROM tblproduction WHERE productionid = @Pid", con))
                    {
                        cmdName.Parameters.AddWithValue("@Pid", productionId.Value);
                        var pRes = await cmdName.ExecuteScalarAsync();
                        if (pRes != null) selectedProdName = pRes.ToString();
                    }
                }

                // Query joins tblproductionqty, tblitems, and tblcategory
                // Adjusted to filter by productionid
                var sql = @"
                    SELECT 
                        c.category,
                        i.itemname,
                        MAX(p.prod_qty) as prod_qty,
                        COALESCE(MAX(u.""UomName""), MAX(i.uom), 'Nos') as unit,
                        (MAX(p.prod_qty) * MAX(COALESCE(i.mrpprice, 0))) as value
                    FROM public.tblproductionqty p
                    JOIN public.tblitems i ON p.itemid = i.itemid
                    JOIN public.tblcategory c ON i.categoryid = c.categoryid
                    LEFT JOIN public.tbluom u ON (CASE WHEN i.uom ~ '^[0-9]+$' THEN CAST(i.uom AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = i.""CompanyId""
                    WHERE i.""CompanyId"" = @CompanyId AND p.prod_qty > 0";

                if (categoryId.HasValue && categoryId.Value > 0)
                {
                    sql += " AND i.categoryid = @CategoryId";
                }

                if (IsAdmin)
                {
                    // Admin: Filter if parameter provided
                    if (productionId.HasValue && productionId != Guid.Empty)
                    {
                        sql += " AND p.productionid = @ProdId";
                    }
                }
                else
                {
                    // Non-Admin: Enforce User's ProductionId
                    var userProdId = GetProductionIdForUser();
                    if (userProdId.HasValue)
                    {
                        sql += " AND p.productionid = @ProdId";
                        // Override the parameter to ensure security
                        productionId = userProdId.Value;
                    }
                    else
                    {
                        // If user has no specific production linked, maybe show nothing or all?
                        // Safe default: Show nothing to prevent data leak, or allow all?
                        // Usually non-admin users belong to a branch/production. 
                        // If strictly restricted:
                         sql += " AND 1=0"; // Show nothing
                    }
                }

                sql += " GROUP BY c.category, i.itemname ORDER BY c.category, i.itemname"; 
                // Group by added just in case multiple entries match (though itemId+productionId should be unique)

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                if (productionId.HasValue)
                {
                    cmd.Parameters.AddWithValue("@ProdId", productionId.Value);
                }
                if (categoryId.HasValue && categoryId.Value > 0)
                {
                    cmd.Parameters.AddWithValue("@CategoryId", categoryId.Value);
                }


                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    rows.Add(new
                    {
                        category = reader.IsDBNull(0) ? "" : reader.GetString(0),
                        itemName = reader.IsDBNull(1) ? "" : reader.GetString(1),
                        quantity = reader.IsDBNull(2) ? 0 : reader.GetDecimal(2),
                        unit = reader.IsDBNull(3) ? "Nos" : reader.GetString(3),
                        value = reader.IsDBNull(4) ? 0 : reader.GetDecimal(4)
                    });
                }
                _logger.LogInformation("Found {Count} rows for production stock report.", rows.Count);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating production stock report.");
            }

            return new JsonResult(new { 
                success = true, 
                rows = rows,
                storeInfo = $"Production : {selectedProdName} - Production Stock Report (Generated: {DateTime.Now:dd/MMM/yyyy HH:mm:ss})"
            });
        }
    }
}