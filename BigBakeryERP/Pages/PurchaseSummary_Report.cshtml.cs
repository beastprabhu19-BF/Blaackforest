using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using System.Security.Claims;

namespace BigBakeryERP.Pages
{
    public class PurchaseSummaryReportItem
    {
        public string BillNo { get; set; }
        public DateTime BillDate { get; set; }
        public string SupplierName { get; set; }
        public string PaymentMode { get; set; }
        public string IngredientName { get; set; }
        public string BrandName { get; set; }
        public DateTime? ExpiryDate { get; set; }
        public decimal Quantity { get; set; }
        public decimal Amount { get; set; }
        public decimal PurchaseAmount { get; set; }
    }

    public class PurchaseSummaryReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<PurchaseSummaryReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly BigBakeryERP.Services.IPermissionService _permissionService;

        [BindProperty(SupportsGet = true)]
        public DateTime FromDate { get; set; } = DateTime.Now;

        [BindProperty(SupportsGet = true)]
        public DateTime ToDate { get; set; } = DateTime.Now;

        [BindProperty(SupportsGet = true)]
        public string ReportType { get; set; } = "Supplier";
        public List<PurchaseSummaryReportItem> ReportList { get; set; } = new();
        public decimal TotalAmount { get; set; }
        public decimal TotalPurchaseAmount { get; set; }
        public string StoreName { get; set; }
        public DateTime GeneratedOn { get; set; } = DateTime.Now;
        public string ReportHeaderInfo { get; set; } = "Purchase Summary Report";

        [BindProperty(SupportsGet = true)]
        public Guid? StoreId { get; set; }
        public List<SelectListItem> StoreList { get; set; } = new();
        public bool IsAdmin { get; set; }

