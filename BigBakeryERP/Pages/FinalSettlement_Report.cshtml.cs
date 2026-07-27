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
using Microsoft.AspNetCore.Authorization;
using System.Security.Claims;
using System.Linq;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class FinalSettlementReportItem
    {
        public DateTime Date { get; set; }
        public Guid BranchId { get; set; }
        public string BranchName { get; set; }
        public decimal OpeningCash { get; set; }
        public decimal CashToOffice { get; set; }
        public decimal ClosingCash { get; set; }
        public decimal PosCashExpected { get; set; }
        public decimal OrderFormCashExpected { get; set; }
        public decimal CardCollection { get; set; }
        public decimal UpiCollection { get; set; }
        public decimal OnlineTotal { get; set; }
        public decimal ExpensesTotal { get; set; }
        public decimal Variance { get; set; }
        public string Comments { get; set; }
        public bool IsFinalized { get; set; }

        // Live detailed breakdown populated from txn tables
        public decimal RegularSalesCash { get; set; }
        public decimal RegularSalesCard { get; set; }
        public decimal RegularSalesUpi { get; set; }
        public decimal OrderFormCash { get; set; }
        public decimal OrderFormCard { get; set; }
        public decimal OrderFormUpi { get; set; }
        public decimal OnlineSales { get; set; }
        public decimal SwiggySales { get; set; }
        public decimal ZomatoSales { get; set; }
        public decimal StaffCredit { get; set; }

        public List<DenominationRow> DenominationsList { get; set; } = new();
        public List<DenominationRow> DenominationsClosingList { get; set; } = new();
        public List<DenominationRow> DenominationsOfficeList { get; set; } = new();

        public decimal NetCollection => CashToOffice + ClosingCash + RegularSalesCard + OrderFormCard + RegularSalesUpi + OrderFormUpi + OnlineSales + SwiggySales + ZomatoSales + ExpensesTotal + StaffCredit - OpeningCash;
        public decimal ExpectedStoreSales => RegularSalesCash + RegularSalesCard + RegularSalesUpi + OrderFormCash + OrderFormCard + OrderFormUpi + OnlineSales + SwiggySales + ZomatoSales + StaffCredit;
    }

    public class DenominationRow
    {
        public int Value { get; set; }
        public int Count { get; set; }
    }

    public class FinalSettlementReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<FinalSettlementReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly BigBakeryERP.Services.IPermissionService _permissionService;

        [BindProperty(SupportsGet = true)]
        public DateTime FromDate { get; set; } = DateTime.Today.AddDays(-7);

        [BindProperty(SupportsGet = true)]
        public DateTime ToDate { get; set; } = DateTime.Today;

        [BindProperty(SupportsGet = true)]
        public Guid? BranchId { get; set; }

        public List<SelectListItem> BranchList { get; set; } = new();
        public List<FinalSettlementReportItem> ReportList { get; set; } = new();
        public string ReportHeaderInfo { get; set; } = "Final Settlement Report";
        public bool IsAdmin { get; set; }

        public FinalSettlementReportModel(IConfiguration configuration, ILogger<FinalSettlementReportModel> logger, ITenantAccessor tenantAccessor, BigBakeryERP.Services.IPermissionService permissionService)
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
            if (!await _permissionService.CanViewAsync(User, "/FinalSettlement_Report"))
            {
                return RedirectToPage("/Dashboard");
            }

            var role = User.FindFirst(ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin";

            await LoadBranchList();

            if (!IsAdmin && BranchId == null && BranchList.Count > 0)
            {
                if (Guid.TryParse(BranchList[0].Value, out var bId))
                {
                    BranchId = bId;
                }
            }

            await LoadReportData();
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/FinalSettlement_Report"))
            {
                return RedirectToPage("/Dashboard");
            }

            var role = User.FindFirst(ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin";

            await LoadBranchList();
            await LoadReportData();
            return Page();
        }

        private async Task LoadBranchList()
        {
            BranchList = new List<SelectListItem>();
            if (IsAdmin)
            {
                BranchList.Add(new SelectListItem { Value = "", Text = "All Branches" });
            }

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string sql;
                if (IsAdmin)
                {
                    sql = "SELECT \"TenantId\", \"BranchName\" FROM public.tblbranchmaster WHERE \"CompanyId\" = @CompanyId ORDER BY \"BranchName\"";
                }
                else
                {
                    sql = "SELECT \"TenantId\", \"BranchName\" FROM public.tblbranchmaster WHERE \"CompanyId\" = @CompanyId AND \"TenantId\" = @TenantId ORDER BY \"BranchName\"";
                }

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                if (!IsAdmin)
                {
                    var tenantId = _tenantAccessor.Current?.Id;
                    if (tenantId == null)
                    {
                        var tClaim = User.FindFirst("TenantId");
                        if (tClaim != null && Guid.TryParse(tClaim.Value, out var guidT)) tenantId = guidT;
                    }

                    if (tenantId.HasValue)
                    {
                        cmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
                        BranchId = tenantId.Value;
                    }
                    else
                    {
                        return;
                    }
                }

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    BranchList.Add(new SelectListItem
                    {
                        Value = reader.GetGuid(0).ToString(),
                        Text = reader.GetString(1)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading branch list");
            }
        }

        private async Task LoadReportData()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string bName = "All Branches";
                if (BranchId.HasValue)
                {
                    using (var cmdName = new NpgsqlCommand("SELECT \"BranchName\" FROM tblbranchmaster WHERE \"TenantId\" = @Bid", con))
                    {
                        cmdName.Parameters.AddWithValue("@Bid", BranchId.Value);
                        var res = await cmdName.ExecuteScalarAsync();
                        if (res != null) bName = res.ToString();
                    }
                }
                ReportHeaderInfo = $"Branch : {bName} - Final Settlement Report from {FromDate:dd/MM/yyyy} to {ToDate:dd/MM/yyyy} (Generated: {DateTime.Now:dd/MMM/yyyy HH:mm:ss})";

                var sql = @"
                    SELECT 
                        f.settlementdate,
                        b.""BranchName"",
                        f.opening_cash,
                        f.cash_to_office,
                        f.closing_cash,
                        f.poscash_expected,
                        f.orderformcash_expected,
                        f.card_collection,
                        f.upi_collection,
                        f.onlinetotal,
                        f.expenses_total,
                        f.variance,
                        f.comments,
                        f.is_finalized,
                        f.""TenantId"",
                        f.denominations,
                        f.denominations_closing,
                        f.denominations_office
                    FROM public.tblfinalsettlement f
                    LEFT JOIN public.tblbranchmaster b ON f.""TenantId"" = b.""TenantId""
                    WHERE f.""CompanyId"" = @CompanyId
                      AND f.settlementdate::date >= @FromDate
                      AND f.settlementdate::date <= @ToDate";

                if (BranchId.HasValue)
                {
                    sql += " AND f.\"TenantId\" = @BranchId";
                }

                sql += " ORDER BY f.settlementdate DESC, b.\"BranchName\"";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@FromDate", FromDate.Date);
                cmd.Parameters.AddWithValue("@ToDate", ToDate.Date);

                if (BranchId.HasValue)
                {
                    cmd.Parameters.AddWithValue("@BranchId", BranchId.Value);
                }

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var item = new FinalSettlementReportItem
                    {
                        Date = reader.GetDateTime(0),
                        BranchName = reader.IsDBNull(1) ? "Unknown" : reader.GetString(1),
                        OpeningCash = reader.IsDBNull(2) ? 0 : reader.GetDecimal(2),
                        CashToOffice = reader.IsDBNull(3) ? 0 : reader.GetDecimal(3),
                        ClosingCash = reader.IsDBNull(4) ? 0 : reader.GetDecimal(4),
                        PosCashExpected = reader.IsDBNull(5) ? 0 : reader.GetDecimal(5),
                        OrderFormCashExpected = reader.IsDBNull(6) ? 0 : reader.GetDecimal(6),
                        CardCollection = reader.IsDBNull(7) ? 0 : reader.GetDecimal(7),
                        UpiCollection = reader.IsDBNull(8) ? 0 : reader.GetDecimal(8),
                        OnlineTotal = reader.IsDBNull(9) ? 0 : reader.GetDecimal(9),
                        ExpensesTotal = reader.IsDBNull(10) ? 0 : reader.GetDecimal(10),
                        Variance = reader.IsDBNull(11) ? 0 : reader.GetDecimal(11),
                        Comments = reader.IsDBNull(12) ? "" : reader.GetString(12),
                        IsFinalized = !reader.IsDBNull(13) && reader.GetBoolean(13),
                        BranchId = reader.GetGuid(14)
                    };

                    string denomsJson = reader.IsDBNull(15) ? "" : reader.GetString(15);
                    if (!string.IsNullOrEmpty(denomsJson))
                        item.DenominationsList = Newtonsoft.Json.JsonConvert.DeserializeObject<List<DenominationRow>>(denomsJson);

                    string denomsClosingJson = reader.IsDBNull(16) ? "" : reader.GetString(16);
                    if (!string.IsNullOrEmpty(denomsClosingJson))
                        item.DenominationsClosingList = Newtonsoft.Json.JsonConvert.DeserializeObject<List<DenominationRow>>(denomsClosingJson);

                    string denomsOfficeJson = reader.IsDBNull(17) ? "" : reader.GetString(17);
                    if (!string.IsNullOrEmpty(denomsOfficeJson))
                        item.DenominationsOfficeList = Newtonsoft.Json.JsonConvert.DeserializeObject<List<DenominationRow>>(denomsOfficeJson);

                    int[] values = { 500, 200, 100, 50, 20, 10, 5, 2, 1 };
                    if (item.DenominationsList == null || item.DenominationsList.Count == 0)
                        item.DenominationsList = values.Select(v => new DenominationRow { Value = v, Count = 0 }).ToList();
                    if (item.DenominationsClosingList == null || item.DenominationsClosingList.Count == 0)
                        item.DenominationsClosingList = values.Select(v => new DenominationRow { Value = v, Count = 0 }).ToList();
                    if (item.DenominationsOfficeList == null || item.DenominationsOfficeList.Count == 0)
                        item.DenominationsOfficeList = values.Select(v => new DenominationRow { Value = v, Count = 0 }).ToList();

                    ReportList.Add(item);
                }

                // Close reader to execute secondary detail queries
                await reader.CloseAsync();

                // Fetch Payment Mode IDs
                int cashModeId = 0;
                List<int> cardModeIds = new List<int>();
                List<int> upiModeIds = new List<int>();

                using (var cmdModes = new NpgsqlCommand("SELECT paymentid, paymentmode FROM tblpaymentmode WHERE \"CompanyId\" = @CompanyId", con))
                {
                    cmdModes.Parameters.AddWithValue("@CompanyId", companyId);
                    using var rdrModes = await cmdModes.ExecuteReaderAsync();
                    while (await rdrModes.ReadAsync())
                    {
                        int id = rdrModes.GetInt32(0);
                        string mode = rdrModes.GetString(1).ToLower();
                        if (mode.Contains("cash")) cashModeId = id;
                        else if (mode.Contains("card")) cardModeIds.Add(id);
                        else if (mode.Contains("upi") || mode.Contains("gpay") || mode.Contains("phonepe") || mode.Contains("paytm") || mode.Contains("qr")) upiModeIds.Add(id);
                    }
                }
                string cardIdsStr = string.Join(",", cardModeIds);
                string upiIdsStr = string.Join(",", upiModeIds);

                // Fetch detailed breakdown metrics for each loaded row
                foreach (var item in ReportList)
                {
                    item.RegularSalesCash = await FetchSalesAmountAsync(con, item.BranchId, item.Date, $"ipaymode = {cashModeId}");
                    item.RegularSalesCard = await FetchSalesAmountAsync(con, item.BranchId, item.Date, $"ipaymode IN ({cardIdsStr})");
                    item.RegularSalesUpi = await FetchSalesAmountAsync(con, item.BranchId, item.Date, $"ipaymode IN ({upiIdsStr})");

                    item.OrderFormCash = await FetchOrderAmountAsync(con, item.BranchId, item.Date, $"ipaymode = {cashModeId}");
                    item.OrderFormCard = await FetchOrderAmountAsync(con, item.BranchId, item.Date, $"ipaymode IN ({cardIdsStr})");
                    item.OrderFormUpi = await FetchOrderAmountAsync(con, item.BranchId, item.Date, $"ipaymode IN ({upiIdsStr})");

                    item.OnlineSales = await FetchSalesTypeAmountAsync(con, item.BranchId, item.Date, "Website / App");
                    item.SwiggySales = await FetchSalesTypeAmountAsync(con, item.BranchId, item.Date, "Swiggy");
                    item.ZomatoSales = await FetchSalesTypeAmountAsync(con, item.BranchId, item.Date, "Zomato");
                    item.StaffCredit = await FetchStaffCreditSalesAsync(con, item.BranchId, item.Date) + await FetchStaffCreditOrdersAsync(con, item.BranchId, item.Date);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading report data");
            }
        }

        private async Task<decimal> FetchSalesAmountAsync(NpgsqlConnection conn, Guid tenantId, DateTime date, string modeCondition)
        {
             string sql = $@"
                SELECT COALESCE(SUM(amount), 0)
                FROM (
                    SELECT s.total as amount 
                    FROM tblsales s
                    LEFT JOIN tblsalestypemaster st ON s.salestypeid = st.salestypeid
                    WHERE s.""TenantId"" = @bid 
                      AND s.billdate::date = @date::date
                      AND s.status = 'Active' 
                      AND ({modeCondition.Replace("ipaymode", "s.ipaymode")})
                      AND (st.salestype IS NULL OR LOWER(st.salestype) NOT IN ('website / app', 'swiggy', 'zomato', 'complimentary', 'staff credit'))
                    
                    UNION ALL
                    
                    SELECT tp.amount 
                    FROM tbltranspayment tp 
                    JOIN tblsales s ON tp.salesid = s.salesid 
                    LEFT JOIN tblsalestypemaster st ON s.salestypeid = st.salestypeid
                    WHERE s.""TenantId"" = @bid 
                      AND s.billdate::date = @date::date
                      AND s.status = 'Active' 
                      AND s.ipaymode = 0 
                      AND ({modeCondition.Replace("ipaymode", "tp.paymentmodeid")})
                      AND (st.salestype IS NULL OR LOWER(st.salestype) NOT IN ('website / app', 'swiggy', 'zomato', 'complimentary', 'staff credit'))
                ) as combined";
            using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("bid", tenantId);
            cmd.Parameters.AddWithValue("date", date.Date);
            var result = await cmd.ExecuteScalarAsync();
            return result != null && result != DBNull.Value ? Convert.ToDecimal(result) : 0;
        }

        private async Task<decimal> FetchOrderAmountAsync(NpgsqlConnection conn, Guid tenantId, DateTime date, string modeCondition)
        {
            string sql = $@"
                SELECT COALESCE(SUM(t.amount), 0)
                FROM public.tblorderpaymenttransaction t
                JOIN public.tblorder o ON t.orderid = o.orderid
                WHERE t.""TenantId"" = @bid 
                  AND t.transdate::date = @date::date 
                  AND o.status != 'Deleted' 
                  AND ({modeCondition.Replace("ipaymode", "t.paymodeid")})";
            using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("bid", tenantId);
            cmd.Parameters.AddWithValue("date", date.Date);
            var result = await cmd.ExecuteScalarAsync();
            return result != null && result != DBNull.Value ? Convert.ToDecimal(result) : 0;
        }

        private async Task<decimal> FetchSalesTypeAmountAsync(NpgsqlConnection conn, Guid tenantId, DateTime date, string typeName)
        {
            string sql = $@"
                SELECT COALESCE(SUM(s.total), 0)
                FROM tblsales s
                JOIN tblsalestypemaster st ON s.salestypeid = st.salestypeid
                WHERE s.""TenantId"" = @bid AND s.billdate::date = @date::date AND s.status = 'Active' 
                AND LOWER(st.salestype) = @typeName";
            using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("bid", tenantId);
            cmd.Parameters.AddWithValue("date", date.Date);
            cmd.Parameters.AddWithValue("typeName", typeName.ToLower());
            var result = await cmd.ExecuteScalarAsync();
            return result != null && result != DBNull.Value ? Convert.ToDecimal(result) : 0;
        }

        private async Task<decimal> FetchStaffCreditSalesAsync(NpgsqlConnection conn, Guid tenantId, DateTime date)
        {
            string sql = @"
                SELECT COALESCE(SUM(amount), 0)
                FROM (
                    SELECT s.total as amount 
                    FROM tblsales s
                    LEFT JOIN tblsalestypemaster st ON s.salestypeid = st.salestypeid
                    LEFT JOIN tblpaymentmode pm ON s.ipaymode = pm.paymentid
                    WHERE s.""TenantId"" = @bid 
                      AND s.billdate::date = @date::date
                      AND s.status = 'Active' 
                      AND (LOWER(COALESCE(pm.paymentmode, '')) LIKE '%staff%' OR LOWER(COALESCE(st.salestype, '')) LIKE '%staff%')
                    
                    UNION ALL
                    
                    SELECT tp.amount 
                    FROM tbltranspayment tp 
                    JOIN tblsales s ON tp.salesid = s.salesid 
                    LEFT JOIN tblsalestypemaster st ON s.salestypeid = st.salestypeid
                    LEFT JOIN tblpaymentmode pm ON tp.paymentmodeid = pm.paymentid
                    WHERE s.""TenantId"" = @bid 
                      AND s.billdate::date = @date::date
                      AND s.status = 'Active' 
                      AND s.ipaymode = 0 
                      AND (LOWER(COALESCE(pm.paymentmode, '')) LIKE '%staff%' OR LOWER(COALESCE(st.salestype, '')) LIKE '%staff%')
                ) as combined";
            using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("bid", tenantId);
            cmd.Parameters.AddWithValue("date", date.Date);
            var result = await cmd.ExecuteScalarAsync();
            return result != null && result != DBNull.Value ? Convert.ToDecimal(result) : 0;
        }

        private async Task<decimal> FetchStaffCreditOrdersAsync(NpgsqlConnection conn, Guid tenantId, DateTime date)
        {
            string sql = @"
                SELECT COALESCE(SUM(t.amount), 0)
                FROM public.tblorderpaymenttransaction t
                JOIN public.tblorder o ON t.orderid = o.orderid
                LEFT JOIN public.tblpaymentmode pm ON t.paymodeid = pm.paymentid
                WHERE t.""TenantId"" = @bid 
                  AND t.transdate::date = @date::date 
                  AND o.status != 'Deleted' 
                  AND LOWER(COALESCE(pm.paymentmode, '')) LIKE '%staff%'";
            using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("bid", tenantId);
            cmd.Parameters.AddWithValue("date", date.Date);
            var result = await cmd.ExecuteScalarAsync();
            return result != null && result != DBNull.Value ? Convert.ToDecimal(result) : 0;
        }
    }
}
