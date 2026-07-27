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
    public class StoreGoodsTransfer_ReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<StoreGoodsTransfer_ReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public List<SelectListItem> CategoryList { get; set; } = new();
        public List<SelectListItem> StoreList { get; set; } = new();
        public List<SelectListItem> BranchList { get; set; } = new();
        public bool IsAdmin { get; set; }

        public StoreGoodsTransfer_ReportModel(IConfiguration configuration, ILogger<StoreGoodsTransfer_ReportModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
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
             // For non-admin, usually StoreId is derived from TenantId (Branch) -> tblbranchmaster.StoreId
             // Or if this is a Store User, maybe logic differs?
             // Re-using logic from StoreStockDetailed_Report:
             // SELECT StoreId FROM tblbranchmaster WHERE TenantId = @tid
             var tenantIdClaim = User.FindFirst("TenantId");
             if (tenantIdClaim != null && Guid.TryParse(tenantIdClaim.Value, out Guid tid))
             {
                 try {
                     using var con = new NpgsqlConnection(_conn);
                     con.Open();
                     // Hint from previous task: tblbranchmaster column is "storeid" (lowercase) or "StoreId"?
                     // Step 729 check: SELECT storeid FROM tblbranchmaster ...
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
            if (!await _permissionService.CanViewAsync(User, "/StoreGoodsTransfer_Report"))
            {
                return Forbid();
            }

            var role = User.FindFirst(ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin";

            await LoadCategoriesAsync();
            await LoadStoreListAsync();
            await LoadBranchListAsync();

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
                
                // Using tblingridentscategory as this is for Store items (Ingredients)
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
                    // Using tblstore (storeid, storename)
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

        private async Task LoadBranchListAsync()
        {
            BranchList = new List<SelectListItem> { new SelectListItem { Value = "", Text = "All" } };
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT ""BranchName"" FROM public.tblbranchmaster WHERE ""CompanyId"" = @CompanyId ORDER BY ""BranchName""";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var bname = reader.GetString(0);
                    BranchList.Add(new SelectListItem { Value = bname, Text = bname });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading branches"); }
        }

        public async Task<JsonResult> OnPostGenerateReportAsync(
            [FromForm] int categoryId,
            [FromForm] Guid? storeId,
            [FromForm] string branchName,
            [FromForm] DateTime fromDate,
            [FromForm] DateTime toDate)
        {
            if (!await _permissionService.CanViewAsync(User, "/StoreGoodsTransfer_Report"))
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
            string storeInfo = $"Store : {selectedStoreName} - Goods Transfer Details Report from {fromDate:dd/MM/yyyy} to {toDate:dd/MM/yyyy} (Generated: {DateTime.Now:dd/MMM/yyyy HH:mm:ss})";
            
            // Query matching the user's columns:
            // DC No, DC_Date, Transferd To, Branch Req.No, Category, Item Name, Requested Qty, Transfer Qty, Damage Qty, Missing Qty, Total
            // Note: "Total" column in image seems empty or implied sum, will leave blank or calculate if needed. 
            // Often Total is sum, but here different units? Maybe line total? Image shows empty.

            sqlBuilder.Append(@"
                SELECT 
                    h.dc_no,
                    h.dc_date,
                    h.branch AS transferred_to,
                    h.requestno AS branch_req_no,
                    c.""IngreCategory"" AS category,
                    i.""IngredientName"" AS item_name,
                    t.order_qty AS requested_qty,
                    t.received_qty AS transfer_qty,
                    COALESCE(CAST(r.damage_qty AS NUMERIC), 0) AS damage_qty,
                    COALESCE(CAST(r.missing_qty AS NUMERIC), 0) AS missing_qty,
                    (COALESCE(t.received_qty, 0) + COALESCE(CAST(r.damage_qty AS NUMERIC), 0) + COALESCE(CAST(r.missing_qty AS NUMERIC), 0)) AS total_qty
                FROM public.tbltransstockgoodstransfer t
                JOIN public.tblstockgoodstransfer h ON t.dc_no = h.dc_no AND t.""CompanyId"" = h.""CompanyId""
                JOIN public.tblingridents i ON t.itemid = i.""IngridID""
                JOIN public.tblingridentscategory c ON t.categoryid = c.""IngCatID""
                LEFT JOIN public.tbltransstockgoodreceived r ON t.dc_no = r.dc_no AND t.itemid = r.itemid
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
                sqlBuilder.Append(@" AND h.storeid = @StoreId");
            }

            if (!string.IsNullOrEmpty(branchName))
            {
                sqlBuilder.Append(@" AND h.branch = @BranchName");
            }

            sqlBuilder.Append(@" ORDER BY h.dc_date DESC, h.dc_no, i.""IngredientName""");

            await using var cmd = new NpgsqlCommand(sqlBuilder.ToString(), con);
            cmd.Parameters.AddWithValue("@CompanyId", companyId);
            cmd.Parameters.AddWithValue("@FromDate", fromDate.Date); // Start of day
            cmd.Parameters.AddWithValue("@ToDate", toDate.Date.AddDays(1).AddSeconds(-1)); // End of day
            
            if (categoryId > 0)
            {
                cmd.Parameters.AddWithValue("@CategoryId", categoryId);
            }

            if (storeId.HasValue)
            {
                cmd.Parameters.AddWithValue("@StoreId", storeId.Value);
            }

            if (!string.IsNullOrEmpty(branchName))
            {
                cmd.Parameters.AddWithValue("@BranchName", branchName);
            }

            try
            {
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    reportRows.Add(new
                    {
                        dcNo = reader["dc_no"].ToString(),
                        dcDate = Convert.ToDateTime(reader["dc_date"]).ToString("dd/MMM/yyyy hh:mm:ss tt"),
                        transferredTo = reader["transferred_to"].ToString(),
                        branchReqNo = reader["branch_req_no"].ToString(),
                        category = reader["category"].ToString(),
                        itemName = reader["item_name"].ToString(),
                        requestedQty = Convert.ToDecimal(reader["requested_qty"]).ToString("0.00"),
                        transferQty = Convert.ToDecimal(reader["transfer_qty"]).ToString("0.00"),
                        damageQty = Convert.ToDecimal(reader["damage_qty"]).ToString("0.00"),
                        missingQty = Convert.ToDecimal(reader["missing_qty"]).ToString("0.00"),
                        total = Convert.ToDecimal(reader["total_qty"]).ToString("0.00")
                    });
                }

                return new JsonResult(new { success = true, rows = reportRows, storeInfo = storeInfo });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating Store Goods Transfer Report.");
                return new JsonResult(new { success = false, message = "An error occurred while loading data." });
            }
        }
    }
}
