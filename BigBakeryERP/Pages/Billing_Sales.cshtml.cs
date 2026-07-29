using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Npgsql;
using BigBakeryERP.Models;
using System.Collections.Generic;
using System.Threading.Tasks;
using System;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using System.Text.Json;
using System.Linq;
using System.Globalization;
using BigBakeryERP.Api.Services;
using NpgsqlTypes;
using BigBakeryERP.Services;

namespace BigBakeryERP.Pages
{
    public class BillingModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<BillingModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;

        private readonly RedisCacheService _redisCache;
        private readonly IPermissionService _permissionService;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly IConfiguration _configuration;
        private readonly ILoggerFactory _loggerFactory;

        public BillingModel(IConfiguration configuration, ILogger<BillingModel> logger, ITenantAccessor tenantAccessor, RedisCacheService redisCache, IPermissionService permissionService, IHttpClientFactory httpClientFactory, ILoggerFactory loggerFactory)
        {
            _conn = configuration.GetConnectionString("MainDb")
                ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _redisCache = redisCache;
            _permissionService = permissionService;
            _httpClientFactory = httpClientFactory;
            _configuration = configuration;
            _loggerFactory = loggerFactory;
        }

        public List<Categorymaster> Categories { get; set; } = new();
        public List<ItemData> Items { get; set; } = new();
        public List<SalesTypeMaster> SalesTypes { get; set; } = new();
        public List<PaymentMode> PaymentModes { get; set; } = new();
        public List<Attender> AttenderList { get; set; } = new();
        public string SelectedCategory { get; set; } = string.Empty;
        public string ErrorMessage { get; set; } = string.Empty;
        public bool CanAdd { get; set; } = false;
        public string CompanyId { get; set; }
        public string TenantId { get; set; }
        public bool IsBillingDisabled { get; set; } = false; // New property

        [BindProperty]
        public Billing Billing { get; set; } = new();

        [BindProperty]
        public List<TransSales> TransSales { get; set; } = new();

        [BindProperty]
        public List<PaymentSplitDto> SplitPayments { get; set; } = new();

        public BranchSetting Settings { get; set; } = new();

        public class BranchSetting
        {
            public string BillGenerateCode { get; set; }
            public string TaxSplitUpSetting { get; set; }
            public string BillPrintWithLogo { get; set; }
            public string BakeryVersion { get; set; }
            public string BillGenerateSetting { get; set; }
            public string TaxTypeSetting { get; set; }
            public string RateTypeSetting { get; set; }
            public string QtyTypeSetting { get; set; }
            public string PosSalesSetting { get; set; }
            public string MakeRoundoffSetting { get; set; }
            public string AutoQtyFillSetting { get; set; }
            public string PosAttenderCheck { get; set; }
            public string PosPrintBillSetting { get; set; }
            public string OrderFromBookNoCheck { get; set; }
            public string DayCloseTimeSetting { get; set; }
            public string ItemTransferWithTray { get; set; }
            public string PurchaseOrderRights { get; set; }
            public string IsBatchWiseProduction { get; set; }
            public string AdvanceOrderSetting { get; set; }
            public string InputType { get; set; }
            public string ProductionApproval { get; set; }
            public string ItemOrderBy { get; set; }
            public string CheckInternet { get; set; }
            public string MobileNoMandatory { get; set; }
            public string CurrencyType { get; set; }
            public decimal DiscountPercentage { get; set; }
            public int MrpOption { get; set; } = 1;
            public string DiscountCode { get; set; }
            public decimal DiscountLimit { get; set; }
            public string CancelCode { get; set; }
        }

        public class HeldBillDto
        {
            public string Id { get; set; } = Guid.NewGuid().ToString();
            public DateTime HeldAt { get; set; } = DateTime.Now;
            public Billing Billing { get; set; } = new();
            public List<TransSales> Items { get; set; } = new();
            public string CustomerInfo { get; set; } = ""; // Summary for list
        }

