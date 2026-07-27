using System;
using System.Text;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using System.Text.Json;
using BigBakeryERP.Services.ERP;
using System.ComponentModel.DataAnnotations;

namespace BigBakeryERP.Pages
{
    public class ProductionStoreStockRequestItem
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

    public class ProductionStockRequestRow
    {
        public string RequestNo { get; set; }
        public DateTime RequestDate { get; set; }
        public decimal TotalQty { get; set; }
        public string Status { get; set; }
        public string RequestBy { get; set; }
        public string ProdBranch { get; set; }
        public string Department { get; set; }
    }

    public class StoreStockRequestProductionModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<StoreStockRequestProductionModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public List<SelectListItem> Categories { get; set; } = new List<SelectListItem>();
        public List<SelectListItem> Departments { get; set; } = new List<SelectListItem>();
        public List<ProductionStoreStockRequestItem> Items { get; set; } = new List<ProductionStoreStockRequestItem>();

        [BindProperty] public string ReqNo { get; set; } = string.Empty;
        [BindProperty] public DateTime ReqDate { get; set; }
        [BindProperty] public string OrderBy { get; set; } = string.Empty;
        [BindProperty] public string SelectedDepartment { get; set; } = string.Empty;
        
        [BindProperty] public string ProductionType { get; set; } = "Production"; 
        
        public string AutoFillItemsJson { get; set; } = "[]";

        [BindProperty] public List<ProductionStoreStockRequestItem> RequestItems { get; set; } = new List<ProductionStoreStockRequestItem>();

        // History & Filters
        public List<ProductionStockRequestRow> RecentRequests { get; set; } = new();

        [BindProperty(SupportsGet = true)]
        [DataType(DataType.Date)]
        [DisplayFormat(DataFormatString = "{0:yyyy-MM-dd}", ApplyFormatInEditMode = true)]
        public DateTime? FilterFromDate { get; set; }

        [BindProperty(SupportsGet = true)]
        [DataType(DataType.Date)]
        [DisplayFormat(DataFormatString = "{0:yyyy-MM-dd}", ApplyFormatInEditMode = true)]
        public DateTime? FilterToDate { get; set; }

        [BindProperty(SupportsGet = true)]
        public string FilterStatus { get; set; }

        [BindProperty(SupportsGet = true)]
        public string FilterReqNo { get; set; }

        public bool CanAdd { get; set; }

        private readonly OcpPlanningService _ocpPlanningService;

        public StoreStockRequestProductionModel(IConfiguration configuration, ILogger<StoreStockRequestProductionModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService, OcpPlanningService ocpPlanningService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
            _ocpPlanningService = ocpPlanningService;
        }

        private Guid GetCompanyId() => _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
        private Guid GetTenantId() => _tenantAccessor.Current?.Id ?? Guid.Empty;

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/StoreStockRequest_Production"))
            {
                return RedirectToPage("/AccessDenied");
            }
            
            CanAdd = await _permissionService.CanAddAsync(User, "/StoreStockRequest_Production");

            // Set default filter dates if not provided
            if (FilterFromDate == null) FilterFromDate = DateTime.Now;
            if (FilterToDate == null) FilterToDate = DateTime.Now;

            ReqNo = await GetNextRequestNoAsync();
            await Task.WhenAll(
                LoadCategoriesAsync(),
                LoadDepartmentsAsync(),
                LoadItemsAsync(null),
                LoadRecentRequestsAsync()
            );


