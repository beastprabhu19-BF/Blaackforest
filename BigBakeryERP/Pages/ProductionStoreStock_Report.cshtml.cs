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
using BigBakeryERP.Services;
using System.Security.Claims;

namespace BigBakeryERP.Pages
{
    public class ProductionStoreStockReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<ProductionStoreStockReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public ProductionStoreStockReportModel(IConfiguration configuration, ILogger<ProductionStoreStockReportModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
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

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/ProductionStoreStock_Report"))
            {
                return RedirectToPage("/AccessDenied");
            }

            var role = User.FindFirst(ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin";

            // Always load list for dropdown
            LoadProductionList();
            
            return Page();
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

        public async Task<JsonResult> OnGetGenerateReportAsync(Guid? productionId)
        {
            var role = User.FindFirst(ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin";

            var companyId = GetCompanyId();
            var rows = new List<object>();

            if (companyId == Guid.Empty) return new JsonResult(rows);

            _logger.LogInformation("Generating Production Store Stock Report.");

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

                // Query from tblproductionstoreqty and include Value calculation
                var sql = @"
                    SELECT 
                        c.""IngreCategory"" as category,
                        i.""IngredientName"" as itemname,
                        p.quantity as prod_qty,
                        (p.quantity * COALESCE(i.""LastPurRate"", 0)) as value
                    FROM public.tblproductionstoreqty p
                    JOIN public.tblingridents i ON p.itemid = i.""IngridID""
                    JOIN public.tblingridentscategory c ON i.""IngCatID"" = c.""IngCatID""
                    WHERE p.""CompanyId"" = @CompanyId";

                if (IsAdmin)
                {
                    if (productionId.HasValue && productionId != Guid.Empty)
                    {
                        sql += " AND p.productionid = @ProdId";
                    }
                }
                else
                {
                    var userProdId = GetProductionIdForUser();
                    if (userProdId.HasValue)
                    {
                        sql += " AND p.productionid = @ProdId";
                        productionId = userProdId.Value;
                    }
                    else
                    {
                        sql += " AND 1=0"; 
                    }
                }

                sql += @" ORDER BY c.""IngreCategory"", i.""IngredientName"""; 

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                if (productionId.HasValue)
                {
                    cmd.Parameters.AddWithValue("@ProdId", productionId.Value);
                }

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    rows.Add(new
                    {
                        category = reader.IsDBNull(0) ? "" : reader.GetString(0),
                        itemName = reader.IsDBNull(1) ? "" : reader.GetString(1),
                        quantity = reader.IsDBNull(2) ? 0 : reader.GetDecimal(2),
                        value = reader.IsDBNull(3) ? 0 : reader.GetDecimal(3)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating production store stock report.");
            }

            return new JsonResult(new { 
                success = true, 
                rows = rows,
                storeInfo = $"Production : {selectedProdName} - Production Store Stock Report (Generated: {DateTime.Now:dd/MMM/yyyy HH:mm:ss})"
            });
        }
    }
}