        public async Task<IActionResult> OnPostHoldBillAsync([FromBody] HeldBillDto request)
        {
            try
            {
                var companyId = GetCompanyId();
                var tenantId = _tenantAccessor.Current?.Id;
                if (tenantId == null) return new JsonResult(new { success = false, message = "Session Expired" });

                string redisKey = $"held_bills:{companyId}:{tenantId}";
                var heldBills = await _redisCache.GetAsync<List<HeldBillDto>>(redisKey) ?? new List<HeldBillDto>();
                
                request.HeldAt = DateTime.Now;
                request.CustomerInfo = $"{request.Billing.CustomerName} ({request.Billing.MobileNo}) - {request.Items.Count} Items";
                heldBills.Add(request);

                await _redisCache.SetAsync(redisKey, heldBills, sliding: TimeSpan.FromDays(1));
                return new JsonResult(new { success = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error holding bill");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        public async Task<IActionResult> OnGetHeldBillsAsync()
        {
            var companyId = GetCompanyId();
            var tenantId = _tenantAccessor.Current?.Id;
            if (tenantId == null) return new JsonResult(new List<HeldBillDto>());

            string redisKey = $"held_bills:{companyId}:{tenantId}";
            var heldBills = await _redisCache.GetAsync<List<HeldBillDto>>(redisKey) ?? new List<HeldBillDto>();
            
            return new JsonResult(heldBills.OrderByDescending(x => x.HeldAt));
        }

        public async Task<IActionResult> OnPostResumeBillAsync(string id)
        {
            try
            {
                var companyId = GetCompanyId();
                var tenantId = _tenantAccessor.Current?.Id;
                if (tenantId == null) return new JsonResult(new { success = false });

                string redisKey = $"held_bills:{companyId}:{tenantId}";
                var heldBills = await _redisCache.GetAsync<List<HeldBillDto>>(redisKey) ?? new List<HeldBillDto>();
                
                var bill = heldBills.FirstOrDefault(x => x.Id == id);
                if (bill != null)
                {
                    heldBills.Remove(bill);
                    await _redisCache.SetAsync(redisKey, heldBills, sliding: TimeSpan.FromDays(1));
                    return new JsonResult(new { success = true, data = bill });
                }
                return new JsonResult(new { success = false, message = "Bill not found" });
            }
            catch (Exception ex)
            {
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        private Guid GetCompanyId()
        {
            var tenant = _tenantAccessor.Current;
            if (tenant != null)
            {
                return tenant.CompanyId;
            }
            _logger.LogWarning("Could not get tenant from ITenantAccessor.");
            return Guid.Empty;
        }

        // --- NEW METHOD: Get Next Bill Number (Per Branch and normal/online status) ---
        private async Task<string> GetNextBillNoAsync(bool isNormal)
        {
            var companyId = GetCompanyId();
            var tenantId = _tenantAccessor.Current?.Id;

            // If we can't identify the branch/company, default to 1
            if (companyId == Guid.Empty || tenantId == null) return "1";

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            // This query finds the highest bill number FOR THIS BRANCH specifically, separating by isnormal
            const string sql = @"
                SELECT COALESCE(MAX(CAST(""billno"" AS INTEGER)), 0) + 1 
                FROM public.tblsales 
                WHERE ""CompanyId"" = @CompanyId 
                  AND ""TenantId"" = @TenantId
                  AND ""isnormal"" = @IsNormal;
            ";

            await using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@CompanyId", companyId);
            cmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
            cmd.Parameters.AddWithValue("@IsNormal", isNormal);

            var result = await cmd.ExecuteScalarAsync();
            return result?.ToString() ?? "1";
        }

        public async Task<IActionResult> OnGetNextBillNoAsync(bool isNormal)
        {
            var nextBillNo = await GetNextBillNoAsync(isNormal);
            return new JsonResult(new { nextBillNo });
        }

        public async Task<IActionResult> OnGetAsync(int? categoryId = null)
        {
            _logger.LogInformation("Billing OnGetAsync called.");

            try {
                using var conn = new NpgsqlConnection(_conn);
                await conn.OpenAsync();
                await new NpgsqlCommand(@"
                    ALTER TABLE public.tblbranchsetting ADD COLUMN IF NOT EXISTS mrp_option INTEGER DEFAULT 1;
                    ALTER TABLE public.tblitems ADD COLUMN IF NOT EXISTS mrpprice2 NUMERIC(18,2) DEFAULT 0;
                    ALTER TABLE public.tblitems ADD COLUMN IF NOT EXISTS rate2 NUMERIC(18,2) DEFAULT 0;
                ", conn).ExecuteNonQueryAsync();
            } catch { }

            if (!await _permissionService.CanViewAsync(User, "/Billing_Sales"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/Billing_Sales");

            var tenantIdGuid = _tenantAccessor.Current?.Id;
            if (tenantIdGuid != null)
            {
                // Check Yesterday's Settlement (Hardcoded to 12 AM / DateTime.Today)
                var yesterday = DateTime.Today.AddDays(-1);
                if (!await IsSettledAsync(yesterday, tenantIdGuid.Value))
                {
                    TempData["ErrorMessage"] = $"Yesterday's Final Settlement ({yesterday:dd-MMM-yyyy}) is not yet completed. Please complete it before proceeding with today's billing.";
                    return RedirectToPage("/FinalSettlement_Sales", new { BusinessDate = yesterday.ToString("yyyy-MM-dd") });
                }
                else if (TempData.ContainsKey("ErrorMessage") && TempData.Peek("ErrorMessage")?.ToString()?.Contains("Yesterday's Final Settlement") == true)
                {
                    // Clear the message if it exists in TempData from a previous redirect, now that it's settled
                    TempData.Remove("ErrorMessage");
                }

                // Check Today's Settlement
                var today = DateTime.Today;
                if (await IsSettledAsync(today, tenantIdGuid.Value))
                {
                    ErrorMessage = $"Today's Final Settlement ({today:dd-MMM-yyyy}) is already completed. You cannot create new bills for today.";
                    IsBillingDisabled = true; // Disable billing functionality
                }

            }



            var tenant = _tenantAccessor.Current;
            if (tenant != null)
            {
                CompanyId = tenant.CompanyId.ToString();
                TenantId = tenant.Id.ToString();
            }

            // 1. Initialize Billing object with Date AND Next Bill No
            Billing = new Billing
            {
                BillDate = DateTime.Now,
                BillNo = await GetNextBillNoAsync(true) 
            };

            TransSales = new List<TransSales>();

            await LoadCategories();
            await LoadSalesTypes();
            await LoadPaymentModes();
            await LoadAttenders();
            await LoadBranchSettings();

            var directType = SalesTypes.FirstOrDefault(s => s.SalesType.Equals("Direct", StringComparison.OrdinalIgnoreCase));
            if (directType != null) Billing.SalesTypeId = directType.SalesTypeId;

            var cashMode = PaymentModes.FirstOrDefault(p => p.PaymentModeName.Equals("Cash", StringComparison.OrdinalIgnoreCase));
            if (cashMode != null) Billing.IPayMode = cashMode.PaymentId;

            if (categoryId.HasValue)
            {
                SelectedCategory = categoryId.Value.ToString();
                await LoadItems(categoryId);
            }
            else
            {
                Items.Clear();
            }

            // ... (previous code)

            // Assign TempData message to Model.ErrorMessage for display
            if (TempData.ContainsKey("ErrorMessage"))
            {
                ErrorMessage = TempData["ErrorMessage"] as string;
            }

            return Page();
        }

        private async Task LoadBranchSettings()
        {
            var tenantId = _tenantAccessor.Current?.Id;
            if (tenantId == null) return;

            await using var conn = new NpgsqlConnection(_conn);
            await conn.OpenAsync();
            var sql = "SELECT * FROM tblbranchsetting WHERE tenantid = @TenantId";
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("TenantId", tenantId.Value);
            await using var reader = await cmd.ExecuteReaderAsync();
            if (await reader.ReadAsync())
            {
                Settings.BillGenerateCode = reader["billgeneratecode"] as string;
                Settings.TaxSplitUpSetting = reader["taxsplitupsetting"] as string;
                Settings.BillPrintWithLogo = reader["billprintwithlogo"] as string;
                Settings.BakeryVersion = reader["bakeryversion"] as string;
                Settings.BillGenerateSetting = reader["billgeneratesetting"] as string;
                Settings.TaxTypeSetting = reader["taxtypesetting"] as string;
                Settings.RateTypeSetting = reader["ratetypesetting"] as string;
                Settings.QtyTypeSetting = reader["qtytypesetting"] as string;
                Settings.PosSalesSetting = reader["possalessetting"] as string;
                Settings.MakeRoundoffSetting = reader["makeroundoffsetting"] as string;
                Settings.AutoQtyFillSetting = reader["autoqtyfillsetting"] as string;
                Settings.PosAttenderCheck = reader["posattendercheck"] as string;
                Settings.PosPrintBillSetting = reader["posprintbillsetting"] as string;
                Settings.OrderFromBookNoCheck = reader["orderfrombooknocheck"] as string;
                Settings.DayCloseTimeSetting = reader["dayclosetimesetting"] as string;
                Settings.ItemTransferWithTray = reader["itemtransferwithtray"] as string;
                Settings.PurchaseOrderRights = reader["purchaseorderrights"] as string;
                Settings.IsBatchWiseProduction = reader["isbatchwiseproduction"] as string;
                Settings.AdvanceOrderSetting = reader["advanceordersetting"] as string;
                Settings.InputType = reader["inputtype"] as string;
                Settings.ProductionApproval = reader["productionapproval"] as string;
                Settings.ItemOrderBy = reader["itemorderby"] as string;
                Settings.CheckInternet = reader["checkinternet"] as string;
                Settings.MobileNoMandatory = reader["mobilenomandatory"] as string;
                Settings.CurrencyType = (reader["currencytype"] as string) ?? "INR";
                if (reader["discount_percentage"] != DBNull.Value)
                {
                    Settings.DiscountPercentage = Convert.ToDecimal(reader["discount_percentage"]);
                }
                if (reader.GetColumnSchema().Any(c => c.ColumnName == "mrp_option") && reader["mrp_option"] != DBNull.Value)
                {
                    Settings.MrpOption = Convert.ToInt32(reader["mrp_option"]);
                }
                else
                {
                    Settings.MrpOption = 1;
                }
                if (reader.GetColumnSchema().Any(c => c.ColumnName == "discountcode") && reader["discountcode"] != DBNull.Value)
                {
                    Settings.DiscountCode = reader["discountcode"] as string;
                }
                if (reader.GetColumnSchema().Any(c => c.ColumnName == "discount_limit") && reader["discount_limit"] != DBNull.Value)
                {
                    Settings.DiscountLimit = Convert.ToDecimal(reader["discount_limit"]);
                }
                else
                {
                    Settings.DiscountLimit = 100;
                }
                if (reader.GetColumnSchema().Any(c => c.ColumnName == "cancelcode") && reader["cancelcode"] != DBNull.Value)
                {
                    Settings.CancelCode = reader["cancelcode"] as string;
                }
            }
        }

        public async Task<IActionResult> OnPostCancelBillAsync(string billNo, string authCode)
        {
            var companyId = GetCompanyId();
            var tenantId = _tenantAccessor.Current?.Id;

            if (companyId == Guid.Empty || tenantId == null)
            {
                return new JsonResult(new { success = false, message = "Invalid session." });
            }

            if (string.IsNullOrWhiteSpace(billNo))
            {
                return new JsonResult(new { success = false, message = "Bill number is required." });
            }

            try
            {
                await LoadBranchSettings();

                // Validate manager password if configured
                var savedCode = Settings.CancelCode;
                if (!string.IsNullOrEmpty(savedCode) && !string.Equals(savedCode.Trim(), authCode?.Trim()))
                {
                    return new JsonResult(new { success = false, message = "Incorrect manager password for cancellation." });
                }

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Check bill info
                const string selectSql = @"SELECT salesid, status FROM tblsales WHERE billno = @BillNo AND ""TenantId"" = @TenantId AND ""CompanyId"" = @CompanyId";
                int salesId = 0;
                string status = string.Empty;

                await using (var selectCmd = new NpgsqlCommand(selectSql, con))
                {
                    selectCmd.Parameters.AddWithValue("@BillNo", billNo);
                    selectCmd.Parameters.AddWithValue("@TenantId", tenantId);
                    selectCmd.Parameters.AddWithValue("@CompanyId", companyId);

                    await using var reader = await selectCmd.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        salesId = reader.GetInt32(0);
                        status = reader.IsDBNull(1) ? "" : reader.GetString(1);
                    }
                }

                if (salesId == 0)
                {
                    return new JsonResult(new { success = false, message = "Bill not found." });
                }

                if (status == "Cancelled")
                {
                    return new JsonResult(new { success = false, message = "Bill is already cancelled." });
                }

                // Load items to restore stock
                var itemsToRestore = new List<(int ItemId, decimal Quantity)>();
                const string selectItemsSql = @"SELECT itemid, quantity FROM tbltranssales WHERE salesid = @SalesId";
                await using (var selectItemsCmd = new NpgsqlCommand(selectItemsSql, con))
                {
                    selectItemsCmd.Parameters.AddWithValue("@SalesId", salesId);
                    await using var itemsReader = await selectItemsCmd.ExecuteReaderAsync();
                    while (await itemsReader.ReadAsync())
                    {
                        itemsToRestore.Add((itemsReader.GetInt32(0), itemsReader.GetDecimal(1)));
                    }
                }

                // Start transaction to update bill status and restore stock
                await using var trans = await con.BeginTransactionAsync();
                try
                {
                    // 1. Update bill status
                    const string updateSalesSql = @"
                        UPDATE tblsales 
                        SET status = 'Cancelled', 
                            cancelstatus = true, 
                            canceltime = @CancelTime
                        WHERE salesid = @SalesId";

                    await using (var updateSalesCmd = new NpgsqlCommand(updateSalesSql, con, trans))
                    {
                        updateSalesCmd.Parameters.AddWithValue("@SalesId", salesId);
                        updateSalesCmd.Parameters.AddWithValue("@CancelTime", DateTime.Now);
                        await updateSalesCmd.ExecuteNonQueryAsync();
                    }

                    // 2. Restore stock for each item (safely handles both VARCHAR and NUMERIC tblstock.quantity)
                    const string updateStockSql = @"
                        UPDATE public.tblstock 
                        SET quantity = CAST(CAST(COALESCE(NULLIF(quantity, ''), '0') AS NUMERIC) + @Qty AS VARCHAR)
                        WHERE itemid = @ItemId AND ""TenantId"" = @TenantId";

                    foreach (var item in itemsToRestore)
                    {
                        await using var updateStockCmd = new NpgsqlCommand(updateStockSql, con, trans);
                        updateStockCmd.Parameters.AddWithValue("@Qty", item.Quantity);
                        updateStockCmd.Parameters.AddWithValue("@ItemId", item.ItemId);
                        updateStockCmd.Parameters.AddWithValue("@TenantId", tenantId);
                        await updateStockCmd.ExecuteNonQueryAsync();
                    }

                    await trans.CommitAsync();
                }
                catch (Exception txEx)
                {
                    await trans.RollbackAsync();
                    throw;
                }

                return new JsonResult(new { success = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error cancelling bill {BillNo}", billNo);
                return new JsonResult(new { success = false, message = "Error occurred while cancelling bill: " + ex.Message });
            }
        }

        // 1. Get Items by Category (Updated with Stock)
        public async Task<IActionResult> OnGetItemsByCategoryAsync(int categoryId)
        {
            try
            {
                var companyId = GetCompanyId();
                var tenantId = _tenantAccessor.Current?.Id; // Get Branch ID

                if (companyId == Guid.Empty || tenantId == null)
                    return new JsonResult(new { error = "Invalid Session" });

                // REMOVED CACHING - Stock data should always be fresh
                var items = new List<object>();

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                int mrpOption = 1;
                var settingSql = "SELECT mrp_option FROM tblbranchsetting WHERE tenantid = @TenantId";
                using (var cmdSetting = new NpgsqlCommand(settingSql, con))
                {
                    cmdSetting.Parameters.AddWithValue("@TenantId", tenantId.Value);
                    var opt = await cmdSetting.ExecuteScalarAsync();
                    if (opt != null && opt != DBNull.Value) {
                        mrpOption = Convert.ToInt32(opt);
                    }
                }
                string mrpColumn = mrpOption == 2 ? "mrpprice2" : "mrpprice";

                string sql = $@"
                    SELECT 
                        i.""itemname"", 
                        COALESCE(i.""{mrpColumn}"", 0) AS ""Rate"", 
                        COALESCE(i.""categoryid"", 0) AS ""categoryid"", 
                        COALESCE(i.""itemid"", 0) AS ""itemid"", 
                        COALESCE(i.""subcategoryid"", 0) AS ""subCategoryId"", 
                        COALESCE(i.""taxrate"", 0) AS ""TaxRate"", 
                        COALESCE(c.""CatType"", '') AS ""CatType"",
                        COALESCE(CAST(s.quantity AS NUMERIC), 0) AS ""StockQty"",
                        COALESCE(i.""maintenancestock"", false) AS ""MaintenanceStock"",
                        COALESCE(i.""uom"", '') AS ""Uom""
                    FROM public.tblitems i
                    LEFT JOIN public.tblcategory c 
                      ON i.""categoryid"" = c.""categoryid"" AND i.""CompanyId"" = c.""CompanyId""
                    LEFT JOIN public.tblstock s
                      ON i.""itemid"" = s.itemid AND s.""TenantId"" = @TenantId
                    WHERE i.""CompanyId"" = @CompanyId 
                      AND i.""categoryid"" = @CategoryId
                      AND COALESCE(i.""isactive"", true) = true
                      AND (COALESCE(i.""maintenancestock"", false) = false OR COALESCE(CAST(s.quantity AS NUMERIC), 0) > 0)
                    ORDER BY i.""itemname"";";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@TenantId", tenantId);
                cmd.Parameters.AddWithValue("@CategoryId", categoryId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    items.Add(new
                    {
                        itemName = reader["itemname"]?.ToString() ?? "",
                        rate = reader["Rate"] != DBNull.Value ? Convert.ToDecimal(reader["Rate"]) : 0,
                        categoryId = reader["categoryid"] != DBNull.Value ? Convert.ToInt32(reader["categoryid"]) : 0,
                        itemId = reader["itemid"] != DBNull.Value ? Convert.ToInt32(reader["itemid"]) : 0,
                        subCategoryId = reader["subCategoryId"] != DBNull.Value ? Convert.ToInt32(reader["subCategoryId"]) : 0,
                        taxRate = reader["TaxRate"] != DBNull.Value ? Convert.ToDecimal(reader["TaxRate"]) : 0,
                        catType = reader["CatType"]?.ToString() ?? "",
                        stockQty = reader["StockQty"] != DBNull.Value ? Convert.ToDecimal(reader["StockQty"]) : 0,
                        maintenanceStock = reader["MaintenanceStock"] != DBNull.Value && Convert.ToBoolean(reader["MaintenanceStock"]),
                        uom = reader["Uom"]?.ToString() ?? ""
                    });
                }

                return new JsonResult(items);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in OnGetItemsByCategoryAsync");
                return new JsonResult(new { error = "Failed to load items." });
            }
        }

        // 1.5. Get Subcategories by Category
        public async Task<IActionResult> OnGetSubCategoriesByCategoryAsync(int categoryId)
        {
            try
            {
                var companyId = GetCompanyId();
                if (companyId == Guid.Empty)
                    return new JsonResult(new { error = "Invalid Session" });

                var subcats = new List<object>();

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT ""SubCategoryId"", ""SubCategoryName"" 
                    FROM public.tblsubcategory 
                    WHERE ""CompanyId"" = @CompanyId 
                      AND ""CategoryId"" = @CategoryId 
                      AND ""IsActive"" = true
                    ORDER BY ""SubCategoryName"";";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@CategoryId", categoryId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    subcats.Add(new
                    {
                        subCategoryId = reader.GetInt32(0),
                        subCategoryName = reader.GetString(1)
                    });
                }

                return new JsonResult(subcats);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in OnGetSubCategoriesByCategoryAsync");
                return new JsonResult(new { error = "Failed to load subcategories." });
            }
        }

        // 1.6. Get Items by Subcategory
        public async Task<IActionResult> OnGetItemsBySubCategoryAsync(int subCategoryId)
        {
            try
            {
                var companyId = GetCompanyId();
                var tenantId = _tenantAccessor.Current?.Id;

                if (companyId == Guid.Empty || tenantId == null)
                    return new JsonResult(new { error = "Invalid Session" });

                var items = new List<object>();

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                int mrpOption = 1;
                var settingSql = "SELECT mrp_option FROM tblbranchsetting WHERE tenantid = @TenantId";
                using (var cmdSetting = new NpgsqlCommand(settingSql, con))
                {
                    cmdSetting.Parameters.AddWithValue("@TenantId", tenantId.Value);
                    var opt = await cmdSetting.ExecuteScalarAsync();
                    if (opt != null && opt != DBNull.Value) {
                        mrpOption = Convert.ToInt32(opt);
                    }
                }
                string mrpColumn = mrpOption == 2 ? "mrpprice2" : "mrpprice";

                string sql = $@"
                    SELECT 
                        i.""itemname"", 
                        COALESCE(i.""{mrpColumn}"", 0) AS ""Rate"", 
                        COALESCE(i.""categoryid"", 0) AS ""categoryid"", 
                        COALESCE(i.""itemid"", 0) AS ""itemid"", 
                        COALESCE(i.""subcategoryid"", 0) AS ""subCategoryId"", 
                        COALESCE(i.""taxrate"", 0) AS ""TaxRate"", 
                        COALESCE(c.""CatType"", '') AS ""CatType"",
                        COALESCE(CAST(s.quantity AS NUMERIC), 0) AS ""StockQty"",
                        COALESCE(i.""maintenancestock"", false) AS ""MaintenanceStock"",
                        COALESCE(i.""uom"", '') AS ""Uom""
                    FROM public.tblitems i
                    LEFT JOIN public.tblcategory c 
                      ON i.""categoryid"" = c.""categoryid"" AND i.""CompanyId"" = c.""CompanyId""
                    LEFT JOIN public.tblstock s
                      ON i.""itemid"" = s.itemid AND s.""TenantId"" = @TenantId
                    WHERE i.""CompanyId"" = @CompanyId 
                      AND i.""subcategoryid"" = @SubCategoryId
                      AND COALESCE(i.""isactive"", true) = true
                      AND (COALESCE(i.""maintenancestock"", false) = false OR COALESCE(CAST(s.quantity AS NUMERIC), 0) > 0)
                    ORDER BY i.""itemname"";";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@TenantId", tenantId);
                cmd.Parameters.AddWithValue("@SubCategoryId", subCategoryId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    items.Add(new
                    {
                        itemName = reader["itemname"]?.ToString() ?? "",
                        rate = reader["Rate"] != DBNull.Value ? Convert.ToDecimal(reader["Rate"]) : 0,
                        categoryId = reader["categoryid"] != DBNull.Value ? Convert.ToInt32(reader["categoryid"]) : 0,
                        itemId = reader["itemid"] != DBNull.Value ? Convert.ToInt32(reader["itemid"]) : 0,
                        subCategoryId = reader["subCategoryId"] != DBNull.Value ? Convert.ToInt32(reader["subCategoryId"]) : 0,
                        taxRate = reader["TaxRate"] != DBNull.Value ? Convert.ToDecimal(reader["TaxRate"]) : 0,
                        catType = reader["CatType"]?.ToString() ?? "",
                        stockQty = reader["StockQty"] != DBNull.Value ? Convert.ToDecimal(reader["StockQty"]) : 0,
                        maintenanceStock = reader["MaintenanceStock"] != DBNull.Value && Convert.ToBoolean(reader["MaintenanceStock"]),
                        uom = reader["Uom"]?.ToString() ?? ""
                    });
                }

                return new JsonResult(items);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in OnGetItemsBySubCategoryAsync");
                return new JsonResult(new { error = "Failed to load items for subcategory." });
            }
        }

        // 2. Search Items (Updated with Stock)
        public async Task<IActionResult> OnGetSearchItemsAsync(string term)
        {
            try
            {
                var companyId = GetCompanyId();
                var tenantId = _tenantAccessor.Current?.Id;

                if (companyId == Guid.Empty || string.IsNullOrWhiteSpace(term) || tenantId == null)
                    return new JsonResult(new List<object>());

                var items = new List<object>();

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                int mrpOption = 1;
                var settingSql = "SELECT mrp_option FROM tblbranchsetting WHERE tenantid = @TenantId";
                using (var cmdSetting = new NpgsqlCommand(settingSql, con))
                {
                    cmdSetting.Parameters.AddWithValue("@TenantId", tenantId.Value);
                    var opt = await cmdSetting.ExecuteScalarAsync();
                    if (opt != null && opt != DBNull.Value) {
                        mrpOption = Convert.ToInt32(opt);
                    }
                }
                string mrpColumn = mrpOption == 2 ? "mrpprice2" : "mrpprice";

                string sql = $@"
                    SELECT 
                        i.""itemname"", 
                        COALESCE(i.""{mrpColumn}"", 0) AS ""Rate"", 
                        COALESCE(i.""categoryid"", 0) AS ""categoryid"", 
                        COALESCE(i.""itemid"", 0) AS ""itemid"", 
                        COALESCE(i.""subcategoryid"", 0) AS ""subCategoryId"", 
                        COALESCE(i.""taxrate"", 0) AS ""TaxRate"", 
                        COALESCE(c.""CatType"", '') AS ""CatType"",
                        COALESCE(CAST(s.quantity AS NUMERIC), 0) AS ""StockQty"",
                        COALESCE(i.""maintenancestock"", false) AS ""MaintenanceStock"",
                        COALESCE(i.""uom"", '') AS ""Uom""
                    FROM public.tblitems i
                    LEFT JOIN public.tblcategory c 
                      ON i.""categoryid"" = c.""categoryid"" AND i.""CompanyId"" = c.""CompanyId""
                    LEFT JOIN public.tblstock s
                      ON i.""itemid"" = s.itemid AND s.""TenantId"" = @TenantId
                    WHERE i.""CompanyId"" = @CompanyId
                      AND LOWER(i.""itemname"") LIKE LOWER(@Search)
                      AND COALESCE(i.""isactive"", true) = true
                      AND (COALESCE(i.""maintenancestock"", false) = false OR COALESCE(CAST(s.quantity AS NUMERIC), 0) > 0)
                    ORDER BY i.""itemname"";";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@TenantId", tenantId);

                await LoadBranchSettings();
                string searchTerm = Settings.PosSalesSetting == "Exact Match" ? term.Trim() : $"%{term.Trim()}%";
                cmd.Parameters.AddWithValue("@Search", searchTerm);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    items.Add(new
                    {
                        itemName = reader["itemname"]?.ToString() ?? "",
                        rate = reader["Rate"] != DBNull.Value ? Convert.ToDecimal(reader["Rate"]) : 0,
                        categoryId = reader["categoryid"] != DBNull.Value ? Convert.ToInt32(reader["categoryid"]) : 0,
                        itemId = reader["itemid"] != DBNull.Value ? Convert.ToInt32(reader["itemid"]) : 0,
                        subCategoryId = reader["subCategoryId"] != DBNull.Value ? Convert.ToInt32(reader["subCategoryId"]) : 0,
                        taxRate = reader["TaxRate"] != DBNull.Value ? Convert.ToDecimal(reader["TaxRate"]) : 0,
                        catType = reader["CatType"]?.ToString() ?? "",
                        stockQty = reader["StockQty"] != DBNull.Value ? Convert.ToDecimal(reader["StockQty"]) : 0,
                        maintenanceStock = reader["MaintenanceStock"] != DBNull.Value && Convert.ToBoolean(reader["MaintenanceStock"]),
                        uom = reader["Uom"]?.ToString() ?? ""
                    });
                }

                return new JsonResult(items);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in OnGetSearchItemsAsync");
                return new JsonResult(new { error = "Search failed." });
            }
        }

        // ================== OnPostAsync ==================
        public async Task<IActionResult> OnPostAsync(string submitAction)
        {
            _logger.LogInformation("OnPostAsync started for Billing Save.");

            if (!await _permissionService.CanAddAsync(User, "/Billing_Sales"))
            {
                return RedirectToPage("/AccessDenied");
            }

            try
            {
                var companyId = GetCompanyId();
                var tenantId = _tenantAccessor.Current?.Id;

                if (tenantId == null)
                {
                    ErrorMessage = "Error: Tenant not identified.";
                    await LoadCategories();
                    await LoadAttenders();
                    await LoadBranchSettings();
                    return Page();
                }

                // Server-side check for today's settlement before processing any bill
                var today = DateTime.Today;
                if (await IsSettledAsync(today, tenantId.Value))
                {
                    ErrorMessage = $"Today's Final Settlement ({today:dd-MMM-yyyy}) is already completed. You cannot create new bills for today.";
                    await LoadCategories(); // Reload necessary data for page display
                    await LoadAttenders();
                    await LoadBranchSettings();
                    IsBillingDisabled = true; // Ensure the flag is set for the returned page
                    return Page();
                }

                await LoadBranchSettings();

                // ========== STEP 1: MANUAL FORM BINDING ==========
                var form = Request.Form;

                // // Check if settlement is already done for this date
                // DateTime billDate = DateTime.TryParse(form["Billing.BillDate"], out var billBd) ? billBd : DateTime.Now;
                // if (await IsSettledAsync(billDate.Date, tenantId.Value))
                // {
                //     ErrorMessage = $"Settlement is already completed for {billDate:dd-MM-yyyy}. Cannot add billing.";
                //     await LoadCategories();
                //     await LoadAttenders();
                //     await LoadBranchSettings();
                //     return Page();
                // }

                var manualBilling = new Billing
                {
                    CompanyId = companyId,
                    TenantId = tenantId.Value,
                    // We initially grab BillNo from form, BUT we will overwrite it below
                    BillNo = form["Billing.BillNo"],
                    CustomerName = form["Billing.CustomerName"],
                    MobileNo = form["Billing.MobileNo"],
                    BillDate = DateTime.TryParse(form["Billing.BillDate"], out var bd) ? bd : DateTime.Now,
                    SalesTypeId = int.TryParse(form["Billing.SalesTypeId"], out var stid) ? stid : 0,
                    IPayMode = int.TryParse(form["Billing.IPayMode"], out var paymode) ? paymode : 0,
                    EmpId = int.TryParse(form["Billing.EmpId"], out var eid) ? eid : 0,
                    AttenderNameInput = form["Billing.AttenderNameInput"].ToString(),
                    AttId = int.TryParse(form["Billing.AttId"], out var attid) ? attid : null,
                    GstBill = form["Billing.GstBill"].ToString(),
                    OrderNo = form["Billing.OrderNo"].ToString(),
                    Discount = decimal.TryParse(form["Billing.Discount"], out var disc) ? disc : 0
                };

                // Enforce PosAttenderCheck
                if (Settings.PosAttenderCheck == "Yes" && (!manualBilling.AttId.HasValue || manualBilling.AttId == 0))
                {
                    ErrorMessage = "Attender is mandatory according to branch settings.";
                    await LoadCategories();
                    await LoadAttenders();
                    await LoadBranchSettings();
                    return Page();
                }

                // Enforce MobileNoMandatory
                if (Settings.MobileNoMandatory == "Yes" && string.IsNullOrWhiteSpace(manualBilling.MobileNo))
                {
                    ErrorMessage = "Mobile No is mandatory according to branch settings.";
                    await LoadCategories();
                    await LoadAttenders();
                    await LoadBranchSettings();
                    return Page();
                }

                var manualTransSales = new List<TransSales>();
                var transSalesKeys = form.Keys
                  .Where(k => k.StartsWith("TransSales["))
                  .Select(k => k.Split('[', ']')[1])
                  .Distinct();

                foreach (var index in transSalesKeys)
                {
                    var transSale = new TransSales
                    {
                        CompanyId = companyId,
                        TenantId = tenantId.Value
                    };
                    if (decimal.TryParse(form[$"TransSales[{index}].UnitPrice"], NumberStyles.Any, CultureInfo.InvariantCulture, out var unitPrice))
                        transSale.UnitPrice = unitPrice;
                    if (decimal.TryParse(form[$"TransSales[{index}].Quantity"], NumberStyles.Any, CultureInfo.InvariantCulture, out var qty))
                        transSale.Quantity = qty;
                    if (int.TryParse(form[$"TransSales[{index}].CategoryId"], out var catId))
                        transSale.CategoryId = catId;
                    if (int.TryParse(form[$"TransSales[{index}].ItemId"], out var itemId))
                        transSale.ItemId = itemId;
                    if (int.TryParse(form[$"TransSales[{index}].SubCategoryId"], out var subCatId))
                        transSale.SubCategoryId = subCatId;
                    if (decimal.TryParse(form[$"TransSales[{index}].Tax"], NumberStyles.Any, CultureInfo.InvariantCulture, out var tax))
                        transSale.Tax = tax;

                    transSale.CatType = form[$"TransSales[{index}].CatType"];
                    transSale.Amount = (transSale.UnitPrice ?? 0) * (transSale.Quantity ?? 0);
                    manualTransSales.Add(transSale);
                }

                if (manualTransSales == null || manualTransSales.Count == 0)
                {
                    ErrorMessage = "Please add at least one item to the bill before saving.";
                    await LoadCategories();
                    await LoadAttenders();
                    await LoadBranchSettings();
                    return Page();
                }

                // ========== STEP 2: CALCULATE TOTALS ==========
                decimal inclusiveTotal = manualTransSales.Sum(x => x.Amount ?? 0);
                decimal exclusiveTotal = manualTransSales.Sum(x => (x.Amount ?? 0) / (1 + (x.Tax ?? 0) / 100));
                decimal totalTax = inclusiveTotal - exclusiveTotal;

                exclusiveTotal = Math.Round(exclusiveTotal, 2);
                totalTax = Math.Round(totalTax, 2);
                inclusiveTotal = Math.Round(inclusiveTotal, 2);
                decimal cgst = Math.Round(totalTax / 2, 2);
                decimal sgst = totalTax - cgst;

                manualBilling.Total = inclusiveTotal;

                // Apply Roundoff Setting
                if (Settings.MakeRoundoffSetting == "Roundoff With Greater Than 0.50")
                {
                    manualBilling.Total = Math.Round(inclusiveTotal, MidpointRounding.AwayFromZero);
                }

                manualBilling.Tax = totalTax;
                manualBilling.NetAmount = exclusiveTotal;
                manualBilling.Cgst = cgst;
                manualBilling.Sgst = sgst;

                // Recalculate discount amount on server side using the submitted discount percentage
                decimal discountPercentage = decimal.TryParse(form["discountPercentage"], out var dp) ? dp : 0;

                // Server-side validation against configured branch discount limit
                decimal maxAllowedPer = Settings.DiscountLimit;
                if (discountPercentage > maxAllowedPer)
                {
                    ErrorMessage = $"Requested discount ({discountPercentage}%) exceeds the branch limit of {maxAllowedPer}%.";
                    await LoadCategories();
                    await LoadAttenders();
                    await LoadBranchSettings();
                    return Page();
                }

                decimal discountAmount = 0;
                if (discountPercentage > 0 && discountPercentage <= 100)
                {
                    discountAmount = Math.Round(inclusiveTotal * (discountPercentage / 100), 2);
                }
                
                manualBilling.Discount = discountAmount;
                manualBilling.Total = inclusiveTotal - discountAmount;

                // Apply Roundoff Setting after discount
                if (Settings.MakeRoundoffSetting == "Roundoff With Greater Than 0.50")
                {
                    manualBilling.Total = Math.Round(manualBilling.Total ?? 0, MidpointRounding.AwayFromZero);
                }

                manualBilling.CashPaid = manualBilling.Total ?? 0;
                manualBilling.Balance = 0;
                manualBilling.Status = "Active";

                // ========== STEP 3: INSERT (WITH BILL NO RE-CALCULATION) ==========
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Lookup Sales Type Name to determine if it is normal
                string salesTypeName = "";
                const string salesTypeQuery = @"SELECT ""salestype"" FROM public.tblsalestypemaster WHERE ""salestypeid"" = @SalesTypeId LIMIT 1;";
                await using (var salesTypeCmd = new NpgsqlCommand(salesTypeQuery, con))
                {
                    salesTypeCmd.Parameters.AddWithValue("@SalesTypeId", manualBilling.SalesTypeId);
                    var nameObj = await salesTypeCmd.ExecuteScalarAsync();
                    if (nameObj != null) salesTypeName = nameObj.ToString().Trim().ToLower();
                }

                bool isNormal = !(salesTypeName == "swiggy" || salesTypeName == "zomato" || salesTypeName == "blaackforest.com");
                manualBilling.IsNormal = isNormal;

                // Local Helper Function
                void AddParam(NpgsqlCommand cmd, string name, object? value, NpgsqlDbType? dbType = null)
                {
                    if (value == null || value == DBNull.Value || (value is string s && string.IsNullOrEmpty(s)))
                    {
                        if (dbType.HasValue) cmd.Parameters.Add(new NpgsqlParameter(name, dbType.Value) { Value = DBNull.Value });
                        else cmd.Parameters.AddWithValue(name, DBNull.Value);
                    }
                    else
                    {
                        if (dbType.HasValue) cmd.Parameters.Add(new NpgsqlParameter(name, dbType.Value) { Value = value });
                        else cmd.Parameters.AddWithValue(name, value);
                    }
                }

                await using var transaction = await con.BeginTransactionAsync();

                try
                {
                    // --- NEW LOGIC: Re-calculate BillNo INSIDE transaction ---
                    const string nextBillSql = @"
                        SELECT COALESCE(MAX(CAST(""billno"" AS INTEGER)), 0) + 1 
                        FROM public.tblsales 
                        WHERE ""CompanyId"" = @CompanyId 
                          AND ""TenantId"" = @TenantId
                          AND ""isnormal"" = @IsNormal;";

                    await using (var billCmd = new NpgsqlCommand(nextBillSql, con, transaction))
                    {
                        billCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        billCmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
                        billCmd.Parameters.AddWithValue("@IsNormal", isNormal);
                        var nextBillObj = await billCmd.ExecuteScalarAsync();

                        // Overwrite the BillNo object with the confirmed sequential number
                        manualBilling.BillNo = nextBillObj?.ToString() ?? "1";
                    }
                    // ---------------------------------------------------------

                    // --- Customer/Contact Logic ---
                    int? contactId = null;
                    const string contactSql = @"SELECT ""contactid"" FROM public.tblcontactmaster WHERE ""mobileno"" = @MobileNo AND ""TenantId"" = @TenantId LIMIT 1;";
                    await using (var contactCmd = new NpgsqlCommand(contactSql, con, transaction))
                    {
                        AddParam(contactCmd, "@MobileNo", manualBilling.MobileNo, NpgsqlDbType.Varchar);
                        AddParam(contactCmd, "@TenantId", tenantId.Value, NpgsqlDbType.Uuid);
                        var result = await contactCmd.ExecuteScalarAsync();
                        if (result != null && int.TryParse(result.ToString(), out var id)) contactId = id;
                    }

                    if (contactId == null && !string.IsNullOrWhiteSpace(manualBilling.MobileNo))
                    {
                        const string insertContactSql = @"INSERT INTO public.tblcontactmaster (""CompanyId"", ""TenantId"", ""customername"", ""mobileno"", ""isactive"" ,""gstno"", ""contacttypeid"") VALUES (@CompanyId, @TenantId, @CustomerName, @MobileNo, @IsActive , @GstNo, 1) RETURNING ""contactid"";";
                        await using (var insertContactCmd = new NpgsqlCommand(insertContactSql, con, transaction))
                        {
                            AddParam(insertContactCmd, "@CompanyId", companyId, NpgsqlDbType.Uuid);
                            AddParam(insertContactCmd, "@TenantId", tenantId.Value, NpgsqlDbType.Uuid);
                            AddParam(insertContactCmd, "@CustomerName", manualBilling.CustomerName, NpgsqlDbType.Varchar);
                            AddParam(insertContactCmd, "@MobileNo", manualBilling.MobileNo, NpgsqlDbType.Varchar);
                            AddParam(insertContactCmd, "@GstNo", manualBilling.GstBill, NpgsqlDbType.Varchar);
                            AddParam(insertContactCmd, "@IsActive", "Y", NpgsqlDbType.Varchar);
                            var newIdObj = await insertContactCmd.ExecuteScalarAsync();
                            if (newIdObj != null) contactId = Convert.ToInt32(newIdObj);
                        }
                    }
                    manualBilling.ContactId = contactId;

                    // --- Update customer GST number if contact already exists and new GST entered ---
                    if (contactId != null && !string.IsNullOrWhiteSpace(manualBilling.GstBill))
                    {
                        const string updateContactGstSql = @"UPDATE public.tblcontactmaster SET ""gstno"" = @GstNo WHERE ""contactid"" = @ContactId;";
                        await using (var updateContactCmd = new NpgsqlCommand(updateContactGstSql, con, transaction))
                        {
                            AddParam(updateContactCmd, "@GstNo", manualBilling.GstBill, NpgsqlDbType.Varchar);
                            AddParam(updateContactCmd, "@ContactId", contactId, NpgsqlDbType.Integer);
                            await updateContactCmd.ExecuteNonQueryAsync();
                        }
                    }

                    // --- Lookup Attender Name from AttId ---
                    if (manualBilling.AttId.HasValue && manualBilling.AttId.Value > 0)
                    {
                        const string attenderSql = @"SELECT ""name"" FROM ""tblattender"" WHERE ""attid"" = @AttId LIMIT 1;";
                        await using (var attenderCmd = new NpgsqlCommand(attenderSql, con, transaction))
                        {
                            attenderCmd.Parameters.AddWithValue("@AttId", manualBilling.AttId.Value);
                            var attenderName = await attenderCmd.ExecuteScalarAsync();
                            if (attenderName != null)
                            {
                                manualBilling.AttenderNameInput = attenderName.ToString();
                            }
                        }
                    }

                    // Calculate IsSplit
                    bool isSplit = (manualBilling.IPayMode == 0 && SplitPayments != null && SplitPayments.Count > 0);

                    // --- Insert into tblsales ---
                    const string insertSalesSql = @"
                        INSERT INTO tblsales (
                            ""CompanyId"", ""TenantId"", ""billno"", ""billdate"", ""contactid"",
                            ""total"", ""tax"", ""netamount"", ""discount"", ""cashpaid"", ""balance"",
                            ""customername"", ""mobileno"", ""status"", ""salestypeid"", ""ipaymode"",
                            ""empid"", ""stotal"", ""cgst"", ""sgst"", ""ordertakenby"", ""issplit"", ""attid"",
                            ""isnormal"", ""orderno""
                        )
                        VALUES (
                            @CompanyId, @TenantId, @BillNo, @BillDate, @ContactId,
                            @Total, @Tax, @NetAmount, @Discount, @CashPaid, @Balance,
                            @CustomerName, @MobileNo, @Status, @SalesTypeId, @IPayMode,
                            @EmpId, @STotal, @Cgst, @Sgst, @OrderTakenBy, @IsSplit, @AttId,
                            @IsNormal, @OrderNo
                        )
                        RETURNING ""salesid"";";

                    await using var insertSalesCmd = new NpgsqlCommand(insertSalesSql, con, transaction);
                    AddParam(insertSalesCmd, "@CompanyId", companyId, NpgsqlDbType.Uuid);
                    AddParam(insertSalesCmd, "@TenantId", tenantId.Value, NpgsqlDbType.Uuid);

                    // Uses the freshly calculated BillNo
                    AddParam(insertSalesCmd, "@BillNo", manualBilling.BillNo, NpgsqlDbType.Varchar);

                    AddParam(insertSalesCmd, "@BillDate", manualBilling.BillDate, NpgsqlDbType.Timestamp);
                    AddParam(insertSalesCmd, "@ContactId", (object?)manualBilling.ContactId ?? DBNull.Value, NpgsqlDbType.Integer);
                    AddParam(insertSalesCmd, "@Total", (object?)manualBilling.Total ?? DBNull.Value, NpgsqlDbType.Numeric);
                    AddParam(insertSalesCmd, "@Tax", (object?)manualBilling.Tax ?? DBNull.Value, NpgsqlDbType.Numeric);
                    AddParam(insertSalesCmd, "@NetAmount", (object?)manualBilling.NetAmount ?? DBNull.Value, NpgsqlDbType.Numeric);
                    AddParam(insertSalesCmd, "@Discount", (object?)manualBilling.Discount ?? DBNull.Value, NpgsqlDbType.Numeric);
                    AddParam(insertSalesCmd, "@CashPaid", (object?)manualBilling.CashPaid ?? DBNull.Value, NpgsqlDbType.Numeric);
                    AddParam(insertSalesCmd, "@Balance", (object?)manualBilling.Balance ?? DBNull.Value, NpgsqlDbType.Numeric);
                    AddParam(insertSalesCmd, "@CustomerName", manualBilling.CustomerName, NpgsqlDbType.Varchar);
                    AddParam(insertSalesCmd, "@MobileNo", manualBilling.MobileNo, NpgsqlDbType.Varchar);
                    AddParam(insertSalesCmd, "@Status", manualBilling.Status, NpgsqlDbType.Varchar);
                    AddParam(insertSalesCmd, "@SalesTypeId", manualBilling.SalesTypeId, NpgsqlDbType.Integer);
                    AddParam(insertSalesCmd, "@IPayMode", manualBilling.IPayMode, NpgsqlDbType.Integer);
                    AddParam(insertSalesCmd, "@EmpId", manualBilling.EmpId, NpgsqlDbType.Integer);
                    AddParam(insertSalesCmd, "@STotal", (object?)manualBilling.STotal ?? DBNull.Value, NpgsqlDbType.Numeric);
                    AddParam(insertSalesCmd, "@Cgst", (object?)manualBilling.Cgst ?? DBNull.Value, NpgsqlDbType.Numeric);
                    AddParam(insertSalesCmd, "@Sgst", (object?)manualBilling.Sgst ?? DBNull.Value, NpgsqlDbType.Numeric);
                    AddParam(insertSalesCmd, "@OrderTakenBy", manualBilling.AttenderNameInput, NpgsqlDbType.Varchar);
                    AddParam(insertSalesCmd, "@IsSplit", isSplit, NpgsqlDbType.Boolean);
                    AddParam(insertSalesCmd, "@AttId", (object?)manualBilling.AttId ?? DBNull.Value, NpgsqlDbType.Integer);
                    AddParam(insertSalesCmd, "@IsNormal", manualBilling.IsNormal, NpgsqlDbType.Boolean);
                    AddParam(insertSalesCmd, "@OrderNo", manualBilling.OrderNo, NpgsqlDbType.Varchar);

                    var salesIdObj = await insertSalesCmd.ExecuteScalarAsync();
                    if (salesIdObj == null) throw new InvalidOperationException("Failed to insert into tblsales.");
                    var salesId = Convert.ToInt32(salesIdObj);

                    // --- Insert into tbltranssales ---
                    const string insertTransSql = @"
                        INSERT INTO tbltranssales (
                            ""CompanyId"", ""TenantId"", ""salesid"", ""unitprice"", ""quantity"", ""amount"",
                            ""categoryid"", ""itemid"",""cattype"", ""tax""
                        )
                        VALUES (
                            @CompanyId, @TenantId, @SalesId, @UnitPrice, @Quantity, @Amount,
                            @CategoryId, @ItemId, @CatType, @Tax
                        );";

                    foreach (var ts in manualTransSales)
                    {
                        await using var insertTransCmd = new NpgsqlCommand(insertTransSql, con, transaction);
                        AddParam(insertTransCmd, "@CompanyId", companyId, NpgsqlDbType.Uuid);
                        AddParam(insertTransCmd, "@TenantId", tenantId.Value, NpgsqlDbType.Uuid);
                        AddParam(insertTransCmd, "@SalesId", salesId, NpgsqlDbType.Integer);
                        AddParam(insertTransCmd, "@UnitPrice", (object?)ts.UnitPrice ?? DBNull.Value, NpgsqlDbType.Numeric);
                        AddParam(insertTransCmd, "@Quantity", (object?)ts.Quantity ?? DBNull.Value, NpgsqlDbType.Numeric);
                        AddParam(insertTransCmd, "@Amount", (object?)ts.Amount ?? DBNull.Value, NpgsqlDbType.Numeric);
                        AddParam(insertTransCmd, "@CategoryId", (object?)ts.CategoryId ?? DBNull.Value, NpgsqlDbType.Integer);
                        AddParam(insertTransCmd, "@ItemId", (object?)ts.ItemId ?? DBNull.Value, NpgsqlDbType.Integer);
                        AddParam(insertTransCmd, "@CatType", (object?)ts.CatType ?? DBNull.Value, NpgsqlDbType.Varchar);
                        AddParam(insertTransCmd, "@Tax", (object?)ts.Tax ?? DBNull.Value, NpgsqlDbType.Numeric);
                        await insertTransCmd.ExecuteNonQueryAsync();

                        // --- STOCK UPDATE LOGIC ---
                        const string updateStockSql = @"
                            UPDATE public.tblstock 
                            SET ""quantity"" = CAST((CAST(COALESCE(NULLIF(""quantity"", ''), '0') AS NUMERIC) - @Quantity) AS VARCHAR)
                            WHERE ""itemid"" = @ItemId AND ""TenantId"" = @TenantId;";

                        await using var stockCmd = new NpgsqlCommand(updateStockSql, con, transaction);
                        AddParam(stockCmd, "@ItemId", (object?)ts.ItemId ?? DBNull.Value, NpgsqlDbType.Integer);
                        AddParam(stockCmd, "@TenantId", tenantId.Value, NpgsqlDbType.Uuid);
                        AddParam(stockCmd, "@Quantity", (object?)ts.Quantity ?? 0, NpgsqlDbType.Numeric);
                        await stockCmd.ExecuteNonQueryAsync();
                        // -----------------------------
                    }

                    // --- SPLIT PAYMENT LOGIC ---
                    if (manualBilling.IPayMode == 0 && SplitPayments != null && SplitPayments.Count > 0)
                    {
                        // Ensure totals match
                        decimal splitTotal = SplitPayments.Sum(s => s.Amount);
                        // Using NetAmount (exclusive total) or Total (inclusive)?
                        // Usually split matches the grand total (inclusive).
                        // Comparing with manualBilling.Total
                        
                        // We rely on frontend validation, but backend should be safe.
                        // However, since we are inside transaction, we just insert what we got.
                        // Ideally we should validate match.

                        const string insertSplitSql = @"
                            INSERT INTO public.tbltranspayment (salesid, paymentmodeid, amount, ""CompanyId"", ""TenantId"")
                            VALUES (@SalesId, @PaymentModeId, @Amount, @CompanyId, @TenantId);";

                        foreach(var split in SplitPayments)
                        {
                            await using var splitCmd = new NpgsqlCommand(insertSplitSql, con, transaction);
                            AddParam(splitCmd, "@SalesId", salesId, NpgsqlDbType.Integer);
                            AddParam(splitCmd, "@PaymentModeId", split.PaymentModeId, NpgsqlDbType.Integer);
                            AddParam(splitCmd, "@Amount", split.Amount, NpgsqlDbType.Numeric);
                            AddParam(splitCmd, "@CompanyId", companyId, NpgsqlDbType.Uuid);
                            AddParam(splitCmd, "@TenantId", tenantId.Value, NpgsqlDbType.Uuid);
                            await splitCmd.ExecuteNonQueryAsync();
                        }
                    }

                    await transaction.CommitAsync();
                    _logger.LogInformation("Billing saved successfully. SalesID: {SalesId}", salesId);

                    // Send WhatsApp Bill Invoice if customer mobile number is provided
                    if (!string.IsNullOrWhiteSpace(manualBilling.MobileNo))
                    {
                        var customerMob = manualBilling.MobileNo.Trim();
                        var customerName = manualBilling.CustomerName;
                        var currentSalesId = salesId.ToString();

                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                var msgController = new BigBakeryERP.Controllers.MessageController(
                                    _httpClientFactory, 
                                    _configuration, 
                                    _loggerFactory.CreateLogger<BigBakeryERP.Controllers.MessageController>()
                                );
                                await msgController.SendInvoiceMessage(new BigBakeryERP.Controllers.MessageController.SendInvoiceRequest
                                {
                                    Name = customerName,
                                    MobNum = customerMob,
                                    OrderId = currentSalesId,
                                    FileName = $"Invoice_{currentSalesId}.pdf"
                                });
                            }
                            catch (Exception ex)
                            {
                                _logger.LogError(ex, "Error sending background WhatsApp invoice for SalesID: {SalesId}", currentSalesId);
                            }
                        });
                    }

                    if (submitAction == "SaveAndKOT")
                    {
                        TempData["PrintKOT"] = true;
                        TempData["PrintBillId"] = salesId;
                    }
                    else if (submitAction == "SaveAndPrint")
                    {
                        TempData["PrintBillId"] = salesId;
                    }

                    return RedirectToPage("./Billing_Sales");
                }
                catch (Exception ex)
                {
                    await transaction.RollbackAsync();
                    _logger.LogError(ex, "Error inserting billing data");
                    ErrorMessage = "Error occurred while saving the bill.";
                    await LoadCategories();
                    await LoadAttenders();
                    return Page();
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in Billing OnPostAsync");
                ErrorMessage = "Error occurred while saving the bill.";
                await LoadCategories();
                await LoadAttenders();
                return Page();
            }
        }

        private async Task<bool> IsSettledAsync(DateTime date, Guid tenantId)
        {
            _logger.LogInformation("IsSettledAsync called for Date: {Date}, TenantId: {TenantId}", date.Date, tenantId);
            try
            {
                await using var conn = new NpgsqlConnection(_conn);
                await conn.OpenAsync();

                // 1. Check if settlement record exists
                const string sql = @"SELECT 1 FROM tblfinalsettlement WHERE settlementdate = @date AND ""TenantId"" = @tid LIMIT 1";
                await using (var cmd = new NpgsqlCommand(sql, conn))
                {
                    cmd.Parameters.AddWithValue("date", date.Date);
                    cmd.Parameters.AddWithValue("tid", tenantId);
                    var exists = await cmd.ExecuteScalarAsync() != null;
                    return exists;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error checking settlement status");
                return false;
            }
        }

        private async Task LoadCategories()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            string cacheKey = $"Categories_Full_{companyId}";
            var cachedCategories = await _redisCache.GetAsync<List<Categorymaster>>(cacheKey);

            if (cachedCategories != null)
            {
                Categories = cachedCategories.Where(c => c.IsActive != "N").OrderBy(c => c.Category).ToList();
                return;
            }

            var fullCategoriesList = new List<Categorymaster>();
            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            const string sql = @"SELECT ""categoryid"", ""category"", ""PrintCategory"", ""CatType"", ""IsActive"" 
                                  FROM tblcategory 
                                  WHERE ""CompanyId"" = @CompanyId 
                                  ORDER BY ""category"";";

            await using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@CompanyId", companyId);

            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                int ordCategoryId = reader.GetOrdinal("categoryid");
                int ordCategory = reader.GetOrdinal("category");
                int ordPrintCategory = reader.GetOrdinal("PrintCategory");
                int ordCatType = reader.GetOrdinal("CatType");
                int ordIsActive = reader.GetOrdinal("IsActive");

                fullCategoriesList.Add(new Categorymaster
                {
                    Categoryid = reader.IsDBNull(ordCategoryId) ? 0 : reader.GetInt32(ordCategoryId),
                    Category = reader.IsDBNull(ordCategory) ? null : reader.GetString(ordCategory),
                    PrintCategory = reader.IsDBNull(ordPrintCategory) ? null : reader.GetString(ordPrintCategory),
                    CatType = reader.IsDBNull(ordCatType) ? null : reader.GetString(ordCatType),
                    IsActive = reader.IsDBNull(ordIsActive) ? "Y" : reader.GetString(ordIsActive)
                });
            }
            await _redisCache.SetAsync(cacheKey, fullCategoriesList, TimeSpan.FromHours(1));

            Categories = fullCategoriesList.Where(c => c.IsActive != "N").OrderBy(c => c.Category).ToList();
        }

        private async Task LoadSalesTypes()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            string cacheKey = $"SalesTypes_{companyId}";
            var cachedSalesTypes = await _redisCache.GetAsync<List<SalesTypeMaster>>(cacheKey);

            if (cachedSalesTypes != null)
            {
                SalesTypes = cachedSalesTypes;
                return;
            }

            SalesTypes.Clear();
            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            const string sql = @"SELECT salestypeid, salestype 
                                  FROM tblsalestypemaster 
                                  ORDER BY salestype;";

            await using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@CompanyId", companyId);

            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                SalesTypes.Add(new SalesTypeMaster
                {
                    SalesTypeId = reader.GetInt32(reader.GetOrdinal("salestypeid")),
                    SalesType = reader.GetString(reader.GetOrdinal("salestype"))
                });
            }
            await _redisCache.SetAsync(cacheKey, SalesTypes, TimeSpan.FromHours(1));
        }

