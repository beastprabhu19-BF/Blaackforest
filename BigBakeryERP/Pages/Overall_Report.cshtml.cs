using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace BigBakeryERP.Pages
{
    public class OverallReportItem
    {
        public string BranchName { get; set; }
        public Guid TenantId { get; set; }
        public decimal SalesCount { get; set; }
        public decimal SalesAmount { get; set; }
        public decimal CakeOrderCount { get; set; }
        public decimal CakeOrderAmount { get; set; }
        public decimal StockValue { get; set; }
        public decimal ReceivedStock { get; set; }
        public decimal Expenses { get; set; }
        public decimal ReturnedStockValue { get; set; }
        public decimal StoreStockValue { get; set; }
        public decimal ReceivedStoreStock { get; set; }
    }

    public class ReceivedStockDetail
    {
        public string ItemName { get; set; }
        public decimal ReceivedQty { get; set; }
        public decimal Rate { get; set; }
        public decimal TotalValue { get; set; }
        public string DCNo { get; set; }
        public DateTime DCDate { get; set; }
    }

    public class OverallReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<OverallReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;

        [BindProperty(SupportsGet = true)]
        public DateTime FromDate { get; set; } = DateTime.Now;

        [BindProperty(SupportsGet = true)]
        public DateTime ToDate { get; set; } = DateTime.Now;

        public List<OverallReportItem> ReportList { get; set; } = new();

        public OverallReportModel(IConfiguration configuration, ILogger<OverallReportModel> logger, ITenantAccessor tenantAccessor)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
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

        private IActionResult CheckAdminAccess()
        {
            if (!User.Identity.IsAuthenticated)
            {
                return new ContentResult
                {
                    ContentType = "text/html",
                    Content = "<script>alert('You don\\'t have access'); window.location.href = '/Home';</script>"
                };
            }

            if (!User.IsInRole("Admin"))
            {
                return new ContentResult
                {
                    ContentType = "text/html",
                    Content = "<script>alert('You don\\'t have access'); window.location.href = '/Home';</script>"
                };
            }

            return null; // Access granted
        }

        public async Task<IActionResult> OnGetAsync()
        {
            var accessCheck = CheckAdminAccess();
            if (accessCheck != null) return accessCheck;

            await LoadReportData();
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            var accessCheck = CheckAdminAccess();
            if (accessCheck != null) return accessCheck;

            await LoadReportData();
            return Page();
        }

        // Handler to get received stock breakdown for a specific branch
        public async Task<JsonResult> OnGetReceivedStockBreakdownAsync(Guid tenantId, DateTime fromDate, DateTime toDate)
        {
            var accessCheck = CheckAdminAccess();
            if (accessCheck != null) return new JsonResult(new { success = false, message = "You don't have access" }) { StatusCode = 403 };

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                return new JsonResult(new { success = false, message = "Session timeout. Please log in again." });
            }

            var breakdown = new List<ReceivedStockDetail>();

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                var sql = @"
                    SELECT 
                        i.itemname AS ItemName,
                        CAST(tr.received_qty AS NUMERIC) AS ReceivedQty,
                        i.mrpprice AS Rate,
                        CAST(tr.received_qty AS NUMERIC) * i.mrpprice AS TotalValue,
                        gt.dc_no AS DCNo,
                        gt.dc_date::date AS DCDate
                    FROM public.tbltransgoodreceived tr
                    JOIN public.tblitems i ON tr.itemid = i.itemid
                    JOIN public.tblgoodstransfer gt 
                        ON tr.dc_no = gt.dc_no 
                        AND tr.""TenantId"" = gt.""TenantId""
                    WHERE tr.""TenantId"" = @TenantId
                      AND gt.""CompanyId"" = @CompanyId
                      AND gt.dc_date::date >= @FromDate
                      AND gt.dc_date::date <= @ToDate
                    ORDER BY gt.dc_date DESC, i.itemname";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@TenantId", tenantId);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@FromDate", fromDate.Date);
                cmd.Parameters.AddWithValue("@ToDate", toDate.Date);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    breakdown.Add(new ReceivedStockDetail
                    {
                        ItemName = reader.GetString(0),
                        ReceivedQty = reader.GetDecimal(1),
                        Rate = reader.GetDecimal(2),
                        TotalValue = reader.GetDecimal(3),
                        DCNo = reader.GetString(4),
                        DCDate = reader.GetDateTime(5)
                    });
                }

                return new JsonResult(new { success = true, breakdown = breakdown });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching received stock breakdown for TenantId {TenantId}", tenantId);
                return new JsonResult(new { success = false, message = "An error occurred while fetching breakdown data." });
            }
        }

        // Handler to get received store stock breakdown for a specific branch
        public async Task<JsonResult> OnGetReceivedStoreStockBreakdownAsync(Guid tenantId, DateTime fromDate, DateTime toDate)
        {
            var accessCheck = CheckAdminAccess();
            if (accessCheck != null) return new JsonResult(new { success = false, message = "You don't have access" }) { StatusCode = 403 };

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                return new JsonResult(new { success = false, message = "Session timeout. Please log in again." });
            }

            var breakdown = new List<ReceivedStockDetail>();

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                var sql = @"
                    SELECT 
                        i.""IngredientName"" AS ItemName,
                        CAST(tr.received_qty AS NUMERIC) AS ReceivedQty,
                        CAST(i.""LastPurRate"" AS NUMERIC) AS Rate,
                        CAST(tr.received_qty AS NUMERIC) * CAST(i.""LastPurRate"" AS NUMERIC) AS TotalValue,
                        gt.dc_no AS DCNo,
                        gt.dc_date::date AS DCDate
                    FROM public.tbltransstockgoodreceived tr
                    JOIN public.tblingridents i ON tr.itemid = i.""IngridID""
                    JOIN public.tblstockgoodstransfer gt 
                        ON tr.dc_no = gt.dc_no 
                        AND gt.""CompanyId"" = @CompanyId
                    WHERE tr.""TenantId"" = @TenantId

                      AND gt.dc_date::date >= @FromDate
                      AND gt.dc_date::date <= @ToDate
                    ORDER BY gt.dc_date DESC, i.""IngredientName""";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@TenantId", tenantId);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@FromDate", fromDate.Date);
                cmd.Parameters.AddWithValue("@ToDate", toDate.Date);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    breakdown.Add(new ReceivedStockDetail
                    {
                        ItemName = reader.GetString(0),
                        ReceivedQty = reader.GetDecimal(1),
                        Rate = reader.GetDecimal(2),
                        TotalValue = reader.GetDecimal(3),
                        DCNo = reader.GetString(4),
                        DCDate = reader.GetDateTime(5)
                    });
                }

                return new JsonResult(new { success = true, breakdown = breakdown });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching received store stock breakdown for TenantId {TenantId}", tenantId);
                return new JsonResult(new { success = false, message = "An error occurred while fetching breakdown data." });
            }
        }

        public class ExpenseBreakdownDetail
        {
            public DateTime Date { get; set; }
            public string ExpenseName { get; set; }
            public decimal Amount { get; set; }
            public string Description { get; set; }
        }

        public class ReturnedStockDetail
        {
            public int RetNo { get; set; }
            public DateTime RetDate { get; set; }
            public decimal Total { get; set; }
            public string Reason { get; set; }
            public string PersonName { get; set; }
        }

        // Handler to get expense breakdown for a specific branch
        public async Task<JsonResult> OnGetExpenseBreakdownAsync(Guid tenantId, DateTime fromDate, DateTime toDate)
        {
            var accessCheck = CheckAdminAccess();
            if (accessCheck != null) return new JsonResult(new { success = false, message = "You don't have access" }) { StatusCode = 403 };

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                return new JsonResult(new { success = false, message = "Session timeout. Please log in again." });
            }

            var breakdown = new List<ExpenseBreakdownDetail>();

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                var sql = @"
                    SELECT 
                        date,
                        expense,
                        amount,
                        description
                    FROM public.tblexpenses
                    WHERE ""TenantId"" = @TenantId
                      AND ""CompanyId"" = @CompanyId
                      AND date::date >= @FromDate
                      AND date::date <= @ToDate
                    ORDER BY date DESC, expense";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@TenantId", tenantId);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@FromDate", fromDate.Date);
                cmd.Parameters.AddWithValue("@ToDate", toDate.Date);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    breakdown.Add(new ExpenseBreakdownDetail
                    {
                        Date = reader.GetDateTime(0),
                        ExpenseName = reader.GetString(1),
                        Amount = reader.GetDecimal(2),
                        Description = reader.IsDBNull(3) ? "" : reader.GetString(3)
                    });
                }

                return new JsonResult(new { success = true, breakdown = breakdown });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching expense breakdown for TenantId {TenantId}", tenantId);
                return new JsonResult(new { success = false, message = "An error occurred while fetching breakdown data." });
            }
        }

        // Handler to get returned stock breakdown for a specific branch
        public async Task<JsonResult> OnGetReturnedStockBreakdownAsync(Guid tenantId, DateTime fromDate, DateTime toDate)
        {
            var accessCheck = CheckAdminAccess();
            if (accessCheck != null) return new JsonResult(new { success = false, message = "You don't have access" }) { StatusCode = 403 };

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                return new JsonResult(new { success = false, message = "Session timeout. Please log in again." });
            }

            var breakdown = new List<ReturnedStockDetail>();

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                var sql = @"
                    SELECT 
                        sr.retno,
                        sr.retdate,
                        sr.total,
                        rr.reason,
                        sr.name
                    FROM public.tblstockreturn sr
                    LEFT JOIN public.tblreturnreason rr ON sr.reasonid = rr.reasonid
                    WHERE sr.""TenantId"" = @TenantId
                      AND sr.""CompanyId"" = @CompanyId
                      AND sr.retdate::date >= @FromDate
                      AND sr.retdate::date <= @ToDate
                    ORDER BY sr.retdate DESC, sr.retno";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@TenantId", tenantId);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@FromDate", fromDate.Date);
                cmd.Parameters.AddWithValue("@ToDate", toDate.Date);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    breakdown.Add(new ReturnedStockDetail
                    {
                        RetNo = reader.GetInt32(0),
                        RetDate = reader.GetDateTime(1),
                        Total = reader.GetDecimal(2),
                        Reason = reader.IsDBNull(3) ? "N/A" : reader.GetString(3),
                        PersonName = reader.IsDBNull(4) ? "N/A" : reader.GetString(4)
                    });
                }

                return new JsonResult(new { success = true, breakdown = breakdown });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching returned stock breakdown for TenantId {TenantId}", tenantId);
                return new JsonResult(new { success = false, message = "An error occurred while fetching breakdown data." });
            }
        }

        public async Task<IActionResult> OnPostExportExcelAsync()
        {
            var accessCheck = CheckAdminAccess();
            if (accessCheck != null) return accessCheck;

            await LoadReportData();

            var csv = new System.Text.StringBuilder();

            // Header
            csv.AppendLine("Branch Name,Sales Count,Sales Amount,Cake Order Count,Cake Order Amount,Stock Value,Store Stock Value,Received Stock,Received Store Stock,Expenses,Returned Stock Value");

            // Data
            foreach (var item in ReportList)
            {
                csv.AppendLine($"{EscapeCsv(item.BranchName)},{item.SalesCount},{item.SalesAmount},{item.CakeOrderCount},{item.CakeOrderAmount},{item.StockValue},{item.StoreStockValue},{item.ReceivedStock},{item.ReceivedStoreStock},{item.Expenses},{item.ReturnedStockValue}");
            }

            var fileName = $"OverallReport_{FromDate:yyyyMMdd}_to_{ToDate:yyyyMMdd}.csv";
            return File(System.Text.Encoding.UTF8.GetBytes(csv.ToString()), "text/csv", fileName);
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

        private async Task LoadReportData()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                var sql = @"
                    SELECT 
                        b.""BranchName"",
                        b.""TenantId"",
                        
                        -- 1. SALES METRICS
                        (
                            SELECT COUNT(billno) 
                            FROM public.tblsales s 
                            WHERE s.""TenantId"" = b.""TenantId"" 
                              AND s.""CompanyId"" = b.""CompanyId""
                              AND s.billdate::date >= @FromDate 
                              AND s.billdate::date <= @ToDate
                        ) AS SalesCount,
                        
                        (
                            SELECT COALESCE(SUM(total), 0) 
                            FROM public.tblsales s 
                            WHERE s.""TenantId"" = b.""TenantId"" 
                              AND s.""CompanyId"" = b.""CompanyId""
                              AND s.billdate::date >= @FromDate 
                              AND s.billdate::date <= @ToDate
                        ) AS SalesAmount,

                        -- 2. CAKE ORDER METRICS
                        (
                            SELECT COUNT(orderno) 
                            FROM public.tblorder o 
                            WHERE o.""TenantId"" = b.""TenantId"" 
                              AND o.""CompanyId"" = b.""CompanyId""
                              AND o.orderdate::date >= @FromDate 
                              AND o.orderdate::date <= @ToDate
                        ) AS CakeOrderCount,

                        (
                            SELECT COALESCE(SUM(total), 0) 
                            FROM public.tblorder o 
                            WHERE o.""TenantId"" = b.""TenantId"" 
                              AND o.""CompanyId"" = b.""CompanyId""
                              AND o.orderdate::date >= @FromDate 
                              AND o.orderdate::date <= @ToDate
                        ) AS CakeOrderAmount,

                        -- 3. STOCK VALUE (Current)
                        (
                            SELECT COALESCE(SUM(CAST(s.quantity AS NUMERIC) * i.mrpprice), 0)
                            FROM public.tblstock s
                            JOIN public.tblitems i ON s.itemid = i.itemid
                            WHERE s.""TenantId"" = b.""TenantId"" 
                              AND s.""CompanyId"" = b.""CompanyId""
                        ) AS StockValue,

                        -- 4. RECEIVED STOCK VALUE
                        (
                            SELECT COALESCE(SUM(CAST(tr.received_qty AS NUMERIC) * i.mrpprice), 0)
                            FROM public.tbltransgoodreceived tr
                            JOIN public.tblitems i ON tr.itemid = i.itemid
                            JOIN public.tblgoodstransfer gt 
                                ON tr.dc_no = gt.dc_no 
                                AND tr.""TenantId"" = gt.""TenantId""
                            
                            WHERE tr.""TenantId"" = b.""TenantId"" 
                              AND gt.""CompanyId"" = b.""CompanyId""
                              AND gt.dc_date::date >= @FromDate 
                              AND gt.dc_date::date <= @ToDate
                        ) AS ReceivedStock,

                        -- 5. EXPENSES
                        (
                            SELECT COALESCE(SUM(amount), 0)
                            FROM public.tblexpenses e
                            WHERE e.""TenantId"" = b.""TenantId""
                              AND e.""CompanyId"" = b.""CompanyId""
                              AND e.date::date >= @FromDate
                              AND e.date::date <= @ToDate
                        ) AS Expenses,

                        -- 6. RETURNED STOCK VALUE
                        (
                            SELECT COALESCE(SUM(total), 0)
                            FROM public.tblstockreturn sr
                            WHERE sr.""TenantId"" = b.""TenantId""
                              AND sr.""CompanyId"" = b.""CompanyId""
                              AND sr.retdate::date >= @FromDate
                              AND sr.retdate::date <= @ToDate
                        ) AS ReturnedStockValue,

                        -- 7. STORE STOCK VALUE
                        (
                            SELECT COALESCE(SUM(CAST(ss.quantity AS NUMERIC) * CAST(ing.""LastPurRate"" AS NUMERIC)), 0)
                            FROM public.tblstorestock ss
                            JOIN public.tblingridents ing ON ss.itemid = ing.""IngridID""
                            WHERE ss.""TenantId"" = b.""TenantId"" 
                              AND ss.""CompanyId"" = b.""CompanyId""
                        ) AS StoreStockValue,
                        
                        -- 8. RECEIVED STORE STOCK VALUE
                        (
                            SELECT COALESCE(SUM(CAST(tr.received_qty AS NUMERIC) * CAST(i.""LastPurRate"" AS NUMERIC)), 0)
                            FROM public.tbltransstockgoodreceived tr
                            JOIN public.tblingridents i ON tr.itemid = i.""IngridID""
                            JOIN public.tblstockgoodstransfer gt 
                                ON tr.dc_no = gt.dc_no 
                                AND gt.""CompanyId"" = b.""CompanyId""
                            WHERE tr.""TenantId"" = b.""TenantId"" 

                              AND gt.dc_date::date >= @FromDate 
                              AND gt.dc_date::date <= @ToDate
                        ) AS ReceivedStoreStock

                    FROM public.tblbranchmaster b
                    WHERE b.""CompanyId"" = @CompanyId
                    ORDER BY b.""BranchName"";
                ";

                await using (var cmd = new NpgsqlCommand(sql, con))
                {
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    cmd.Parameters.AddWithValue("@FromDate", FromDate.Date);
                    cmd.Parameters.AddWithValue("@ToDate", ToDate.Date);

                    await using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            ReportList.Add(new OverallReportItem
                            {
                                BranchName = reader.IsDBNull(0) ? "Unknown" : reader.GetString(0),
                                TenantId = reader.GetGuid(1),

                                SalesCount = reader.GetInt64(2),
                                SalesAmount = reader.GetDecimal(3),

                                CakeOrderCount = reader.GetInt64(4),
                                CakeOrderAmount = reader.GetDecimal(5),

                                StockValue = reader.IsDBNull(6) ? 0 : reader.GetDecimal(6),
                                ReceivedStock = reader.IsDBNull(7) ? 0 : reader.GetDecimal(7),
                                Expenses = reader.IsDBNull(8) ? 0 : reader.GetDecimal(8),
                                ReturnedStockValue = reader.IsDBNull(9) ? 0 : reader.GetDecimal(9),
                                StoreStockValue = reader.IsDBNull(10) ? 0 : reader.GetDecimal(10),
                                ReceivedStoreStock = reader.IsDBNull(11) ? 0 : reader.GetDecimal(11)
                            });
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading Overall Report data");
            }
        }
    }
}