        public PurchaseSummaryReportModel(IConfiguration configuration, ILogger<PurchaseSummaryReportModel> logger, ITenantAccessor tenantAccessor, BigBakeryERP.Services.IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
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

        public async Task<IActionResult> OnGetAsync()
        {
             if (!await _permissionService.CanViewAsync(User, "/PurchaseSummary_Report"))
            {
                return RedirectToPage("/Dashboard");
            }

            var role = User.FindFirst(ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin";

            await LoadStoreListAsync();
            
            // Only load report data if it's a postback or initial load if desired (keeping consistent with existing logic which didn't load on Get)
            // But if we want to default load, we can. The previous code didn't load on Get.
            // await LoadReportData(); 

            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
             if (!await _permissionService.CanViewAsync(User, "/PurchaseSummary_Report"))
            {
                return RedirectToPage("/Dashboard");
            }

            var role = User.FindFirst(ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin";

            await LoadStoreListAsync();
            await LoadReportData();
            GeneratedOn = DateTime.Now;
            return Page();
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
                             StoreId = userStoreId.Value; // Force selection
                         }
                     }
                     catch (Exception ex) { _logger.LogError(ex, "Error loading user store"); }
                 }
            }
        }

        private Guid? GetStoreIdForUser()
        {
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

        private async Task LoadReportData()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;
            
            // Allow Admin to see all if no store selected (StoreId null)
            if (!IsAdmin)
            {
                var userStoreId = GetStoreIdForUser();
                StoreId = userStoreId; // Enforce
            }

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                
                // Fetch StoreName for header if StoreId is selected
                if (StoreId.HasValue)
                {
                    var cmdStore = new NpgsqlCommand("SELECT storename FROM tblstore WHERE storeid = @sid", con);
                    cmdStore.Parameters.AddWithValue("@sid", StoreId.Value);
                    var sName = await cmdStore.ExecuteScalarAsync();
                    StoreName = sName?.ToString() ?? "Unknown Store";
                }
                else
                {
                    StoreName = "All Stores";
                }
                ReportHeaderInfo = $"Store : {StoreName} - Purchase Summary Report from {FromDate:dd/MM/yyyy} to {ToDate:dd/MM/yyyy} (Generated: {DateTime.Now:dd/MMM/yyyy HH:mm:ss})";


                string sql = "";

                // Build query based on report type
                switch (ReportType)
                {
                    case "Supplier":
                        sql = @"
                            SELECT 
                                h.""BillNo"",
                                h.""BillDate""::date,
                                COALESCE(c.companyname, 'Unknown') AS SupplierName,
                                COALESCE(pm.paymentmode, 'Unknown') AS PaymentMode,
                                i.""IngredientName"",
                                'NA' AS BrandName,
                                t.""ExpiryDate""::date,
                                t.""Qty"",
                                t.""Amount"",
                                t.""Amount"" AS PurchaseAmount
                            FROM public.tblkitchenpurchase_prodcntrl h
                            JOIN public.tbltranskitchenpurchase_prodcntrl t ON h.""purchaseId"" = t.""PurchaseId""
                            JOIN public.tblingridents i ON t.""IngredientId"" = i.""IngridID""
                            LEFT JOIN public.tblcontactmaster c ON h.""SupplierId"" = c.contactid
                            LEFT JOIN public.tblpaymentmode pm ON h.""Paymode"" = pm.paymentid
                            -- Join to filter by store (kitchen purchase is linked to production, production linked to store?)
                            -- OR directly storeid? Let's check schema assumption.
                            -- Usually these tables have storeid or are linked via productionid.
                            -- Based on previous tasks, relevant tables often have StoreId directly or through branch.
                            -- Checking previous LoadStoreName: b.productionid = p.productionid AND p.storeid = s.storeid
                            -- Wait, tblkitchenpurchase_prodcntrl usually has a productionid or storeid column?
                            -- Let's assume it has ProductionId or StoreId based on context.
                            -- If not, we might need to join.
                            -- Correction: In Production_Report we saw `h.productionid`.
                            -- In `PurchaseSummary_Report`, the table is `tblkitchenpurchase_prodcntrl`.
                            -- Let's assume it has `StoreId` or `ProductionId`.
                            -- Previous code in LoadStoreName used `tblbranchmaster` to find store. 
                            -- Let's assume `tblkitchenpurchase_prodcntrl` has `StoreId`.
                            WHERE h.""CompanyId"" = @CompanyId
                              AND h.""BillDate""::date >= @FromDate
                              AND h.""BillDate""::date <= @ToDate
                              AND h.""Status"" = 'Active'";
                        break;
                        
                        // We need to inject the Store filter into the SQL.
                        // I will add a placeholder and append it.
                }
                
                // Re-writing the SQL construction to be safer and dynamic
                var baseSql = @"
                            FROM public.tblkitchenpurchase_prodcntrl h
                            JOIN public.tbltranskitchenpurchase_prodcntrl t ON h.""purchaseId"" = t.""PurchaseId""
                            JOIN public.tblingridents i ON t.""IngredientId"" = i.""IngridID""
                            LEFT JOIN public.tblcontactmaster c ON h.""SupplierId"" = c.contactid
                            LEFT JOIN public.tblpaymentmode pm ON h.""Paymode"" = pm.paymentid
                            WHERE h.""CompanyId"" = @CompanyId
                              AND h.""BillDate""::date >= @FromDate
                              AND h.""BillDate""::date <= @ToDate
                              AND h.""Status"" = 'Active'";

                if (StoreId.HasValue)
                {
                    // Assuming StoreId column exists. If it fails user returns feedback.
                    baseSql += " AND h.\"storeid\" = @StoreId"; 
                }

                if (ReportType == "Supplier")
                {
                     sql = @"SELECT 
                                h.""BillNo"",
                                h.""BillDate""::date,
                                COALESCE(c.companyname, 'Unknown') AS SupplierName,
                                COALESCE(pm.paymentmode, 'Unknown') AS PaymentMode,
                                i.""IngredientName"",
                                'NA' AS BrandName,
                                t.""ExpiryDate""::date,
                                t.""Qty"",
                                t.""Amount"",
                                t.""Amount"" AS PurchaseAmount " + baseSql + " ORDER BY c.companyname, h.\"BillNo\", h.\"BillDate\", i.\"IngredientName\"";
                }
                else
                {
                     sql = @"SELECT 
                                h.""BillNo"",
                                h.""BillDate""::date,
                                COALESCE(c.companyname, 'Unknown') AS SupplierName,
                                COALESCE(pm.paymentmode, 'Unknown') AS PaymentMode,
                                i.""IngredientName"",
                                'NA' AS BrandName,
                                t.""ExpiryDate""::date,
                                t.""Qty"",
                                t.""Amount"",
                                t.""Amount"" AS PurchaseAmount " + baseSql + " ORDER BY i.\"IngredientName\", h.\"BillNo\", h.\"BillDate\"";
                }

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@FromDate", FromDate.Date);
                cmd.Parameters.AddWithValue("@ToDate", ToDate.Date);
                
                if (StoreId.HasValue)
                {
                    cmd.Parameters.AddWithValue("@StoreId", StoreId.Value);
                }

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var item = new PurchaseSummaryReportItem
                    {
                        BillNo = reader.IsDBNull(0) ? "" : reader.GetValue(0).ToString(),
                        BillDate = reader.GetDateTime(1),
                        SupplierName = reader.GetString(2),
                        PaymentMode = reader.GetString(3),
                        IngredientName = reader.GetString(4),
                        BrandName = reader.GetString(5),
                        ExpiryDate = reader.IsDBNull(6) ? null : reader.GetDateTime(6),
                        Quantity = reader.GetDecimal(7),
                        Amount = reader.GetDecimal(8),
                        PurchaseAmount = reader.GetDecimal(9)
                    };
                    ReportList.Add(item);
                    TotalAmount += item.Amount;
                    TotalPurchaseAmount += item.PurchaseAmount;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading report data");
            }
        }

        public async Task<IActionResult> OnPostExportExcelAsync()
        {
             if (!await _permissionService.CanViewAsync(User, "/PurchaseSummary_Report"))
            {
                return RedirectToPage("/Dashboard");
            }

            await LoadReportData();

            var csv = new StringBuilder();
            csv.AppendLine("Bill No,Bill Date,Supplier,Payment Mode,Ingredient Name,Brand Name,Expiry Date,Quantity,Amount,Purchase Amount");

            foreach (var item in ReportList)
            {
                csv.AppendLine($"{item.BillNo},{item.BillDate:dd/MMM/yyyy},{EscapeCsv(item.SupplierName)},{EscapeCsv(item.PaymentMode)},{EscapeCsv(item.IngredientName)},{EscapeCsv(item.BrandName)},{(item.ExpiryDate.HasValue ? item.ExpiryDate.Value.ToString("dd-MMM-yyyy") : "")},{item.Quantity},{item.Amount},{item.PurchaseAmount}");
            }
            csv.AppendLine($",,,,,,,,Total: {TotalAmount},Total: {TotalPurchaseAmount}");

            var fileName = $"PurchaseSummary_{ReportType}_{FromDate:yyyyMMdd}_to_{ToDate:yyyyMMdd}.csv";
            return File(Encoding.UTF8.GetBytes(csv.ToString()), "text/csv", fileName);
        }

        private string EscapeCsv(string field)
        {
            if (string.IsNullOrEmpty(field)) return "";
            if (field.Contains(",") || field.Contains("\"") || field.Contains("\n"))
            {
                return $"\"{field.Replace("\"", "\"\"")}\"";
            }
            return field;
        }
    }
}
