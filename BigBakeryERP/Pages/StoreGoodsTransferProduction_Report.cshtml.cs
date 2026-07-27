using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using System.Security.Claims;

namespace BigBakeryERP.Pages
{
    public class StoreGoodsTransferProduction_ReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<StoreGoodsTransferProduction_ReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public List<SelectListItem> CategoryList { get; set; } = new();
        public List<SelectListItem> StoreList { get; set; } = new();
        public List<SelectListItem> ProductionList { get; set; } = new();
        public bool IsAdmin { get; set; }

        public StoreGoodsTransferProduction_ReportModel(IConfiguration configuration, ILogger<StoreGoodsTransferProduction_ReportModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out var companyId))
            {
                return companyId;
            }
            return Guid.Empty;
        }

        private Guid? GetStoreIdForUser()
        {
             // For non-admin, StoreId is derived from TenantId (Branch) -> tblbranchmaster.StoreId
             var tenantIdClaim = User.FindFirst("TenantId");
             if (tenantIdClaim != null && Guid.TryParse(tenantIdClaim.Value, out Guid tid))
             {
                 try {
                     using var con = new NpgsqlConnection(_conn);
                     con.Open();
                     var sql = @"SELECT storeid FROM tblbranchmaster WHERE ""TenantId"" = @tid";
                     using var cmd = new NpgsqlCommand(sql, con);
                     cmd.Parameters.AddWithValue("@tid", tid);
                     var res = cmd.ExecuteScalar();
                     if (res != null && res != DBNull.Value && Guid.TryParse(res.ToString(), out Guid sid))
                     {
                         return sid;
                     }
                 } catch (Exception ex) { _logger.LogError(ex, "Error fetching user store id"); }
             }
             return null;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/StoreGoodsTransferProduction_Report"))
            {
                return Forbid();
            }

            var role = User.FindFirst(ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin";

            await LoadCategoriesAsync();
            await LoadStoreListAsync();
            await LoadProductionListAsync();

            return Page();
        }

        private async Task LoadCategoriesAsync()
        {
            CategoryList = new List<SelectListItem> { new SelectListItem { Value = "0", Text = "All" } };
            var companyId = GetCompanyId();

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                
                const string sql = @"SELECT ""IngCatID"", ""IngreCategory"" FROM public.tblingridentscategory WHERE ""CompanyId"" = @CompanyId ORDER BY ""IngreCategory"";";
                
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    CategoryList.Add(new SelectListItem
                    {
                        Value = reader["IngCatID"].ToString(),
                        Text = reader["IngreCategory"].ToString()
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading categories.");
            }
        }

        private async Task LoadStoreListAsync()
        {
            StoreList = new List<SelectListItem>();
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

             if (IsAdmin)
            {
                StoreList.Add(new SelectListItem { Value = "", Text = "All Stores" });
                try 
                {
                    await using var con = new NpgsqlConnection(_conn);
                    await con.OpenAsync();
                    var sql = @"SELECT storeid, storename FROM tblstore WHERE companyid = @cid ORDER BY storename";
                    await using var cmd = new NpgsqlCommand(sql, con);
                    cmd.Parameters.AddWithValue("cid", companyId);
                    await using var rdr = await cmd.ExecuteReaderAsync();
                    while (await rdr.ReadAsync())
                    {
                        StoreList.Add(new SelectListItem
                        {
                            Value = rdr.GetGuid(0).ToString(),
                            Text = rdr.GetString(1)
                        });
                    }
                }
                catch (Exception ex) { _logger.LogError(ex, "Error loading stores"); }
            }
            else
            {
                 // Non-admin: Load only their store
                 var userStoreId = GetStoreIdForUser();
                 if (userStoreId.HasValue)
                 {
                     try
                     {
                         await using var con = new NpgsqlConnection(_conn);
                         await con.OpenAsync();
                         var sql = @"SELECT storeid, storename FROM tblstore WHERE storeid = @sid";
                         await using var cmd = new NpgsqlCommand(sql, con);
                         cmd.Parameters.AddWithValue("sid", userStoreId.Value);
                         await using var rdr = await cmd.ExecuteReaderAsync();
                         if (await rdr.ReadAsync())
                         {
                             StoreList.Add(new SelectListItem
                             {
                                 Value = rdr.GetGuid(0).ToString(),
                                 Text = rdr.GetString(1),
                                 Selected = true
                             });
                         }
                     }
                     catch (Exception ex) { _logger.LogError(ex, "Error loading user store"); }
                 }
            }
        }

        private async Task LoadProductionListAsync()
        {
            ProductionList = new List<SelectListItem> { new SelectListItem { Value = "", Text = "All" } };
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                // Fetch from tblproduction
                const string sql = @"SELECT productionid, productionname FROM public.tblproduction WHERE companyid = @CompanyId ORDER BY productionname";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    ProductionList.Add(new SelectListItem
                    {
                        Value = reader.GetGuid(0).ToString(),
                        Text = reader.GetString(1)
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading productions"); }
        }

        public async Task<JsonResult> OnPostGenerateReportAsync(
            [FromForm] int categoryId,
            [FromForm] Guid? storeId,
            [FromForm] Guid? productionId,
            [FromForm] DateTime fromDate,
            [FromForm] DateTime toDate)
        {
            if (!await _permissionService.CanViewAsync(User, "/StoreGoodsTransferProduction_Report"))
            {
                return new JsonResult(new { success = false, message = "Access denied." });
            }

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                return new JsonResult(new { success = false, message = "Session timeout. Please log in again." });
            }

            var role = User.FindFirst(ClaimTypes.Role)?.Value;
            bool isAdmin = role == "Admin";

            if (!isAdmin)
            {
                var userStoreId = GetStoreIdForUser();
                storeId = userStoreId; // Enforce
            }

            var reportRows = new List<dynamic>();
            var sqlBuilder = new StringBuilder();

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            string selectedStoreName = "All Stores";
            if (storeId.HasValue)
            {
                using (var cmdName = new NpgsqlCommand("SELECT storename FROM tblstore WHERE storeid = @Sid", con))
                {
                    cmdName.Parameters.AddWithValue("@Sid", storeId.Value);
                    var sRes = await cmdName.ExecuteScalarAsync();
                    if (sRes != null) selectedStoreName = sRes.ToString();
                }
            }
            string storeInfo = $"Store : {selectedStoreName} - Store to Production Transfer Report from {fromDate:dd/MM/yyyy} to {toDate:dd/MM/yyyy} (Generated: {DateTime.Now:dd/MMM/yyyy HH:mm:ss})";
            
            // Query for Store to Production transfers
            sqlBuilder.Append(@"
                SELECT 
                    h.transfer_id,
                    h.dc_date AS transfer_date,
                    h.production_name AS transferred_to,
                    c.""IngreCategory"" AS category,
                    i.""IngredientName"" AS item_name,
                    t.transfer_qty,
                    COALESCE(u.""UomName"", i.""Units"", 'Nos') AS unit
                FROM public.tbltransstoreproductiontransfer t
                JOIN public.tblstoreproductiontransfer h ON t.transfer_id = h.transfer_id AND t.""CompanyId"" = h.""CompanyId""
                JOIN public.tblingridents i ON t.itemid = i.""IngridID""
                JOIN public.tblingridentscategory c ON t.categoryid = c.""IngCatID""
                LEFT JOIN public.tbluom u ON (CASE WHEN i.""Units"" ~ '^[0-9]+$' THEN CAST(i.""Units"" AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = i.""CompanyId""
                WHERE t.""CompanyId"" = @CompanyId
                  AND CAST(h.dc_date AS TIMESTAMP) >= @FromDate 
                  AND CAST(h.dc_date AS TIMESTAMP) <= @ToDate
            ");

            if (categoryId > 0)
            {
                sqlBuilder.Append(@" AND t.categoryid = @CategoryId");
            }

            if (storeId.HasValue)
            {
                 // Assuming tblstoreproductiontransfer has storeid column based on previous patterns
                 // Checking StoreGoodsTransfer_Report: h.storeid.
                 sqlBuilder.Append(@" AND h.storeid = @StoreId");
            }

            if (productionId.HasValue && productionId.Value != Guid.Empty)
            {
                sqlBuilder.Append(@" AND h.productionid = @ProductionId");
            }

            sqlBuilder.Append(@" ORDER BY h.dc_date DESC, i.""IngredientName""");

            await using var cmd = new NpgsqlCommand(sqlBuilder.ToString(), con);
            cmd.Parameters.AddWithValue("@CompanyId", companyId);
            cmd.Parameters.AddWithValue("@FromDate", fromDate.Date);
            cmd.Parameters.AddWithValue("@ToDate", toDate.Date.AddDays(1).AddSeconds(-1));
            
            if (categoryId > 0)
            {
                cmd.Parameters.AddWithValue("@CategoryId", categoryId);
            }

            if (storeId.HasValue)
            {
                cmd.Parameters.AddWithValue("@StoreId", storeId.Value);
            }

            if (productionId.HasValue)
            {
                cmd.Parameters.AddWithValue("@ProductionId", productionId.Value);
            }

            try
            {
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    reportRows.Add(new
                    {
                        transferId = reader["transfer_id"].ToString(),
                        transferDate = Convert.ToDateTime(reader["transfer_date"]).ToString("dd/MMM/yyyy hh:mm:ss tt"),
                        transferredTo = reader["transferred_to"].ToString(),
                        category = reader["category"].ToString(),
                        itemName = reader["item_name"].ToString(),
                        transferQty = Convert.ToDecimal(reader["transfer_qty"]).ToString("0.00"),
                        unit = reader["unit"].ToString()
                    });
                }

                return new JsonResult(new { success = true, rows = reportRows, storeInfo = storeInfo });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating Store to Production Transfer Report.");
                return new JsonResult(new { success = false, message = "An error occurred while loading data." });
            }
        }
    }
}