            return Page();
        }

        private async Task<string> GetNextRequestNoAsync()
        {
            var companyId = GetCompanyId();
            var tenantId = GetTenantId();
            if (companyId == Guid.Empty || tenantId == Guid.Empty) return "1";

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // UPDATED: Quoted Identifier "RequestNo"
                const string sql = @"
                    SELECT COALESCE(MAX(CAST(""RequestNo"" AS INTEGER)), 0) + 1
                    FROM public.tblproductionstockrequest
                    WHERE ""TenantId"" = @TenantId AND ""CompanyId"" = @CompanyId;
                ";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@TenantId", tenantId);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                var result = await cmd.ExecuteScalarAsync();
                return result?.ToString() ?? "1";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating Next Request No");
                return "1";
            }
        }

        private async Task LoadDepartmentsAsync()
        {
            Departments = new List<SelectListItem> { new SelectListItem { Value = "", Text = "-- Select Department --" } };
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"
                    SELECT ""DepartmentId"", ""DepartmentName""
                    FROM public.tbldepartment
                    WHERE ""CompanyId"" = @CompanyId AND ""IsActive"" = true
                    ORDER BY ""DepartmentName"";
                ";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    Departments.Add(new SelectListItem
                    {
                        Value = reader.GetString(reader.GetOrdinal("DepartmentName")),
                        Text = reader.GetString(reader.GetOrdinal("DepartmentName"))
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading departments."); }
        }

        private async Task LoadCategoriesAsync()
        {
            Categories = new List<SelectListItem> { new SelectListItem { Value = "0", Text = "All" } };
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"
                    SELECT ""IngCatID"", ""IngreCategory""
                    FROM public.tblingridentscategory
                    WHERE ""CompanyId"" = @CompanyId
                    ORDER BY ""IngreCategory"";
                ";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    Categories.Add(new SelectListItem
                    {
                        Value = reader.GetInt32(reader.GetOrdinal("IngCatID")).ToString(),
                        Text = reader.GetString(reader.GetOrdinal("IngreCategory"))
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading categories."); }
        }

        public async Task<JsonResult> OnGetItemsAsync(int categoryId)
        {
            var companyId = GetCompanyId();
            var tenantId = GetTenantId();
            if (companyId == Guid.Empty || tenantId == Guid.Empty) return new JsonResult(new List<ProductionStoreStockRequestItem>());

            var items = new List<ProductionStoreStockRequestItem>();
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Fetch StoreId and ProductionId for this Production Unit
                Guid? storeId = null;
                Guid? productionId = null;
                const string branchSql = @"SELECT storeid, productionid FROM tblbranchmaster WHERE ""TenantId"" = @TenantId";
                await using (var bCmd = new NpgsqlCommand(branchSql, con))
                {
                    bCmd.Parameters.AddWithValue("@TenantId", tenantId);
                await using (var branchReader = await bCmd.ExecuteReaderAsync())
                {
                    if (await branchReader.ReadAsync())
                    {
                        if (!branchReader.IsDBNull(0)) storeId = branchReader.GetGuid(0);
                        if (!branchReader.IsDBNull(1)) productionId = branchReader.GetGuid(1);
                    }
                }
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

                await using var itemReader = await cmd.ExecuteReaderAsync();
                while (await itemReader.ReadAsync())
                {
                    items.Add(new ProductionStoreStockRequestItem
                    {
                        CategoryId = itemReader.GetInt32(itemReader.GetOrdinal("categoryid")),
                        ItemId = itemReader.GetInt32(itemReader.GetOrdinal("IngridID")),
                        Category = itemReader.GetString(itemReader.GetOrdinal("category")),
                        Item = itemReader.GetString(itemReader.GetOrdinal("IngredientName")),
                        AvailableQty = itemReader.GetDecimal(itemReader.GetOrdinal("AvailableQty")),
                        BranchStock = itemReader.GetDecimal(itemReader.GetOrdinal("BranchStock")),
                        Unit = itemReader.GetString(itemReader.GetOrdinal("Unit")),
                        DelayDays = itemReader.GetInt32(itemReader.GetOrdinal("DelayDays")),
                        Qty = 0
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading items AJAX."); }
            return new JsonResult(items);
        }

        private async Task LoadItemsAsync(int? categoryId)
        {
            Items.Clear();
            var companyId = GetCompanyId();
            var tenantId = GetTenantId();
            if (companyId == Guid.Empty || tenantId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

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

                if (categoryId.HasValue && categoryId.Value > 0)
                {
                    sb.AppendLine(" AND ing.\"IngCatID\" = @CategoryId");
                }

                sb.AppendLine(" ORDER BY c.\"IngreCategory\", ing.\"IngredientName\";");

                await using var cmd = new NpgsqlCommand(sb.ToString(), con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@StoreId", (object?)storeId ?? DBNull.Value);
                if (categoryId.HasValue && categoryId.Value > 0) cmd.Parameters.AddWithValue("@CategoryId", categoryId.Value);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    Items.Add(new ProductionStoreStockRequestItem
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
            catch (Exception ex) { _logger.LogError(ex, "Error loading items initial."); }
        }

        public async Task<JsonResult> OnPostSubmitRequestAsync()
        {
            if (!await _permissionService.CanAddAsync(User, "/StoreStockRequest_Production"))
            {
                return new JsonResult(new { success = false, message = "Access Denied: You do not have permission to submit requests." });
            }

            var companyId = GetCompanyId();
            var tenantId = _tenantAccessor.Current?.Id;

            _logger.LogInformation("SubmitRequest POST received. ReqNo: {ReqNo}, OrderBy: {OrderBy}, RequestItems Count: {Count}", 
                ReqNo, OrderBy, RequestItems?.Count ?? -1);

            if (RequestItems == null || !RequestItems.Any())
            {
                _logger.LogWarning("SubmitRequest: RequestItems is null or empty.");
                return new JsonResult(new { success = false, message = "No items in the request." });
            }

            if (tenantId == null || tenantId == Guid.Empty)
            {
                return new JsonResult(new { success = false, message = "Could not identify tenant (Production Unit)." });
            }

            if (string.IsNullOrWhiteSpace(OrderBy))
            {
                return new JsonResult(new { success = false, message = "Order By (Employee Name) is required." });
            }

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            await using var transaction = await con.BeginTransactionAsync();

            try
            {
                decimal totalQtySum = RequestItems.Sum(item => item.Qty);
                string requestEntryTime = DateTime.Now.ToString("hh:mm tt");

                string branchCode = "Unknown";
                string prodBranchName = "Production"; // Default
                Guid? storeId = null;

                // UPDATED: Fetch productionname from tblproduction via tblbranchmaster
                const string branchSql = @"
                    SELECT b.""BranchCode"", b.storeid, p.productionname 
                    FROM public.tblbranchmaster b
                    LEFT JOIN public.tblproduction p ON b.productionid = p.productionid
                    WHERE b.""TenantId"" = @TenantId
                    LIMIT 1;
                ";

                await using (var branchCmd = new NpgsqlCommand(branchSql, con, transaction))
                {
                    branchCmd.Parameters.AddWithValue("@TenantId", tenantId.Value);

                    await using (var reader = await branchCmd.ExecuteReaderAsync())
                    {
                        if (await reader.ReadAsync())
                        {
                            branchCode = reader.GetString(reader.GetOrdinal("BranchCode"));
                            
                            if (!reader.IsDBNull(reader.GetOrdinal("storeid")))
                            {
                                storeId = reader.GetGuid(reader.GetOrdinal("storeid"));
                            }
                            
                            // Get Production Name
                            if (!reader.IsDBNull(reader.GetOrdinal("productionname")))
                            {
                                prodBranchName = reader.GetString(reader.GetOrdinal("productionname"));
                            }
                        }
                    }
                }

                // UPDATED TABLE: tblproductionstockrequest with QUOTED COLUMNS
                const string headerSql = @"
                    INSERT INTO public.tblproductionstockrequest
                    (
                        ""RequestNo"", ""RequestDate"", ""TotalQty"", ""Status"", ""IsCancel"", ""IsAccepted"",
                        ""CompanyId"", ""TenantId"",
                        ""RequestBy"", ""ProdBranch"", ""EntryTime"",
                        ""RequestEntryTime"", ""Branch"", ""StoreId"", ""Department""
                    )
                    VALUES
                    (
                        @RequestNo, @RequestDate, @TotalQty, @Status, 0, 0,
                        @CompanyId, @TenantId,
                        @RequestBy, @ProdBranch, NOW(),
                        @RequestEntryTime, @BranchCode, @StoreId, @Department
                    );
                ";

                await using (var headerCmd = new NpgsqlCommand(headerSql, con, transaction))
                {
                    headerCmd.Parameters.AddWithValue("@RequestNo", ReqNo);
                    headerCmd.Parameters.AddWithValue("@RequestDate", ReqDate);
                    headerCmd.Parameters.AddWithValue("@TotalQty", totalQtySum);
                    headerCmd.Parameters.AddWithValue("@Status", "request sent");
                    headerCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    headerCmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
                    headerCmd.Parameters.AddWithValue("@RequestBy", OrderBy);
                    headerCmd.Parameters.AddWithValue("@ProdBranch", prodBranchName); // Use valid name
                    headerCmd.Parameters.AddWithValue("@RequestEntryTime", requestEntryTime);
                    headerCmd.Parameters.AddWithValue("@BranchCode", branchCode);
                    headerCmd.Parameters.AddWithValue("@StoreId", storeId.HasValue ? (object)storeId.Value : DBNull.Value);
                    headerCmd.Parameters.AddWithValue("@Department", SelectedDepartment ?? string.Empty);

                    await headerCmd.ExecuteNonQueryAsync();
                }

                // UPDATED TABLE: tbltransproductionstockrequest with QUOTED COLUMNS
                const string detailSql = @"
                    INSERT INTO public.tbltransproductionstockrequest
                    (
                        ""RequestId"", ""CategoryId"", ""ItemId"", ""Units"",
                        ""Received_Qty"", ""Order_Qty"", ""TenantId"",
                        ""IsTransfer"", ""OrderDate"", ""DelayDate"", ""CompanyId""
                    )
                    VALUES
                    (
                        @RequestId, @CategoryId, @ItemId, @Units,
                        0, @OrderQty, @TenantId,
                        0, @OrderDate, @DelayDate, @CompanyId
                    );
                ";

                foreach (var item in RequestItems)
                {
                    DateTime delayDate = ReqDate.AddDays(item.DelayDays);

                    await using (var detailCmd = new NpgsqlCommand(detailSql, con, transaction))
                    {
                        detailCmd.Parameters.AddWithValue("@RequestId", ReqNo);
                        detailCmd.Parameters.AddWithValue("@CategoryId", item.CategoryId);
                        detailCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        detailCmd.Parameters.AddWithValue("@Units", item.Unit ?? string.Empty);
                        detailCmd.Parameters.AddWithValue("@OrderQty", item.Qty);
                        detailCmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
                        detailCmd.Parameters.AddWithValue("@OrderDate", ReqDate);
                        detailCmd.Parameters.AddWithValue("@DelayDate", delayDate);
                        detailCmd.Parameters.AddWithValue("@CompanyId", companyId);

                        await detailCmd.ExecuteNonQueryAsync();
                    }
                }

                await transaction.CommitAsync();

                _logger.LogInformation($"Successfully submitted PRODUCTION stock request (No: {ReqNo}) with {RequestItems.Count} items. BranchCode: {branchCode}");
                return new JsonResult(new { success = true, message = "Request sent successfully!" });
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Error submitting stock request.");
                return new JsonResult(new { success = false, message = "An error occurred on the server." });
            }
        }
        private async Task<Guid?> GetProductionIdForTenantAsync(Guid tenantId)
        {
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT productionid FROM tblbranchmaster WHERE ""TenantId"" = @TenantId";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@TenantId", tenantId);
                var res = await cmd.ExecuteScalarAsync();
                return (res != null && res != DBNull.Value) ? (Guid)res : null;
            }
            catch { return null; }
        }

        private async Task<int?> GetLatestPlanIdAsync(Guid productionId)
        {
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                
                // 1. Try to find the latest plan for the specific production unit
                const string sqlUnit = @"
                    SELECT ""PlanId"" 
                    FROM ""OCP_ProductionPlan_Header"" 
                    WHERE ""ProductionId"" = @ProductionId 
                    ORDER BY ""PlanId"" DESC 
                    LIMIT 1";
                await using var cmdUnit = new NpgsqlCommand(sqlUnit, con);
                cmdUnit.Parameters.AddWithValue("@ProductionId", productionId);
                var resUnit = await cmdUnit.ExecuteScalarAsync();
                if (resUnit != null && resUnit != DBNull.Value) return Convert.ToInt32(resUnit);

                // 2. Fallback: Try to find the latest global plan (ProductionId is NULL)
                const string sqlGlobal = @"
                    SELECT ""PlanId"" 
                    FROM ""OCP_ProductionPlan_Header"" 
                    WHERE ""ProductionId"" IS NULL 
                    ORDER BY ""PlanId"" DESC 
                    LIMIT 1";
                await using var cmdGlobal = new NpgsqlCommand(sqlGlobal, con);
                var resGlobal = await cmdGlobal.ExecuteScalarAsync();
                return (resGlobal != null && resGlobal != DBNull.Value) ? Convert.ToInt32(resGlobal) : null;
            }
            catch { return null; }
        }

        private async Task<int?> GetLatestGlobalPlanIdAsync()
        {
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sqlGlobal = @"
                    SELECT ""PlanId"" 
                    FROM ""OCP_ProductionPlan_Header"" 
                    WHERE ""ProductionId"" IS NULL 
                    ORDER BY ""PlanId"" DESC 
                    LIMIT 1";
                await using var cmdGlobal = new NpgsqlCommand(sqlGlobal, con);
                var resGlobal = await cmdGlobal.ExecuteScalarAsync();
                return (resGlobal != null && resGlobal != DBNull.Value) ? Convert.ToInt32(resGlobal) : null;
            }
            catch { return null; }
        }

        private async Task LoadRecentRequestsAsync()
        {
            RecentRequests.Clear();
            var companyId = GetCompanyId();
            var tenantId = GetTenantId();
            if (companyId == Guid.Empty || tenantId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                var sqlBuilder = new StringBuilder(@"
                    SELECT ""RequestNo"", ""RequestDate"", ""TotalQty"", ""Status"", ""RequestBy"", ""ProdBranch"", ""Department""
                    FROM public.tblproductionstockrequest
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
                    RecentRequests.Add(new ProductionStockRequestRow
                    {
                        RequestNo = reader.GetString(0),
                        RequestDate = reader.GetDateTime(1),
                        TotalQty = reader.GetDecimal(2),
                        Status = reader.IsDBNull(3) ? "" : reader.GetString(3),
                        RequestBy = reader.IsDBNull(4) ? "" : reader.GetString(4),
                        ProdBranch = reader.IsDBNull(5) ? "" : reader.GetString(5),
                        Department = reader.IsDBNull(6) ? "" : reader.GetString(6)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading recent requests.");
            }
        }

        public async Task<JsonResult> OnGetRequestDetailsAsync(string requestNo)
        {
            var details = new List<object>();
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT t.""RequestId"", i.""IngredientName"", c.""IngreCategory"", t.""Order_Qty"", t.""Units""
                    FROM public.tbltransproductionstockrequest t
                    JOIN public.tblingridents i ON t.""ItemId"" = i.""IngridID""
                    JOIN public.tblingridentscategory c ON t.""CategoryId"" = c.""IngCatID""
                    WHERE t.""RequestId"" = @RequestId AND t.""TenantId"" = @TenantId
                    ORDER BY c.""IngreCategory"", i.""IngredientName"";";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@RequestId", requestNo);
                cmd.Parameters.AddWithValue("@TenantId", GetTenantId());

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
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading request details.");
            }
            return new JsonResult(details);
        }
    }
}