        private async Task LoadPaymentModes()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            string cacheKey = $"PaymentModes_{companyId}";
            var cachedPaymentModes = await _redisCache.GetAsync<List<PaymentMode>>(cacheKey);

            if (cachedPaymentModes != null)
            {
                PaymentModes = cachedPaymentModes;
                return;
            }

            PaymentModes.Clear();
            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            const string sql = @"SELECT paymentid, paymentmode 
                                  FROM tblpaymentmode 
                                  ORDER BY paymentmode;";

            await using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@CompanyId", companyId);

            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                PaymentModes.Add(new PaymentMode
                {
                    PaymentId = reader.GetInt32(reader.GetOrdinal("paymentid")),
                    PaymentModeName = reader.GetString(reader.GetOrdinal("paymentmode"))
                });
            }
            await _redisCache.SetAsync(cacheKey, PaymentModes, TimeSpan.FromHours(1));
        }

        private async Task LoadAttenders()
        {
            var companyId = GetCompanyId();
            var tenantId = _tenantAccessor.Current?.Id;

            if (companyId == Guid.Empty || tenantId == null) return;

            AttenderList.Clear();
            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            const string sql = @"SELECT a.""attid"", a.""code"", a.""name"" 
                                  FROM ""tblattender"" a
                                  JOIN public.tblattenderbranchmapping m ON a.""attid"" = m.""AttId""
                                  WHERE m.""CompanyId"" = @CompanyId 
                                  AND m.""TenantId"" = @TenantId
                                  AND a.""isactive"" = true
                                  ORDER BY a.""name"";";

            await using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@CompanyId", companyId);
            cmd.Parameters.AddWithValue("@TenantId", tenantId);

            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                AttenderList.Add(new Attender
                {
                    AttId = reader.GetInt32(0),
                    Code = reader.GetString(1),
                    Name = reader.GetString(2)
                });
            }
        }

        private async Task LoadItems(int? categoryId)
        {
            Items.Clear();
            var companyId = GetCompanyId();

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            string mrpColumn = Settings.MrpOption == 2 ? "mrpprice2" : "mrpprice";
            string sql = $@"
                SELECT
                    i.""itemname"",
                    COALESCE(i.""{mrpColumn}"", 0) AS ""Rate"",
                    i.""categoryid"",
                    COALESCE(i.""itemid"", 0) AS ""itemid"",
                    COALESCE(i.""subcategoryid"", 0) AS ""subCategoryId"",
                    COALESCE(i.""taxrate"", 0) AS ""TaxRate"",
                    COALESCE(c.""CatType"", '') AS ""CatType"",
                    COALESCE(i.""maintenancestock"", false) AS ""MaintenanceStock"",
                    COALESCE(i.""uom"", '') AS ""Uom""
                FROM public.tblitems i
                LEFT JOIN public.tblcategory c
                  ON i.""categoryid"" = c.""categoryid"" AND i.""CompanyId"" = c.""CompanyId""
                WHERE i.""CompanyId"" = @CompanyId";

            if (categoryId.HasValue) sql += @" AND i.""categoryid"" = @CategoryId";

            sql += @" ORDER BY i.""itemname"";";

            await using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@CompanyId", companyId);
            if (categoryId.HasValue)
                cmd.Parameters.AddWithValue("@CategoryId", categoryId.Value);

            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                Items.Add(new ItemData
                {
                    ItemName = reader.GetString(reader.GetOrdinal("itemname")),
                    Rate = reader.IsDBNull(reader.GetOrdinal("Rate")) ? 0 : reader.GetDecimal(reader.GetOrdinal("Rate")),
                    CategoryId = reader.GetInt32(reader.GetOrdinal("categoryid")),
                    ItemId = reader.IsDBNull(reader.GetOrdinal("itemid")) ? 0 : reader.GetInt32(reader.GetOrdinal("itemid")),
                    SubCategoryId = reader.IsDBNull(reader.GetOrdinal("subCategoryId")) ? 0 : reader.GetInt32(reader.GetOrdinal("subCategoryId")),
                    TaxRate = reader.IsDBNull(reader.GetOrdinal("TaxRate")) ? 0 : reader.GetDecimal(reader.GetOrdinal("TaxRate")),
                    CatType = reader.IsDBNull(reader.GetOrdinal("CatType")) ? "" : reader.GetString(reader.GetOrdinal("CatType")),
                    MaintenanceStock = reader["MaintenanceStock"] != DBNull.Value && Convert.ToBoolean(reader["MaintenanceStock"]),
                    Uom = reader["Uom"]?.ToString() ?? ""
                });
            }
        }
        // 3. Customer Purchase History Handler
        public async Task<IActionResult> OnGetCustomerPurchaseHistoryAsync(string mobileNo)
        {
            if (string.IsNullOrWhiteSpace(mobileNo))
            {
                return new JsonResult(new { success = false, message = "Mobile number is required." });
            }

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                return new JsonResult(new { success = false, message = "Session invalid." });
            }

            var history = new List<object>();

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Query to get total sales amount per branch for this customer
                // We join with tblbranchmaster to get the branch name
                // We filter by CompanyId to ensure we only show branches for this company
                const string sql = @"
                    SELECT 
                        b.""BranchName"",
                        COALESCE(SUM(combined.total), 0) as TotalAmount
                    FROM (
                        -- Regular billing (Billing_Sales)
                        SELECT ""TenantId"", ""CompanyId"", ""mobileno"", total
                        FROM public.tblsales
                        WHERE ""mobileno"" = @MobileNo
                          AND ""CompanyId"" = @CompanyId
                          AND cancelstatus = false
                          AND ""billdate"" >= CURRENT_DATE - INTERVAL '1 month'

                        UNION ALL

                        -- Order form (Orderform_Sales)
                        SELECT ""TenantId"", ""CompanyId"", ordermobileno AS mobileno, total
                        FROM public.tblorder
                        WHERE ordermobileno = @MobileNo
                          AND ""CompanyId"" = @CompanyId
                          AND (iscancel IS NULL OR iscancel != 1)
                          AND ""orderdate"" >= CURRENT_DATE - INTERVAL '1 month'
                    ) combined
                    JOIN public.tblbranchmaster b ON combined.""TenantId"" = b.""TenantId""
                    GROUP BY b.""BranchName""
                    ORDER BY b.""BranchName"";";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@MobileNo", mobileNo.Trim());
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    history.Add(new
                    {
                        branchName = reader.GetString(0),
                        totalAmount = reader.GetDecimal(1)
                    });
                }

                return new JsonResult(new { success = true, history = history });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching customer purchase history for mobile: {MobileNo}", mobileNo);
                return new JsonResult(new { success = false, message = "Error fetching data." });
            }
        }

        // 4. Get Customer Details by Mobile No
        public async Task<IActionResult> OnGetCustomerDetailsAsync(string mobileNo)
        {
            if (string.IsNullOrWhiteSpace(mobileNo))
            {
                return new JsonResult(new { success = false });
            }

            var companyId = GetCompanyId();
            var tenantId = _tenantAccessor.Current?.Id;

            if (companyId == Guid.Empty || tenantId == null)
            {
                return new JsonResult(new { success = false });
            }

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT ""customername""
                    FROM public.tblcontactmaster 
                    WHERE ""mobileno"" = @MobileNo 
                      AND ""TenantId"" = @TenantId
                    LIMIT 1;";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@MobileNo", mobileNo.Trim());
                cmd.Parameters.AddWithValue("@TenantId", tenantId.Value);

                await using var reader = await cmd.ExecuteReaderAsync();
                if (await reader.ReadAsync())
                {
                    return new JsonResult(new
                    {
                        success = true,
                        customerName = reader["customername"]?.ToString()
                    });
                }

                return new JsonResult(new { success = false });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching customer details for mobile: {MobileNo}", mobileNo);
                return new JsonResult(new { success = false });
            }
        }

        public class ItemData
        {
            public string ItemName { get; set; } = string.Empty;
            public decimal Rate { get; set; }
            public int CategoryId { get; set; }
            public int ItemId { get; set; }
            public int SubCategoryId { get; set; }
            public decimal TaxRate { get; set; }
            public string CatType { get; set; } = string.Empty;
            public bool MaintenanceStock { get; set; } = false;
            public string Uom { get; set; } = string.Empty;
        }

        public class PaymentSplitDto
        {
            public int PaymentModeId { get; set; }
            public decimal Amount { get; set; }
        }
    }
}
    
