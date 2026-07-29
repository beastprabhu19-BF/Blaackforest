

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Rendering;
using BigBakeryERP.Api.Services;
using System.Text;
using System.Linq;

namespace BigBakeryERP.Pages
{
    public class SalesOrderDetailedRow
    {
        public string Branch { get; set; }
        public int BillNo { get; set; }
        public string BillDate { get; set; }
        public string PaymentDate { get; set; }
        public string ItemNames { get; set; }
        public decimal NetAmount { get; set; }
        public decimal TaxAmount { get; set; }
        public decimal TotalAmount { get; set; }
        public decimal PayAmount { get; set; }
        public string SalesType { get; set; }
        public string BillType { get; set; }
        public string PaymentType { get; set; }
        public string BookNo { get; set; }
        public string OrderEntryBy { get; set; }
    }

    public class ReportHeader
    {
        public string MainHeader { get; set; }
        public string SubHeader { get; set; }
    }

    public class SalesOrderReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<SalesOrderReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;

        public List<SelectListItem> Branches { get; set; }
        public List<SelectListItem> PaymentModes { get; set; }

        public SalesOrderReportModel(IConfiguration configuration, ILogger<SalesOrderReportModel> logger, ITenantAccessor tenantAccessor)
        {
            _conn = configuration.GetConnectionString("MainDb")
                    ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            Branches = new List<SelectListItem>();
            PaymentModes = new List<SelectListItem>();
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

        public async Task OnGetAsync()
        {
            await Task.WhenAll(LoadBranchesAsync(), LoadPaymentModesAsync());
        }

        private async Task LoadBranchesAsync()
        {
            Branches = new List<SelectListItem>();
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            var role = User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value;
            var userTenantId = User.FindFirst("TenantId")?.Value;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                if (role == "Admin")
                {
                    Branches.Add(new SelectListItem { Value = "", Text = "All Branches" });
                    const string sql = @"SELECT ""TenantId"", ""BranchName"" FROM tblbranchmaster WHERE ""CompanyId"" = @CompanyId ORDER BY ""BranchName"";";
                    await using var cmd = new NpgsqlCommand(sql, con);
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        Branches.Add(new SelectListItem
                        {
                            Value = reader.GetGuid(reader.GetOrdinal("TenantId")).ToString(),
                            Text = reader.GetString(reader.GetOrdinal("BranchName"))
                        });
                    }
                }
                else if (!string.IsNullOrEmpty(userTenantId) && Guid.TryParse(userTenantId, out var tenantId))
                {
                    const string sql = @"SELECT ""TenantId"", ""BranchName"" FROM tblbranchmaster WHERE ""TenantId"" = @TenantId AND ""CompanyId"" = @CompanyId;";
                    await using var cmd = new NpgsqlCommand(sql, con);
                    cmd.Parameters.AddWithValue("@TenantId", tenantId);
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await using var reader = await cmd.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        Branches.Add(new SelectListItem
                        {
                            Value = reader.GetGuid(reader.GetOrdinal("TenantId")).ToString(),
                            Text = reader.GetString(reader.GetOrdinal("BranchName")),
                            Selected = true
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading branches.");
            }
        }

        private async Task LoadPaymentModesAsync()
        {
            PaymentModes = new List<SelectListItem> { new SelectListItem { Value = "0", Text = "All" } };
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT paymentid, paymentmode FROM tblpaymentmode WHERE ""CompanyId"" = @CompanyId ORDER BY paymentmode;";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    PaymentModes.Add(new SelectListItem
                    {
                        Value = reader.GetInt32(reader.GetOrdinal("paymentid")).ToString(),
                        Text = reader.GetString(reader.GetOrdinal("paymentmode"))
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading payment modes.");
            }
        }

        public async Task<JsonResult> OnPostGenerateReportAsync(
            [FromForm] string branchTenantId,
            [FromForm] int paymentModeId, // 0 for All
            [FromForm] DateTime fromDate,
            [FromForm] DateTime toDate,
            [FromForm] string reportMode = "Detailed")
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                return new JsonResult(new { success = false, message = "Session timeout. Please log in again." });
            }

            // Ensure non-admin users can only query their own branch
            var role = User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value;
            if (role != "Admin")
            {
                var userTenantId = User.FindFirst("TenantId")?.Value;
                branchTenantId = userTenantId;
            }

            var detailedRows = new List<SalesOrderDetailedRow>();
            string selectedBranchName = "All Branches"; // Default
            string selectedPaymentMode = "All"; // Default

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                var sqlBuilder = new StringBuilder();
                await using var cmd = new NpgsqlCommand();

                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@FromDate", fromDate.Date);
                cmd.Parameters.AddWithValue("@ToDate", toDate.Date.AddDays(1).AddSeconds(-1));

                bool isCancelReport = (reportMode == "Cancel");
                string cancelCondition = isCancelReport ? "AND o.iscancel = 1" : "AND (o.iscancel IS NULL OR o.iscancel != 1)";
                string joinType = isCancelReport ? "LEFT JOIN" : "JOIN";

                // --- Base Joins ---
                string baseFromAndJoins = $@"
                    FROM public.tblorder o
                    JOIN public.tblbranchmaster b ON o.""TenantId"" = b.""TenantId""
                    {joinType} public.tblorderpaymenttransaction tx ON tx.orderid = o.orderid
                    {joinType} public.tblpaymentmode p ON tx.paymodeid = p.paymentid
                    WHERE o.""CompanyId"" = @CompanyId
                      AND COALESCE(tx.transdate, o.orderdate) BETWEEN @FromDate AND @ToDate
                      {cancelCondition}
                ";

                sqlBuilder.Append($@"
                    SELECT  
                        b.""BranchName"", o.billno, 
                        COALESCE(o.orderdate, tx.transdate) AS billdate, 
                        COALESCE(o.ordertime, CASE WHEN tx.transdate IS NOT NULL THEN to_char(tx.transdate, 'HH24:MI:SS') ELSE '' END) AS billtime,
                        tx.transdate AS paymentdate,
                        (SELECT string_agg(COALESCE(t.setnarration, '') || ' (' || t.qty::float || ')', ', ') FROM public.tbltransorder t WHERE t.orderid = o.orderid) AS itemnames,
                        COALESCE(o.netamount, 0) AS netamount, 
                        COALESCE(o.total - o.netamount, 0) AS taxamount, 
                        COALESCE(o.total, 0) AS totalamount, 
                        COALESCE(tx.amount, o.total, 0) AS payamount,       
                        COALESCE(p.paymentmode, 'N/A') AS salestype,     
                        'Orderform' AS billtype,   
                        CASE 
                            WHEN LOWER(tx.paytype) = 'adv' THEN 'advance'
                            WHEN LOWER(tx.paytype) = 'full' THEN 'full'
                            WHEN LOWER(tx.paytype) = 'bal' THEN 'balance'
                            ELSE COALESCE(tx.paytype, CASE WHEN o.iscancel = 1 THEN 'cancelled' ELSE '' END)
                        END AS paymenttype, 
                        COALESCE(o.bookno, '') AS bookno, 
                        COALESCE(o.ordertakenby, '') AS ordertakenby
                    {baseFromAndJoins}
                ");

                // --- Add Conditional Filters ---
                if (!string.IsNullOrEmpty(branchTenantId) && Guid.TryParse(branchTenantId, out var tenantId))
                {
                    sqlBuilder.Append(@" AND o.""TenantId"" = @TenantId");
                    cmd.Parameters.AddWithValue("@TenantId", tenantId);

                    // Fetch actual branch name
                    const string branchSql = @"SELECT ""BranchName"" FROM tblbranchmaster WHERE ""TenantId"" = @TenantId AND ""CompanyId"" = @CompanyId";
                    await using (var bCmd = new NpgsqlCommand(branchSql, con))
                    {
                        bCmd.Parameters.AddWithValue("@TenantId", tenantId);
                        bCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        var bName = await bCmd.ExecuteScalarAsync();
                        if (bName != null) selectedBranchName = bName.ToString();
                    }
                }

                if (paymentModeId > 0)
                {
                    sqlBuilder.Append(@" AND tx.paymodeid = @PaymentModeId");
                    cmd.Parameters.AddWithValue("@PaymentModeId", paymentModeId);

                    // Fetch actual payment mode name
                    const string paySql = @"SELECT paymentmode FROM tblpaymentmode WHERE paymentid = @PaymentModeId AND ""CompanyId"" = @CompanyId";
                    await using (var pCmd = new NpgsqlCommand(paySql, con))
                    {
                        pCmd.Parameters.AddWithValue("@PaymentModeId", paymentModeId);
                        pCmd.Parameters.AddWithValue("@CompanyId", companyId);
                        var pName = await pCmd.ExecuteScalarAsync();
                        if (pName != null) selectedPaymentMode = pName.ToString();
                    }
                }

                sqlBuilder.Append(@" ORDER BY COALESCE(tx.transdate, o.orderdate) DESC, o.billno DESC;");

                cmd.Connection = con;
                cmd.CommandText = sqlBuilder.ToString();

                // --- Execute Query and Build Response ---
                await using (var reader = await cmd.ExecuteReaderAsync())
                {
                    while (await reader.ReadAsync())
                    {
                        string fullBillDate = string.Empty;
                        if (!reader.IsDBNull(reader.GetOrdinal("billdate")))
                        {
                            var dt = Convert.ToDateTime(reader["billdate"]);
                            var datePart = dt.ToString("dd/MMM/yyyy");
                            var timePart = !reader.IsDBNull(reader.GetOrdinal("billtime")) ? reader["billtime"].ToString()?.Trim() : string.Empty;
                            if (!string.IsNullOrEmpty(timePart))
                            {
                                fullBillDate = $"{datePart} {timePart}";
                            }
                            else if (dt.TimeOfDay != TimeSpan.Zero)
                            {
                                fullBillDate = dt.ToString("dd/MMM/yyyy HH:mm:ss");
                            }
                            else
                            {
                                fullBillDate = datePart;
                            }
                        }

                        string fullPaymentDate = string.Empty;
                        if (!reader.IsDBNull(reader.GetOrdinal("paymentdate")))
                        {
                            var dt = Convert.ToDateTime(reader["paymentdate"]);
                            fullPaymentDate = dt.ToString("dd/MMM/yyyy HH:mm:ss");
                        }

                        detailedRows.Add(new SalesOrderDetailedRow
                        {
                            Branch = !reader.IsDBNull(reader.GetOrdinal("BranchName")) ? reader.GetString(reader.GetOrdinal("BranchName")) : string.Empty,
                            BillNo = !reader.IsDBNull(reader.GetOrdinal("billno")) ? reader.GetInt32(reader.GetOrdinal("billno")) : 0,
                            BillDate = fullBillDate,
                            PaymentDate = fullPaymentDate,
                            ItemNames = !reader.IsDBNull(reader.GetOrdinal("itemnames")) ? reader.GetString(reader.GetOrdinal("itemnames")) : string.Empty,
                            NetAmount = !reader.IsDBNull(reader.GetOrdinal("netamount")) ? reader.GetDecimal(reader.GetOrdinal("netamount")) : 0m,
                            TaxAmount = !reader.IsDBNull(reader.GetOrdinal("taxamount")) ? reader.GetDecimal(reader.GetOrdinal("taxamount")) : 0m,
                            TotalAmount = !reader.IsDBNull(reader.GetOrdinal("totalamount")) ? reader.GetDecimal(reader.GetOrdinal("totalamount")) : 0m,
                            PayAmount = !reader.IsDBNull(reader.GetOrdinal("payamount")) ? reader.GetDecimal(reader.GetOrdinal("payamount")) : 0m,
                            SalesType = !reader.IsDBNull(reader.GetOrdinal("salestype")) ? reader.GetString(reader.GetOrdinal("salestype")) : string.Empty,
                            BillType = !reader.IsDBNull(reader.GetOrdinal("billtype")) ? reader.GetString(reader.GetOrdinal("billtype")) : string.Empty,
                            PaymentType = !reader.IsDBNull(reader.GetOrdinal("paymenttype")) ? reader.GetString(reader.GetOrdinal("paymenttype")) : string.Empty,
                            BookNo = !reader.IsDBNull(reader.GetOrdinal("bookno")) ? reader.GetString(reader.GetOrdinal("bookno")) : string.Empty,
                            OrderEntryBy = !reader.IsDBNull(reader.GetOrdinal("ordertakenby")) ? reader.GetString(reader.GetOrdinal("ordertakenby")) : string.Empty
                        });
                    }
                }

                // --- Build Headers ---
                string reportTitle = isCancelReport ? "Cancelled Sales Order Report" : "Sales Order Report";
                var headers = new ReportHeader
                {
                    MainHeader = $"Branch: {selectedBranchName}",
                    SubHeader = $"{selectedBranchName} {reportTitle} From {fromDate:dd/MM/yyyy} To {toDate:dd/MM/yyyy} For payment Mode:{selectedPaymentMode} All as on {DateTime.Now:dd/MM/yyyy}"
                };

                return new JsonResult(new
                {
                    success = true,
                    headers = headers,
                    rows = detailedRows
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating sales order report.");

                return new JsonResult(new { success = false, message = "An error occurred while generating the report. Please check column names in tblorder." });
            }
        }
    }
}