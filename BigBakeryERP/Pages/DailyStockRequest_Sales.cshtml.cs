using System;
using System.Text;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using BigBakeryERP.Services;
using Npgsql;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace BigBakeryERP.Pages
{
    // --- 1. UPDATE THE MODEL ---
    public class StockRequestItem
    {
        public int ItemId { get; set; }
        public int CategoryId { get; set; }
        public string Category { get; set; }
        public string Item { get; set; }
        public string Unit { get; set; }
        public int DelayDays { get; set; }
        public decimal Qty { get; set; }

        // Field 1: From tblproductionqty
        public decimal AvailableQty { get; set; }

        // Field 2: From tblstock (NEW)
        public decimal BranchStock { get; set; }
        public decimal BufferQty { get; set; }
        public decimal SuggestedQty { get; set; }
        public decimal MinOrderQty { get; set; }
    }

    public class StockRequestRow
    {
        public string RequestNo { get; set; }
        
        [DisplayFormat(DataFormatString = "{0:dd-MM-yyyy}")]
        public DateTime RequestDate { get; set; }
        public decimal TotalQty { get; set; }
        public string Status { get; set; }
        public string RequestBy { get; set; }
        public string BranchName { get; set; }
        public string ProdBranch { get; set; }
    }

    public class DailyStockRequestModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<DailyStockRequestModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public bool CanAdd { get; set; }

        public List<SelectListItem> ProductionTypes { get; set; }
        public List<SelectListItem> Categories { get; set; }
        public List<SelectListItem> BranchProductions { get; set; }
        public List<StockRequestItem> Items { get; set; }

        [BindProperty] public string ReqNo { get; set; }
        [BindProperty] public DateTime ReqDate { get; set; }
        [BindProperty] public string OrderBy { get; set; }
        [BindProperty] public string ProductionType { get; set; }
        [BindProperty] public Guid? TargetProductionId { get; set; }
        [BindProperty] public List<StockRequestItem> RequestItems { get; set; }

        // History Filter Properties
        [BindProperty(SupportsGet = true)] public DateTime FilterFromDate { get; set; }
        [BindProperty(SupportsGet = true)] public DateTime FilterToDate { get; set; }
        [BindProperty(SupportsGet = true)] public string FilterStatus { get; set; }
        [BindProperty(SupportsGet = true)] public string FilterReqNo { get; set; }

        public List<StockRequestRow> RecentRequests { get; set; } = new List<StockRequestRow>();

        public DailyStockRequestModel(IConfiguration configuration, ILogger<DailyStockRequestModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;

            ProductionTypes = new List<SelectListItem>();
            Categories = new List<SelectListItem>();
            BranchProductions = new List<SelectListItem>();
            Items = new List<StockRequestItem>();
        }

        private Guid GetCompanyId() => _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
        private Guid GetTenantId() => _tenantAccessor.Current?.Id ?? Guid.Empty; // Helper for TenantId

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/DailyStockRequest_Sales"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/DailyStockRequest_Sales");

            // Initialize Filters
            if (FilterFromDate == DateTime.MinValue) FilterFromDate = DateTime.Today;
            if (FilterToDate == DateTime.MinValue) FilterToDate = DateTime.Today;

            ReqNo = await GetNextRequestNoAsync();
            ReqDate = DateTime.Today;

            await Task.WhenAll(
                LoadProductionTypesAsync(),
                LoadCategoriesAsync(),
                LoadRecentRequestsAsync(),
                LoadBranchProductionsAsync()
            );

            return Page();
        }

        private async Task LoadBranchProductionsAsync()
        {
            BranchProductions = new List<SelectListItem>();
            var tenantId = GetTenantId();
            if (tenantId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT b.productionid, p1.productionname,
                           b.productionid2, p2.productionname,
                           b.productionid3, p3.productionname
                    FROM tblbranchmaster b
                    LEFT JOIN tblproduction p1 ON b.productionid = p1.productionid
                    LEFT JOIN tblproduction p2 ON b.productionid2 = p2.productionid
                    LEFT JOIN tblproduction p3 ON b.productionid3 = p3.productionid
                    WHERE b.""TenantId"" = @TenantId";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@TenantId", tenantId);

                await using var reader = await cmd.ExecuteReaderAsync();
                if (await reader.ReadAsync())
                {
                    if (!reader.IsDBNull(0) && !reader.IsDBNull(1))
                    {
                        BranchProductions.Add(new SelectListItem { Value = reader.GetGuid(0).ToString(), Text = reader.GetString(1) });
                    }
                    if (!reader.IsDBNull(2) && !reader.IsDBNull(3))
                    {
                        BranchProductions.Add(new SelectListItem { Value = reader.GetGuid(2).ToString(), Text = reader.GetString(3) });
                    }
                    if (!reader.IsDBNull(4) && !reader.IsDBNull(5))
                    {
                        BranchProductions.Add(new SelectListItem { Value = reader.GetGuid(4).ToString(), Text = reader.GetString(5) });
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading branch productions");
            }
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
                const string sql = @"SELECT COALESCE(MAX(CAST(requestno AS INTEGER)), 0) + 1 FROM public.tblpurchaserequest WHERE ""TenantId"" = @TenantId AND ""CompanyId"" = @CompanyId";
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

        private async Task LoadProductionTypesAsync()
        {
            ProductionTypes = new List<SelectListItem>
            {
                new SelectListItem { Value = "1", Text = "Production" },
                new SelectListItem { Value = "2", Text = "Icing" }
            };
            await Task.CompletedTask;
        }

        // --- ADDED: AJAX Handler for Categories ---
        public async Task<JsonResult> OnGetCategoriesAsync(string prodType)
        {
            var categories = new List<object>();
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return new JsonResult(categories);

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                
                // MAPPING: "1" -> 'P' (Production), "2" -> 'I' (Icing)
                string dbType = (prodType == "2") ? "I" : "P"; 

                // Assuming column name is "ProductionType"
                const string sql = @"
                    SELECT ""categoryid"", ""category"" 
                    FROM public.tblcategory 
                    WHERE ""CompanyId"" = @CompanyId 
                      AND ""ProductionType"" = @PType
                      AND COALESCE(""IsActive"", 'Y') NOT IN ('N', 'false', '0')
                    ORDER BY ""category"";";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@PType", dbType);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    categories.Add(new 
                    {
                        value = reader.GetInt32(reader.GetOrdinal("categoryid")).ToString(),
                        text = reader.GetString(reader.GetOrdinal("category"))
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading filtered categories."); }
            return new JsonResult(categories);
        }

        // --- ADDED: AJAX Handler for Units (Production/Icing) ---
        public async Task<JsonResult> OnGetUnitsAsync(string prodType)
        {
            var units = new List<object>();
            var tenantId = GetTenantId();
            if (tenantId == Guid.Empty) return new JsonResult(units);

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                if (prodType == "2") // Icing
                {
                    const string sql = @"
                        SELECT b.icingid, i1.icingname,
                               b.icingid2, i2.icingname,
                               b.icingid3, i3.icingname
                        FROM tblbranchmaster b
                        LEFT JOIN tblicing i1 ON b.icingid = i1.icingid
                        LEFT JOIN tblicing i2 ON b.icingid2 = i2.icingid
                        LEFT JOIN tblicing i3 ON b.icingid3 = i3.icingid
                        WHERE b.""TenantId"" = @TenantId";

                    await using var cmd = new NpgsqlCommand(sql, con);
                    cmd.Parameters.AddWithValue("@TenantId", tenantId);

                    await using var reader = await cmd.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        if (!reader.IsDBNull(0) && !reader.IsDBNull(1))
                        {
                            units.Add(new { value = reader.GetGuid(0).ToString(), text = reader.GetString(1) });
                        }
                        if (!reader.IsDBNull(2) && !reader.IsDBNull(3))
                        {
                            units.Add(new { value = reader.GetGuid(2).ToString(), text = reader.GetString(3) });
                        }
                        if (!reader.IsDBNull(4) && !reader.IsDBNull(5))
                        {
                            units.Add(new { value = reader.GetGuid(4).ToString(), text = reader.GetString(5) });
                        }
                    }
                }
                else // Production (Default)
                {
                    const string sql = @"
                        SELECT b.productionid, p1.productionname,
                               b.productionid2, p2.productionname,
                               b.productionid3, p3.productionname
                        FROM tblbranchmaster b
                        LEFT JOIN tblproduction p1 ON b.productionid = p1.productionid
                        LEFT JOIN tblproduction p2 ON b.productionid2 = p2.productionid
                        LEFT JOIN tblproduction p3 ON b.productionid3 = p3.productionid
                        WHERE b.""TenantId"" = @TenantId";

                    await using var cmd = new NpgsqlCommand(sql, con);
                    cmd.Parameters.AddWithValue("@TenantId", tenantId);

                    await using var reader = await cmd.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        if (!reader.IsDBNull(0) && !reader.IsDBNull(1))
                        {
                            units.Add(new { value = reader.GetGuid(0).ToString(), text = reader.GetString(1) });
                        }
                        if (!reader.IsDBNull(2) && !reader.IsDBNull(3))
                        {
                            units.Add(new { value = reader.GetGuid(2).ToString(), text = reader.GetString(3) });
                        }
                        if (!reader.IsDBNull(4) && !reader.IsDBNull(5))
                        {
                            units.Add(new { value = reader.GetGuid(4).ToString(), text = reader.GetString(5) });
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading branch units dynamically");
            }
            return new JsonResult(units);
        }

        private async Task LoadCategoriesAsync() // Kept for initial load (defaults to P)
        {
            Categories = new List<SelectListItem> { new SelectListItem { Value = "0", Text = "All" } };
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                // Default to 'P' for initial load if not specified, or just load all? 
                // User logic implies strict separation, so let's default to 'P'
                const string sql = @"SELECT ""categoryid"", ""category"" FROM public.tblcategory WHERE ""CompanyId"" = @CompanyId AND ""ProductionType"" = 'P' AND COALESCE(""IsActive"", 'Y') NOT IN ('N', 'false', '0') ORDER BY ""category"";";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    Categories.Add(new SelectListItem
                    {
                        Value = reader.GetInt32(reader.GetOrdinal("categoryid")).ToString(),
                        Text = reader.GetString(reader.GetOrdinal("category"))
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading categories."); }
        }

        // --- 2. UPDATE AJAX HANDLER ---
        // --- 2. UPDATE AJAX HANDLER ---
        public async Task<JsonResult> OnGetItemsAsync(int categoryId, string prodType, Guid? targetProductionId)
        {
            var companyId = GetCompanyId();
            var tenantId = GetTenantId();
            if (companyId == Guid.Empty || tenantId == Guid.Empty) return new JsonResult(new List<StockRequestItem>());

            var items = new List<StockRequestItem>();
            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                
                _logger.LogInformation("DailyStockRequest - OnGetItemsAsync: CompanyId={CompanyId}, TenantId={TenantId}", companyId, tenantId);

                // Fetch default Unit ID for this Sales Branch
                Guid? productionId = targetProductionId;
                if (!productionId.HasValue)
                {
                    if (prodType == "2") // Icing
                    {
                        const string icingSql = @"SELECT icingid FROM tblbranchmaster WHERE ""TenantId"" = @TenantId";
                        await using (var pCmd = new NpgsqlCommand(icingSql, con))
                        {
                            pCmd.Parameters.AddWithValue("@TenantId", tenantId);
                            var pRes = await pCmd.ExecuteScalarAsync();
                            if (pRes != null && pRes != DBNull.Value) productionId = (Guid)pRes;
                        }
                    }
                    else // Production
                    {
                        const string prodSql = @"SELECT productionid FROM tblbranchmaster WHERE ""TenantId"" = @TenantId";
                        await using (var pCmd = new NpgsqlCommand(prodSql, con))
                        {
                            pCmd.Parameters.AddWithValue("@TenantId", tenantId);
                            var pRes = await pCmd.ExecuteScalarAsync();
                            if (pRes != null && pRes != DBNull.Value) productionId = (Guid)pRes;
                        }
                    }
                }
                _logger.LogInformation("DailyStockRequest - OnGetItemsAsync: ProductionId={ProductionId}, IndentDate={IndentDate}", productionId, DateTime.Today.ToString("yyyy-MM-dd"));
                
                // DIAGNOSTIC: Check if any BranchDemand records exist for this branch
                try {
                    const string diagSql = @"SELECT ""DemandId"", ""IndentDate"", ""RequiredDeliveryDate"", ""Status"", ""TemplateId"" FROM ""BranchDemand_Header"" WHERE ""BranchId"" = @TenantId ORDER BY ""IndentDate"" DESC LIMIT 5";
                    await using (var dCmd = new NpgsqlCommand(diagSql, con)) {
                        dCmd.Parameters.AddWithValue("@TenantId", tenantId);
                        await using (var drdr = await dCmd.ExecuteReaderAsync()) {
                            _logger.LogInformation("DailyStockRequest DIAGNOSTIC - Checking for ANY demand records for Branch {TenantId}...", tenantId);
                            int count = 0;
                            while (await drdr.ReadAsync()) {
                                count++;
                                _logger.LogInformation("  [Found Demand] DemandId: {DID}, Indent: {IndDt}, Required: {ReqDt}, Status: {Stat}, TemplateId: {TID}", 
                                    drdr.GetInt32(0), drdr.GetDateTime(1).ToString("yyyy-MM-dd"), drdr.GetDateTime(2).ToString("yyyy-MM-dd"), drdr.GetString(3), drdr.IsDBNull(4) ? 0 : drdr.GetInt32(4));
                            }
                            if (count == 0) _logger.LogWarning("  [None] No demand records found for this branch at all.");
                        }
                    }

                    // ALSO DIAGNOSTIC: Check Template Mapping
                    const string mapSql = @"
                        SELECT h.""TemplateId"", h.""TemplateName"", h.""VersionNo"", h.""Status""
                        FROM ""DemandTemplate_Branch_Map"" m
                        JOIN ""DemandTemplate_Header"" h ON m.""TemplateId"" = h.""TemplateId""
                        WHERE m.""BranchId"" = @TenantId AND m.""IsActive"" = true";
                    await using (var mCmd = new NpgsqlCommand(mapSql, con)) {
                        mCmd.Parameters.AddWithValue("@TenantId", tenantId);
                        await using (var mrdr = await mCmd.ExecuteReaderAsync()) {
                            _logger.LogInformation("DailyStockRequest DIAGNOSTIC - Checking Template Mapping for Branch {TenantId}...", tenantId);
                            if (await mrdr.ReadAsync()) {
                                _logger.LogInformation("  [Mapped Template] ID: {TID}, Name: {TName}, Ver: {TVer}, Status: {TStat}",
                                    mrdr.GetInt32(0), mrdr.GetString(1), mrdr.GetDecimal(2), mrdr.GetString(3));
                            } else {
                                _logger.LogWarning("  [No Map] No active template mapping found for this branch in DemandTemplate_Branch_Map.");
                            }
                        }
                    }
                } catch (Exception ex) { _logger.LogWarning("Diagnostic query failed: {Msg}", ex.Message); }

                // MAPPING: "1" -> 'P' (Production), "2" -> 'I' (Icing)
                // Default to 'P' if null/empty
                string dbType = (prodType == "2") ? "I" : "P";

                // --- 1. Fetch Sequential Identifiers (Following User Flow) ---
                int? activeDemandId = null;
                int? templateIdFromDemand = null;
                 const string demandSql = @"
                    SELECT ""DemandId"", ""TemplateId"" 
                    FROM ""BranchDemand_Header"" 
                    WHERE ""BranchId"" = @TenantId AND ""IndentDate"" = @IndentDate AND ""Status"" != 'Cancelled' 
                    ORDER BY ""DemandId"" DESC LIMIT 1";

                await using (var dCmd = new NpgsqlCommand(demandSql, con))
                {
                    dCmd.Parameters.AddWithValue("@TenantId", tenantId);
                    dCmd.Parameters.AddWithValue("@IndentDate", DateTime.Today);
                    await using (var drdr = await dCmd.ExecuteReaderAsync())
                    {
                        if (await drdr.ReadAsync())
                        {
                            activeDemandId = drdr.GetInt32(0);
                            if (!drdr.IsDBNull(1)) templateIdFromDemand = drdr.GetInt32(1);
                        }
                    }
                }

                int? mappedTemplateId = null;
                const string mapLookupSql = @"
                    SELECT m.""TemplateId"" 
                    FROM ""DemandTemplate_Branch_Map"" m 
                    JOIN ""DemandTemplate_Header"" h ON m.""TemplateId"" = h.""TemplateId"" 
                    WHERE m.""BranchId"" = @TenantId AND m.""IsActive"" = true AND h.""Status"" IN ('Locked', 'Active') 
                    ORDER BY h.""VersionNo"" DESC LIMIT 1";

                await using (var mCmd = new NpgsqlCommand(mapLookupSql, con))
                {
                    mCmd.Parameters.AddWithValue("@TenantId", tenantId);
                    var mRes = await mCmd.ExecuteScalarAsync();
                    if (mRes != null && mRes != DBNull.Value) mappedTemplateId = Convert.ToInt32(mRes);
                }

                int? finalTemplateId = templateIdFromDemand ?? mappedTemplateId;

                _logger.LogInformation("DailyStockRequest - Flow: ActiveDemandId={ADID}, FinalTemplateId={FTID}", activeDemandId, finalTemplateId);

                // --- 2. Fetch Items with Simple Joins ---
                var sqlBuilder = new StringBuilder(@"
                    SELECT 
                        c.""category"", 
                        i.""itemname"", 
                        i.""itemid"", 
                        i.""categoryid"", 
                        COALESCE(u.""UomName"", i.uom, 'Nos') AS Unit, 
                        COALESCE(p.prod_qty, 0) AS AvailableQty, 
                        COALESCE(CAST(s.quantity AS NUMERIC), 0) AS BranchStock,
                        CASE WHEN tpl.""ItemId"" IS NOT NULL THEN COALESCE(CASE WHEN bd.""IsRemoved"" THEN 0 ELSE bd.""AdjustedQty"" END, tpl.""DefaultQty"", 0) ELSE 0 END AS SuggestedQty,
                        COALESCE(i.bufferqty, 0) AS BufferQty,
                        COALESCE(i.minqty, 0) AS ItemMinQty,
                        COALESCE(tpl.""MinQty"", 0) AS MinOrderQty,
                        0 AS DelayDays,
                        bd.""DemandId"" AS SourceDemandId
                    FROM public.tblitems i
                    JOIN public.tblcategory c ON i.""categoryid"" = c.""categoryid""
                    
                    -- Join for UOM Name
                    LEFT JOIN public.tbluom u ON (CASE WHEN i.uom ~ '^[0-9]+$' THEN CAST(i.uom AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = i.""CompanyId""
                    
                    -- Join for Production Stock
                    LEFT JOIN public.tblproductionqty p ON i.""itemid"" = p.itemid 
                        AND (p.productionid = @ProductionId OR (@ProductionId IS NULL AND p.productionid IS NULL))
                    
                    -- Join for Branch Stock (Specific Tenant)
                    LEFT JOIN public.tblstock s ON i.""itemid"" = s.itemid AND s.""TenantId"" = @TenantId

                    -- Join for Template Defaults (Using the identifier we fetched)
                    LEFT JOIN ""DemandTemplate_Detail"" tpl ON 
                        tpl.""TemplateId"" = @TemplateId
                        AND i.""itemid"" = tpl.""ItemId"" AND tpl.""IsActive"" = true

                    -- Join for Branch Demand Detail (Using the identifier we fetched)
                    LEFT JOIN ""BranchDemand_Detail"" bd ON 
                        bd.""DemandId"" = @DemandId
                        AND i.""itemid"" = bd.""ItemId""
                    
                    WHERE i.""CompanyId"" = @CompanyId
                    AND c.""ProductionType"" = @PType
                    AND COALESCE(i.isactive, true) = true
                ");        
                if (categoryId > 0) sqlBuilder.Append(@" AND i.""categoryid"" = @CategoryId");
                sqlBuilder.Append(@" ORDER BY i.""itemname"";");

                await using var cmd = new NpgsqlCommand(sqlBuilder.ToString(), con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@TenantId", tenantId);
                cmd.Parameters.AddWithValue("@ProductionId", (object?)productionId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@PType", dbType);
                cmd.Parameters.AddWithValue("@TemplateId", (object?)finalTemplateId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@DemandId", (object?)activeDemandId ?? DBNull.Value);
                if (categoryId > 0) cmd.Parameters.AddWithValue("@CategoryId", categoryId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var itmId = reader.GetInt32(reader.GetOrdinal("itemid"));
                    var itmName = reader.GetString(reader.GetOrdinal("itemname"));
                    var suggQty = reader.GetDecimal(reader.GetOrdinal("SuggestedQty"));
                    var buffQty = reader.GetDecimal(reader.GetOrdinal("BufferQty"));
                    var itemMinQty = reader.GetDecimal(reader.GetOrdinal("ItemMinQty"));
                    var brStock = reader.GetDecimal(reader.GetOrdinal("BranchStock"));
                    var calcQty = 0m;
                    if (suggQty > 0)
                    {
                        if (brStock < suggQty)
                        {
                            calcQty = suggQty;
                        }
                    }
                    else
                    {
                        if (brStock <= itemMinQty)
                        {
                            calcQty = Math.Max(0, buffQty - brStock);
                        }
                    }

                    var sourceDemandId = reader.IsDBNull(reader.GetOrdinal("SourceDemandId")) ? (int?)null : reader.GetInt32(reader.GetOrdinal("SourceDemandId"));

                    if (sourceDemandId.HasValue)
                    {
                        _logger.LogInformation("DailyStockRequest FETCH [DEMAND {DemandId}] - Item: {ItemName} (ID: {ItemId}), Qty: {Qty}", 
                            sourceDemandId.Value, itmName, itmId, suggQty);
                    }
                    else if (suggQty > 0)
                    {
                        _logger.LogInformation("DailyStockRequest FETCH [TEMPLATE {TemplateId}] - Item: {ItemName} (ID: {ItemId}), Qty: {Qty}", 
                            finalTemplateId, itmName, itmId, suggQty);
                    }

                    items.Add(new StockRequestItem
                    {
                        CategoryId = reader.GetInt32(reader.GetOrdinal("categoryid")),
                        ItemId = itmId,
                        Category = reader.GetString(reader.GetOrdinal("category")),
                        Item = itmName,
                        AvailableQty = reader.GetDecimal(reader.GetOrdinal("AvailableQty")), // Production Stock
                        BranchStock = brStock,   // Branch Stock
                        BufferQty = buffQty,
                        SuggestedQty = suggQty,
                        Qty = calcQty,
                        Unit = reader.GetString(reader.GetOrdinal("Unit")),
                        DelayDays = reader.GetInt32(reader.GetOrdinal("DelayDays")),
                        MinOrderQty = reader.GetDecimal(reader.GetOrdinal("MinOrderQty"))
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading items AJAX."); }
            return new JsonResult(items);
        }

        // --- 3. UPDATE INITIAL LOAD ---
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
                
                _logger.LogInformation("DailyStockRequest - LoadItemsAsync: CompanyId={CompanyId}, TenantId={TenantId}", companyId, tenantId);
                
                // Fetch ProductionId for this Sales Branch
                Guid? productionId = null;
                const string prodSql = @"SELECT productionid FROM tblbranchmaster WHERE ""TenantId"" = @TenantId";
                await using (var pCmd = new NpgsqlCommand(prodSql, con))
                {
                    pCmd.Parameters.AddWithValue("@TenantId", tenantId);
                    var pRes = await pCmd.ExecuteScalarAsync();
                    if (pRes != null && pRes != DBNull.Value) productionId = (Guid)pRes;
                }
                _logger.LogInformation("DailyStockRequest - LoadItemsAsync: ProductionId={ProductionId}, IndentDate={IndentDate}", productionId, DateTime.Today.ToString("yyyy-MM-dd"));
                
                // DIAGNOSTIC: Check if any BranchDemand records exist for this branch
                try {
                    const string diagSql = @"SELECT ""DemandId"", ""IndentDate"", ""RequiredDeliveryDate"", ""Status"", ""TemplateId"" FROM ""BranchDemand_Header"" WHERE ""BranchId"" = @TenantId ORDER BY ""IndentDate"" DESC LIMIT 5";
                    await using (var dCmd = new NpgsqlCommand(diagSql, con)) {
                        dCmd.Parameters.AddWithValue("@TenantId", tenantId);
                        await using (var drdr = await dCmd.ExecuteReaderAsync()) {
                            _logger.LogInformation("DailyStockRequest DIAGNOSTIC - Checking for ANY demand records for Branch {TenantId}...", tenantId);
                            int count = 0;
                            while (await drdr.ReadAsync()) {
                                count++;
                                _logger.LogInformation("  [Found Demand] DemandId: {DID}, Indent: {IndDt}, Required: {ReqDt}, Status: {Stat}, TemplateId: {TID}", 
                                    drdr.GetInt32(0), drdr.GetDateTime(1).ToString("yyyy-MM-dd"), drdr.GetDateTime(2).ToString("yyyy-MM-dd"), drdr.GetString(3), drdr.IsDBNull(4) ? 0 : drdr.GetInt32(4));
                            }
                            if (count == 0) _logger.LogWarning("  [None] No demand records found for this branch at all.");
                        }
                    }

                    // ALSO DIAGNOSTIC: Check Template Mapping
                    const string mapSql = @"
                        SELECT h.""TemplateId"", h.""TemplateName"", h.""VersionNo"", h.""Status""
                        FROM ""DemandTemplate_Branch_Map"" m
                        JOIN ""DemandTemplate_Header"" h ON m.""TemplateId"" = h.""TemplateId""
                        WHERE m.""BranchId"" = @TenantId AND m.""IsActive"" = true";
                    await using (var mCmd = new NpgsqlCommand(mapSql, con)) {
                        mCmd.Parameters.AddWithValue("@TenantId", tenantId);
                        await using (var mrdr = await mCmd.ExecuteReaderAsync()) {
                            _logger.LogInformation("DailyStockRequest DIAGNOSTIC - Checking Template Mapping for Branch {TenantId}...", tenantId);
                            if (await mrdr.ReadAsync()) {
                                _logger.LogInformation("  [Mapped Template] ID: {TID}, Name: {TName}, Ver: {TVer}, Status: {TStat}",
                                    mrdr.GetInt32(0), mrdr.GetString(1), mrdr.GetDecimal(2), mrdr.GetString(3));
                            } else {
                                _logger.LogWarning("  [No Map] No active template mapping found for this branch in DemandTemplate_Branch_Map.");
                            }
                        }
                    }
                } catch (Exception ex) { _logger.LogWarning("Diagnostic query failed: {Msg}", ex.Message); }
                
                // Initial load defaults to 'P'
                const string dbType = "P";

                // --- 1. Fetch Sequential Identifiers (Following User Flow) ---
                int? activeDemandId = null;
                int? templateIdFromDemand = null;
                const string demandSql = @"
                    SELECT ""DemandId"", ""TemplateId"" 
                    FROM ""BranchDemand_Header"" 
                    WHERE ""BranchId"" = @TenantId AND ""IndentDate"" = @IndentDate AND ""Status"" != 'Cancelled' 
                    ORDER BY ""DemandId"" DESC LIMIT 1";

                await using (var dCmd = new NpgsqlCommand(demandSql, con))
                {
                    dCmd.Parameters.AddWithValue("@TenantId", tenantId);
                    dCmd.Parameters.AddWithValue("@IndentDate", DateTime.Today);
                    await using (var drdr = await dCmd.ExecuteReaderAsync())
                    {
                        if (await drdr.ReadAsync())
                        {
                            activeDemandId = drdr.GetInt32(0);
                            if (!drdr.IsDBNull(1)) templateIdFromDemand = drdr.GetInt32(1);
                        }
                    }
                }

                int? mappedTemplateId = null;
                const string mapLookupSql = @"
                    SELECT m.""TemplateId"" 
                    FROM ""DemandTemplate_Branch_Map"" m 
                    JOIN ""DemandTemplate_Header"" h ON m.""TemplateId"" = h.""TemplateId"" 
                    WHERE m.""BranchId"" = @TenantId AND m.""IsActive"" = true AND h.""Status"" IN ('Locked', 'Active') 
                    ORDER BY h.""VersionNo"" DESC LIMIT 1";

                await using (var mCmd = new NpgsqlCommand(mapLookupSql, con))
                {
                    mCmd.Parameters.AddWithValue("@TenantId", tenantId);
                    var mRes = await mCmd.ExecuteScalarAsync();
                    if (mRes != null && mRes != DBNull.Value) mappedTemplateId = Convert.ToInt32(mRes);
                }

                int? finalTemplateId = templateIdFromDemand ?? mappedTemplateId;

                _logger.LogInformation("DailyStockRequest Initial - Flow: ActiveDemandId={ADID}, FinalTemplateId={FTID}", activeDemandId, finalTemplateId);

                // --- 2. Fetch Items with Simple Joins ---
                var sqlBuilder = new StringBuilder(@"
                    SELECT 
                        c.""category"", 
                        i.""itemname"", 
                        i.""itemid"", 
                        i.""categoryid"", 
                        COALESCE(u.""UomName"", i.uom, 'Nos') AS Unit, 
                        COALESCE(p.prod_qty, 0) AS AvailableQty, 
                        COALESCE(CAST(s.quantity AS NUMERIC), 0) AS BranchStock,
                        CASE WHEN tpl.""ItemId"" IS NOT NULL THEN COALESCE(CASE WHEN bd.""IsRemoved"" THEN 0 ELSE bd.""AdjustedQty"" END, tpl.""DefaultQty"", 0) ELSE 0 END AS SuggestedQty,
                        COALESCE(i.bufferqty, 0) AS BufferQty,
                        COALESCE(i.minqty, 0) AS ItemMinQty,
                        COALESCE(tpl.""MinQty"", 0) AS MinOrderQty,
                        0 AS DelayDays,
                        bd.""DemandId"" AS SourceDemandId
                    FROM public.tblitems i
                    JOIN public.tblcategory c ON i.""categoryid"" = c.""categoryid""
                    
                    -- Join for UOM Name
                    LEFT JOIN public.tbluom u ON (CASE WHEN i.uom ~ '^[0-9]+$' THEN CAST(i.uom AS INTEGER) ELSE NULL END) = u.""UnitId"" AND u.""CompanyId"" = i.""CompanyId""
                    LEFT JOIN public.tblproductionqty p ON i.""itemid"" = p.itemid 
                        AND (p.productionid = @ProductionId OR (@ProductionId IS NULL AND p.productionid IS NULL))
                    LEFT JOIN public.tblstock s ON i.""itemid"" = s.itemid AND s.""TenantId"" = @TenantId
                    
                    -- Template Details
                    LEFT JOIN ""DemandTemplate_Detail"" tpl ON 
                        tpl.""TemplateId"" = @TemplateId
                        AND i.""itemid"" = tpl.""ItemId"" AND tpl.""IsActive"" = true
                    
                    -- Today's Specific Demand Record (Latest In-Work)
                    LEFT JOIN ""BranchDemand_Detail"" bd ON 
                        bd.""DemandId"" = @DemandId
                        AND i.""itemid"" = bd.""ItemId""
                    WHERE i.""CompanyId"" = @CompanyId
                    AND c.""ProductionType"" = @PType
                    AND COALESCE(i.isactive, true) = true
                ");        
                if (categoryId.HasValue && categoryId.Value > 0) sqlBuilder.Append(@" AND i.""categoryid"" = @CategoryId");
                sqlBuilder.Append(@" ORDER BY i.""itemname"";");

                await using var cmd = new NpgsqlCommand(sqlBuilder.ToString(), con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@TenantId", tenantId);
                cmd.Parameters.AddWithValue("@IndentDate", DateTime.Today);
                cmd.Parameters.AddWithValue("@ProductionId", (object?)productionId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@PType", dbType);
                cmd.Parameters.AddWithValue("@TemplateId", (object?)finalTemplateId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@DemandId", (object?)activeDemandId ?? DBNull.Value);
                if (categoryId.HasValue && categoryId.Value > 0) cmd.Parameters.AddWithValue("@CategoryId", categoryId.Value);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var itmId = reader.GetInt32(reader.GetOrdinal("itemid"));
                    var itmName = reader.GetString(reader.GetOrdinal("itemname"));
                    var suggQty = reader.GetDecimal(reader.GetOrdinal("SuggestedQty"));
                    var buffQty = reader.GetDecimal(reader.GetOrdinal("BufferQty"));
                    var itemMinQty = reader.GetDecimal(reader.GetOrdinal("ItemMinQty"));
                    var brStock = reader.GetDecimal(reader.GetOrdinal("BranchStock"));
                    var calcQty = 0m;
                    if (suggQty > 0)
                    {
                        if (brStock < suggQty)
                        {
                            calcQty = suggQty;
                        }
                    }
                    else
                    {
                        if (brStock <= itemMinQty)
                        {
                            calcQty = Math.Max(0, buffQty - brStock);
                        }
                    }

                    var sourceDemandId = reader.IsDBNull(reader.GetOrdinal("SourceDemandId")) ? (int?)null : reader.GetInt32(reader.GetOrdinal("SourceDemandId"));

                    if (sourceDemandId.HasValue)
                    {
                        _logger.LogInformation("DailyStockRequest FETCH [DEMAND {DemandId}] - Item: {ItemName} (ID: {ItemId}), Qty: {Qty}", 
                            sourceDemandId.Value, itmName, itmId, suggQty);
                    }
                    else if (suggQty > 0)
                    {
                        _logger.LogInformation("DailyStockRequest FETCH [TEMPLATE {TemplateId}] - Item: {ItemName} (ID: {ItemId}), Qty: {Qty}", 
                            finalTemplateId, itmName, itmId, suggQty);
                    }

                    Items.Add(new StockRequestItem
                    {
                        CategoryId = reader.GetInt32(reader.GetOrdinal("categoryid")),
                        ItemId = itmId,
                        Category = reader.GetString(reader.GetOrdinal("category")),
                        Item = itmName,
                        AvailableQty = reader.GetDecimal(reader.GetOrdinal("AvailableQty")),
                        BranchStock = brStock,
                        BufferQty = buffQty,
                        SuggestedQty = suggQty,
                        Qty = calcQty,
                        Unit = reader.GetString(reader.GetOrdinal("Unit")),
                        DelayDays = reader.GetInt32(reader.GetOrdinal("DelayDays")),
                        MinOrderQty = reader.GetDecimal(reader.GetOrdinal("MinOrderQty"))
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading items initial."); }
        }
        // --- HANDLER FOR THE "Send Request" BUTTON ---
        public async Task<JsonResult> OnPostSubmitRequestAsync()
        {
            if (!await _permissionService.CanAddAsync(User, "/DailyStockRequest_Sales"))
            {
                return new JsonResult(new { success = false, message = "Access Denied: You do not have permission to submit requests." });
            }

            // 1. --- Basic Validation ---
            var companyId = GetCompanyId();
            var tenantId = _tenantAccessor.Current?.Id;

            if (RequestItems == null || !RequestItems.Any())
            {
                return new JsonResult(new { success = false, message = "No items in the request." });
            }

            if (tenantId == null || tenantId == Guid.Empty)
            {
                return new JsonResult(new { success = false, message = "Could not identify tenant (branch)." });
            }

            // --- VALIDATION: Check for "Order By" ---
            if (string.IsNullOrWhiteSpace(OrderBy))
            {
                return new JsonResult(new { success = false, message = "Order By (Employee Name) is required." });
            }

            // 2. --- Database Connection ---
            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            // Stock check validation removed as per request

            await using var transaction = await con.BeginTransactionAsync();

            try
            {
                // 3. --- Calculate TotalQty & Format Time ---
                decimal totalQtySum = RequestItems.Sum(item => item.Qty);
                string requestEntryTime = DateTime.Now.ToString("hh:mm tt");

                // 4. --- Fetch Branch Name from tblbranchmaster ---
                string branchCode = "Unknown"; // Default (holds BranchName now)
                Guid? productionId = null;
                Guid? icingId = null;

                // Fetch BranchName, ProductionId and IcingId
                const string branchSql = @"
                    SELECT ""BranchName"", productionid, icingid FROM public.tblbranchmaster 
                    WHERE ""TenantId"" = @TenantId 
                    LIMIT 1;";

                await using (var cmd = new NpgsqlCommand(branchSql, con, transaction))
                {
                    cmd.Parameters.AddWithValue("@TenantId", tenantId.Value);

                    await using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        if (await reader.ReadAsync())
                        {
                            branchCode = reader.GetString(reader.GetOrdinal("BranchName"));
                            
                            if (!reader.IsDBNull(reader.GetOrdinal("productionid")))
                            {
                                productionId = reader.GetGuid(reader.GetOrdinal("productionid"));
                            }
                            if (!reader.IsDBNull(reader.GetOrdinal("icingid")))
                            {
                                icingId = reader.GetGuid(reader.GetOrdinal("icingid"));
                            }
                        }
                    }
                }

                // Use selected target production/icing unit if available; otherwise fall back to default based on type
                if (TargetProductionId.HasValue && TargetProductionId.Value != Guid.Empty)
                {
                    productionId = TargetProductionId.Value;
                }
                else if (ProductionType == "2") // Icing
                {
                    productionId = icingId ?? productionId;
                }

                // Determine Table Names (Unified Table for both Production and Icing)
                // We now store everything in tblpurchaserequest / tbltranspurchaserequest
                string headerTable = "public.tblpurchaserequest";
                string detailTable = "public.tbltranspurchaserequest";

                // Differentiation: 'P' for Production, 'I' for Icing
                string prodBranchValue = (ProductionType == "2") ? "I" : "P";
                
                // 5. --- Insert the Header Record ---
                string headerSql = $@"
                    INSERT INTO {headerTable} 
                    (
                        requestno, requestdate, totalqty, status, iscancel, isaccepted, 
                        ""CompanyId"", ""TenantId"", 
                        requestby, prodbranch, entrytime,
                        requestentrytime, branch, productionid
                    )
                    VALUES 
                    (
                        @RequestNo, @RequestDate, @TotalQty, @Status, 0, 0, 
                        @CompanyId, @TenantId, 
                        @RequestBy, @ProdBranch, NOW(),
                        @RequestEntryTime, @BranchCode, @ProductionId
                    );";

                await using (var cmd = new NpgsqlCommand(headerSql, con, transaction))
                {
                    cmd.Parameters.AddWithValue("@RequestNo", ReqNo);
                    cmd.Parameters.AddWithValue("@RequestDate", ReqDate);
                    cmd.Parameters.AddWithValue("@TotalQty", totalQtySum.ToString());
                    cmd.Parameters.AddWithValue("@Status", "Pending");
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    cmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
                    cmd.Parameters.AddWithValue("@RequestBy", OrderBy);
                    cmd.Parameters.AddWithValue("@ProdBranch", prodBranchValue); // 'P' or 'I'
                    cmd.Parameters.AddWithValue("@RequestEntryTime", requestEntryTime);
                    cmd.Parameters.AddWithValue("@BranchCode", branchCode);
                    cmd.Parameters.AddWithValue("@ProductionId", productionId.HasValue ? (object)productionId.Value : DBNull.Value);

                    await cmd.ExecuteNonQueryAsync();
                }

                // 6. --- Insert the Detail Records ---
                string detailSql = $@"
                    INSERT INTO {detailTable}
                    (
                        requestid, categoryid, itemid, units, 
                        received_qty, order_qty, ""TenantId"", 
                        istransfer, orderdate, delaydate, ""CompanyId""
                    )
                    VALUES
                    (
                        @RequestId, @CategoryId, @ItemId, @Units,
                        0, @OrderQty, @TenantId,
                        0, @OrderDate, @DelayDate, @CompanyId
                    );";

                foreach (var item in RequestItems)
                {
                    DateTime delayDate = ReqDate.AddDays(item.DelayDays);

                    await using (var cmd = new NpgsqlCommand(detailSql, con, transaction))
                    {
                        cmd.Parameters.AddWithValue("@RequestId", ReqNo); 

                        cmd.Parameters.AddWithValue("@CategoryId", item.CategoryId);
                        cmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        cmd.Parameters.AddWithValue("@Units", item.Unit);
                        cmd.Parameters.AddWithValue("@OrderQty", item.Qty);
                        cmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
                        cmd.Parameters.AddWithValue("@OrderDate", ReqDate);
                        cmd.Parameters.AddWithValue("@DelayDate", delayDate);
                        cmd.Parameters.AddWithValue("@CompanyId", companyId);

                        await cmd.ExecuteNonQueryAsync();
                    }
                }

                // 7. --- Commit Transaction ---
                await transaction.CommitAsync();

                _logger.LogInformation($"Successfully submitted stock request (No: {ReqNo}) with {RequestItems.Count} items. BranchCode: {branchCode}. Type: {prodBranchValue}");
                return new JsonResult(new { success = true, message = "Request sent successfully!" });
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                _logger.LogError(ex, "Error submitting stock request.");
                return new JsonResult(new { success = false, message = "An error occurred on the server." });
            }
        }

        private async Task LoadRecentRequestsAsync()
        {
            RecentRequests.Clear();
            var tenantId = GetTenantId();
            if (tenantId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                var sql = new StringBuilder(@"
                    SELECT requestno, requestdate, totalqty, status, requestby, branch, prodbranch
                    FROM public.tblpurchaserequest
                    WHERE ""TenantId"" = @TenantId
                      AND requestdate >= @FromDate AND requestdate <= @ToDate");

                if (!string.IsNullOrEmpty(FilterStatus)) sql.Append(" AND status = @Status");
                if (!string.IsNullOrEmpty(FilterReqNo)) sql.Append(" AND requestno ILIKE @ReqNo");

                sql.Append(" ORDER BY requestdate DESC, requestno DESC LIMIT 100");

                await using var cmd = new NpgsqlCommand(sql.ToString(), con);
                cmd.Parameters.AddWithValue("@TenantId", tenantId);
                cmd.Parameters.AddWithValue("@FromDate", FilterFromDate);
                cmd.Parameters.AddWithValue("@ToDate", FilterToDate);

                if (!string.IsNullOrEmpty(FilterStatus)) cmd.Parameters.AddWithValue("@Status", FilterStatus);
                if (!string.IsNullOrEmpty(FilterReqNo)) cmd.Parameters.AddWithValue("@ReqNo", $"%{FilterReqNo}%");

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    RecentRequests.Add(new StockRequestRow
                    {
                        RequestNo = reader.GetString(0),
                        RequestDate = reader.GetDateTime(1),
                        TotalQty = decimal.TryParse(reader.GetString(2), out var q) ? q : 0,
                        Status = reader.IsDBNull(3) ? "" : reader.GetString(3),
                        RequestBy = reader.IsDBNull(4) ? "" : reader.GetString(4),
                        BranchName = reader.IsDBNull(5) ? "" : reader.GetString(5),
                        ProdBranch = reader.IsDBNull(6) ? "" : reader.GetString(6)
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
                    SELECT t.requestid, i.""itemname"", c.""category"", t.order_qty, t.units
                    FROM public.tbltranspurchaserequest t
                    JOIN public.tblitems i ON t.itemid = i.""itemid""
                    JOIN public.tblcategory c ON t.categoryid = c.""categoryid""
                    WHERE t.requestid = @RequestId AND t.""TenantId"" = @TenantId
                    ORDER BY c.""category"", i.""itemname"";";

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