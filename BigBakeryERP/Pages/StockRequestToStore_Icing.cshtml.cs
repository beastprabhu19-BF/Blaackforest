using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace BigBakeryERP.Pages
{
    public class IcingStockRequestItem
    {
        public int ItemId { get; set; }
        public int CategoryId { get; set; }
        public string Category { get; set; } = string.Empty;
        public string Item { get; set; } = string.Empty;
        public string Unit { get; set; } = string.Empty;
        public int DelayDays { get; set; }
        public decimal Qty { get; set; }
        public decimal AvailableQty { get; set; }
        public decimal BranchStock { get; set; }
    }

    public class IcingStockRequestRow
    {
        public string RequestNo { get; set; } = string.Empty;
        public DateTime RequestDate { get; set; }
        public decimal TotalQty { get; set; }
        public string Status { get; set; } = string.Empty;
        public string RequestBy { get; set; } = string.Empty;
        public string ProdBranch { get; set; } = string.Empty;
        public string Department { get; set; } = string.Empty;
        public string CreatedBy { get; set; } = string.Empty;
    }

    public class StockRequestToStoreIcingModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<StockRequestToStoreIcingModel> _logger;
        private readonly IPermissionService _permissionService;

        public StockRequestToStoreIcingModel(IConfiguration configuration, ILogger<StockRequestToStoreIcingModel> logger, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _permissionService = permissionService;
        }

        public string ReqNo { get; set; } = string.Empty;
        public List<SelectListItem> Categories { get; set; } = new();
        public List<SelectListItem> Departments { get; set; } = new();
        public List<IcingStockRequestItem> Items { get; set; } = new();
        public List<IcingStockRequestRow> RecentRequests { get; set; } = new();

        [BindProperty(SupportsGet = true)]
        public DateTime? FilterFromDate { get; set; }
        [BindProperty(SupportsGet = true)]
        public DateTime? FilterToDate { get; set; }
        [BindProperty(SupportsGet = true)]
        public string? FilterStatus { get; set; }
        [BindProperty(SupportsGet = true)]
        public string? FilterReqNo { get; set; }

        public bool CanAdd { get; set; }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/StockRequestToStore_Icing"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/StockRequestToStore_Icing");

            // Set default filter dates if not provided
            if (FilterFromDate == null) FilterFromDate = DateTime.Now;
            if (FilterToDate == null) FilterToDate = DateTime.Now;

            await LoadInitialDataAsync();
            return Page();
        }

        private Guid GetTenantId()
        {
            var tenantIdClaim = User.FindFirst("TenantId");
            if (tenantIdClaim != null && Guid.TryParse(tenantIdClaim.Value, out Guid tenantId))
            {
                return tenantId;
            }
            return Guid.Empty;
        }

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
            {
                return companyId;
            }
            return Guid.Empty;
        }

        private async Task LoadInitialDataAsync()
        {
            var tenantId = GetTenantId();
            var companyId = GetCompanyId();

            if (tenantId == Guid.Empty || companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // 1. Next Req No
                ReqNo = await GetNextRequestNoAsync(con, companyId, tenantId);

                // 2. Categories
                const string catSql = @"SELECT ""IngCatID"", ""IngreCategory"" FROM public.tblingridentscategory WHERE ""CompanyId"" = @cid ORDER BY ""IngreCategory""";
                await using (var cmd = new NpgsqlCommand(catSql, con))
                {
                    cmd.Parameters.AddWithValue("@cid", companyId);
                    await using var reader = await cmd.ExecuteReaderAsync();
                    Categories.Add(new SelectListItem { Value = "0", Text = "All" });
                    while (await reader.ReadAsync())
                    {
                        Categories.Add(new SelectListItem { Value = reader[0].ToString(), Text = reader[1].ToString() });
                    }
                }

                // 3. Departments
                const string deptSql = @"SELECT ""DepartmentName"" FROM public.tbldepartment WHERE ""CompanyId"" = @cid AND ""IsActive"" = true ORDER BY ""DepartmentName""";
                await using (var cmd = new NpgsqlCommand(deptSql, con))
                {
                    cmd.Parameters.AddWithValue("@cid", companyId);
                    await using var reader = await cmd.ExecuteReaderAsync();
                    Departments.Add(new SelectListItem { Value = "", Text = "-- Select Department --" });
                    while (await reader.ReadAsync())
                    {
                        Departments.Add(new SelectListItem { Value = reader[0].ToString(), Text = reader[0].ToString() });
                    }
                }

                // 4. Load Recent Requests
                await LoadRecentRequestsAsync(con, companyId, tenantId);

                // 5. Load Items
                await LoadItemsInternalAsync(con, companyId, tenantId, 0);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading initial data for Icing stock request");
            }
        }

        private async Task<string> GetNextRequestNoAsync(NpgsqlConnection con, Guid companyId, Guid tenantId)
        {
            const string sql = @"SELECT COALESCE(MAX(CAST(""RequestNo"" AS INTEGER)), 0) + 1 FROM public.tblingstorestockrequest WHERE ""TenantId"" = @tid AND ""CompanyId"" = @cid";
            await using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@tid", tenantId);
            cmd.Parameters.AddWithValue("@cid", companyId);
            var result = await cmd.ExecuteScalarAsync();
            return result?.ToString() ?? "1";
        }

        private async Task LoadRecentRequestsAsync(NpgsqlConnection con, Guid companyId, Guid tenantId)
        {
            var sqlBuilder = new StringBuilder(@"
                SELECT ""RequestNo"", ""RequestDate"", ""TotalQty"", ""Status"", ""RequestBy"", ""Branch"" as ProdBranch, ""Department"", ""CreatedBy""
                FROM public.tblingstorestockrequest
                WHERE ""CompanyId"" = @CompanyId AND ""TenantId"" = @TenantId");

            if (FilterFromDate.HasValue) sqlBuilder.Append(@" AND ""RequestDate"" >= @FromDate");
            if (FilterToDate.HasValue) sqlBuilder.Append(@" AND ""RequestDate"" <= @ToDate");
            if (!string.IsNullOrEmpty(FilterStatus)) sqlBuilder.Append(@" AND ""Status"" = @Status");
            if (!string.IsNullOrEmpty(FilterReqNo)) sqlBuilder.Append(@" AND ""RequestNo"" ILIKE @ReqNo");

            sqlBuilder.Append(@" ORDER BY ""RequestDate"" DESC, ""RequestNo"" DESC LIMIT 100;");

            await using var cmd = new NpgsqlCommand(sqlBuilder.ToString(), con);
            cmd.Parameters.AddWithValue("@CompanyId", companyId);
            cmd.Parameters.AddWithValue("@TenantId", tenantId);

            if (FilterFromDate.HasValue) cmd.Parameters.AddWithValue("@FromDate", FilterFromDate.Value.Date);
            if (FilterToDate.HasValue) cmd.Parameters.AddWithValue("@ToDate", FilterToDate.Value.Date.AddDays(1).AddSeconds(-1));
            if (!string.IsNullOrEmpty(FilterStatus)) cmd.Parameters.AddWithValue("@Status", FilterStatus);
            if (!string.IsNullOrEmpty(FilterReqNo)) cmd.Parameters.AddWithValue("@ReqNo", $"%{FilterReqNo}%");

            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                RecentRequests.Add(new IcingStockRequestRow
                {
                    RequestNo = reader.GetString(0),
                    RequestDate = reader.GetDateTime(1),
                    TotalQty = reader.GetDecimal(2),
                    Status = reader.IsDBNull(3) ? "" : reader.GetString(3),
                    RequestBy = reader.IsDBNull(4) ? "" : reader.GetString(4),
                    ProdBranch = reader.IsDBNull(5) ? "" : reader.GetString(5),
                    Department = reader.IsDBNull(6) ? "" : reader.GetString(6),
                    CreatedBy = reader.IsDBNull(7) ? "" : reader.GetString(7)
                });
            }
        }

        private async Task LoadItemsInternalAsync(NpgsqlConnection con, Guid companyId, Guid tenantId, int categoryId)
        {
            Guid? storeId = null;
            const string storeSql = @"SELECT storeid FROM tblbranchmaster WHERE ""TenantId"" = @TenantId";
            await using (var sCmd = new NpgsqlCommand(storeSql, con))
            {
                sCmd.Parameters.AddWithValue("@TenantId", tenantId);
                var sRes = await sCmd.ExecuteScalarAsync();
                if (sRes != null && sRes != DBNull.Value) storeId = (Guid)sRes;
            }

            var sb = new StringBuilder();
            sb.AppendLine(@"SELECT 
                    COALESCE(c.""IngreCategory"", 'Uncategorized') AS category,
                    ing.""IngredientName"",
                    ing.""IngridID"",
                    COALESCE(ing.""IngCatID"", 0) AS categoryid,
                    COALESCE(u.""UomName"", ing.""Units"", 'Nos') AS Unit,
                    COALESCE(s.store_qty, 0) AS AvailableQty,
                    0 AS BranchStock,
                    0 AS DelayDays
                FROM public.tblingridents ing
                LEFT JOIN public.tblingridentscategory c ON ing.""IngCatID"" = c.""IngCatID""
                LEFT JOIN public.tbluom u ON (CASE WHEN ing.""Units"" ~ '^[0-9]+$' THEN CAST(ing.""Units"" AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = ing.""CompanyId""
                LEFT JOIN public.tblstoreqty s ON ing.""IngridID"" = s.itemid 
                    AND (s.storeid = @StoreId OR (@StoreId IS NULL AND s.storeid IS NULL))
                WHERE ing.""CompanyId"" = @CompanyId
                  AND ing.""IsAllow"" = 'Y'
            ");

            if (categoryId > 0)
            {
                sb.AppendLine(" AND ing.\"IngCatID\" = @CategoryId");
            }

            sb.AppendLine(" ORDER BY c.\"IngreCategory\", ing.\"IngredientName\";");

            await using var cmd = new NpgsqlCommand(sb.ToString(), con);
            cmd.Parameters.AddWithValue("@CompanyId", companyId);
            cmd.Parameters.AddWithValue("@StoreId", (object?)storeId ?? DBNull.Value);
            if (categoryId > 0) cmd.Parameters.AddWithValue("@CategoryId", categoryId);

            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                Items.Add(new IcingStockRequestItem
                {
                    CategoryId = reader.GetInt32(reader.GetOrdinal("categoryid")),
                    ItemId = reader.GetInt32(reader.GetOrdinal("IngridID")),
                    Category = reader.GetString(reader.GetOrdinal("category")),
                    Item = reader.GetString(reader.GetOrdinal("IngredientName")),
                    AvailableQty = reader.GetDecimal(reader.GetOrdinal("AvailableQty")),
                    BranchStock = reader.GetDecimal(reader.GetOrdinal("BranchStock")),
                    Unit = reader.GetString(reader.GetOrdinal("Unit")),
                    DelayDays = reader.GetInt32(reader.GetOrdinal("DelayDays"))
                });
            }
        }

        public async Task<JsonResult> OnGetItemsAsync(int categoryId)
        {
            var companyId = GetCompanyId();
            var tenantId = GetTenantId();
            Items.Clear();

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                await LoadItemsInternalAsync(con, companyId, tenantId, categoryId);
                return new JsonResult(Items);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching items for category {CategoryId}", categoryId);
                return new JsonResult(new { error = ex.Message });
            }
        }

        public async Task<JsonResult> OnGetRequestDetailsAsync(string requestNo)
        {
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT t.""RequestId"" as RequestNo, i.""IngredientName"", c.""IngreCategory"", t.""Order_Qty"" as Quantity, t.""Units""
                    FROM public.tbltransingstorestockrequest t
                    JOIN public.tblingridents i ON t.""ItemId"" = i.""IngridID""
                    JOIN public.tblingridentscategory c ON t.""CategoryId"" = c.""IngCatID""
                    WHERE t.""RequestId"" = @RequestId AND t.""TenantId"" = @TenantId
                    ORDER BY c.""IngreCategory"", i.""IngredientName"";";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@RequestId", requestNo);
                cmd.Parameters.AddWithValue("@TenantId", GetTenantId());

                var details = new List<object>();
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    details.Add(new
                    {
                        reqNo = reader.GetString(0),
                        itemName = reader.GetString(1),
                        category = reader.GetString(2),
                        qty = reader.GetDecimal(3),
                        unit = reader.GetString(4)
                    });
                }
                return new JsonResult(details);
            }
            catch (Exception ex)
            {
                return new JsonResult(new { error = ex.Message });
            }
        }

        public async Task<JsonResult> OnPostSubmitRequestAsync([FromForm] ProductionRequestData data)
        {
            if (data == null || data.RequestItems == null || !data.RequestItems.Any())
            {
                return new JsonResult(new { success = false, message = "No items to request." });
            }

            var companyId = GetCompanyId();
            var tenantId = GetTenantId();

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            await using var trans = await con.BeginTransactionAsync();

            try
            {
                var reqNo = await GetNextRequestNoAsync(con, companyId, tenantId);
                var totalQty = data.RequestItems.Sum(x => x.Qty);

                string branchCode = "Unknown";
                string prodBranchName = "Icing"; 
                Guid? storeId = null;
                Guid? icingId = null;

                const string branchSql = @"
                    SELECT b.""BranchCode"", b.storeid, i.icingname, b.icingid
                    FROM public.tblbranchmaster b
                    LEFT JOIN public.tblicing i ON b.icingid = i.icingid
                    WHERE b.""TenantId"" = @TenantId";
                
                await using (var cmdB = new NpgsqlCommand(branchSql, con, trans))
                {
                    cmdB.Parameters.AddWithValue("@TenantId", tenantId);
                    await using var reader = await cmdB.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        branchCode = reader.GetString(0);
                        if (!reader.IsDBNull(1)) storeId = reader.GetGuid(1);
                        if (!reader.IsDBNull(2)) prodBranchName = reader.GetString(2);
                        if (!reader.IsDBNull(3)) icingId = reader.GetGuid(3);
                    }
                }

                const string headerSql = @"
                    INSERT INTO public.tblingstorestockrequest (""RequestNo"", ""RequestDate"", ""TotalQty"", ""Status"", ""RequestBy"", ""Branch"", ""Department"", ""CompanyId"", ""TenantId"", ""IsCancel"", ""IsAccepted"", ""EntryTime"", ""RequestEntryTime"", ""StoreId"", ""CreatedBy"", ""IcingId"")
                    VALUES (@ReqNo, @ReqDate, @TotalQty, 'request sent', @ReqBy, @ProdBranch, @Dept, @CompanyId, @TenantId, 0, 0, NOW(), @RequestEntryTime, @StoreId, @CreatedBy, @IcingId)";
                
                await using (var cmdH = new NpgsqlCommand(headerSql, con, trans))
                {
                    cmdH.Parameters.AddWithValue("@ReqNo", reqNo);
                    cmdH.Parameters.AddWithValue("@ReqDate", data.ReqDate);
                    cmdH.Parameters.AddWithValue("@TotalQty", totalQty);
                    cmdH.Parameters.AddWithValue("@ReqBy", data.OrderBy ?? "");
                    cmdH.Parameters.AddWithValue("@ProdBranch", prodBranchName);
                    cmdH.Parameters.AddWithValue("@Dept", data.SelectedDepartment ?? "");
                    cmdH.Parameters.AddWithValue("@CompanyId", companyId);
                    cmdH.Parameters.AddWithValue("@TenantId", tenantId);
                    cmdH.Parameters.AddWithValue("@RequestEntryTime", DateTime.Now.ToString("hh:mm tt"));
                    cmdH.Parameters.AddWithValue("@Branch", branchCode);
                    cmdH.Parameters.AddWithValue("@StoreId", (object?)storeId ?? DBNull.Value);
                    cmdH.Parameters.AddWithValue("@CreatedBy", User.Identity?.Name ?? "System");
                    cmdH.Parameters.AddWithValue("@IcingId", (object?)icingId ?? DBNull.Value);
                    await cmdH.ExecuteNonQueryAsync();
                }

                const string transSql = @"
                    INSERT INTO public.tbltransingstorestockrequest (""RequestId"", ""CategoryId"", ""ItemId"", ""Order_Qty"", ""Received_Qty"", ""OrderDate"", ""Status"", ""CompanyId"", ""TenantId"", ""IsTransfer"", ""DelayDate"", ""Units"")
                    VALUES (@ReqNo, @CatId, @ItemId, @Qty, 0, @ReqDate, 'request sent', @CompanyId, @TenantId, 0, @DelayDate, @Units)";

                foreach (var item in data.RequestItems)
                {
                    await using var cmdT = new NpgsqlCommand(transSql, con, trans);
                    cmdT.Parameters.AddWithValue("@ReqNo", reqNo);
                    cmdT.Parameters.AddWithValue("@CatId", item.CategoryId);
                    cmdT.Parameters.AddWithValue("@ItemId", item.ItemId);
                    cmdT.Parameters.AddWithValue("@Qty", item.Qty);
                    cmdT.Parameters.AddWithValue("@ReqDate", data.ReqDate);
                    cmdT.Parameters.AddWithValue("@CompanyId", companyId);
                    cmdT.Parameters.AddWithValue("@TenantId", tenantId);
                    cmdT.Parameters.AddWithValue("@DelayDate", data.ReqDate);
                    cmdT.Parameters.AddWithValue("@Units", item.Unit ?? "");
                    await cmdT.ExecuteNonQueryAsync();
                }

                await trans.CommitAsync();
                return new JsonResult(new { success = true, message = "Request sent successfully! Req No: " + reqNo });
            }
            catch (Exception ex)
            {
                await trans.RollbackAsync();
                _logger.LogError(ex, "Error submitting Icing stock request");
                return new JsonResult(new { success = false, message = "Error: " + ex.Message });
            }
        }
    }

    public class ProductionRequestItemInput
    {
        public int ItemId { get; set; }
        public int CategoryId { get; set; }
        public decimal Qty { get; set; }
        public string? Unit { get; set; }
    }

    public class ProductionRequestData
    {
        public string? ReqNo { get; set; }
        public DateTime ReqDate { get; set; }
        public string? SelectedDepartment { get; set; }
        public string? OrderBy { get; set; }
        public List<ProductionRequestItemInput> RequestItems { get; set; } = new();
    }
}
