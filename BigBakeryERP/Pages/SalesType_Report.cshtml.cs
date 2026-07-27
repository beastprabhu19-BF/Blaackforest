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
    public class SalesTypeReportTotals
    {
        public decimal TotalValue { get; set; } = 0;
    }

    public class SalesTypeReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<SalesTypeReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;

        public List<SelectListItem> Branches { get; set; }
        public List<SelectListItem> PaymentModes { get; set; }
        public List<SelectListItem> SalesTypes { get; set; }

        public SalesTypeReportModel(IConfiguration configuration, ILogger<SalesTypeReportModel> logger, ITenantAccessor tenantAccessor)
        {
            _conn = configuration.GetConnectionString("MainDb")
                    ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            Branches = new List<SelectListItem>();
            PaymentModes = new List<SelectListItem>();
            SalesTypes = new List<SelectListItem>();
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
            await Task.WhenAll(
                LoadBranchesAsync(),
                LoadPaymentModesAsync(),
                LoadSalesTypesAsync()
            );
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
            PaymentModes = new List<SelectListItem>
            { new SelectListItem { Value = "0", Text = "All Payment Modes" } };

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

        private async Task LoadSalesTypesAsync()
        {
            SalesTypes = new List<SelectListItem>
            { new SelectListItem { Value = "0", Text = "All Sales Types" } };

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT salestypeid, salestype FROM public.tblsalestypemaster ORDER BY salestype;";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    SalesTypes.Add(new SelectListItem
                    {
                        Value = reader.GetInt32(reader.GetOrdinal("salestypeid")).ToString(),
                        Text = reader.GetString(reader.GetOrdinal("salestype"))
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading sales types.");
            }
        }

        public async Task<JsonResult> OnPostGenerateReportAsync(
            [FromForm] string branchTenantId,
            [FromForm] int paymentModeId, // 0 for All
            [FromForm] int salesTypeId,   // 0 for All
            [FromForm] DateTime fromDate,
            [FromForm] DateTime toDate)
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

            var reportRows = new List<dynamic>();
            var totals = new SalesTypeReportTotals();
            string selectedBranchName = "All Branches";

            var sqlBuilder = new StringBuilder();
            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            await using var cmd = new NpgsqlCommand();

            cmd.Parameters.AddWithValue("@CompanyId", companyId);
            cmd.Parameters.AddWithValue("@FromDate", fromDate.Date);
            cmd.Parameters.AddWithValue("@ToDate", toDate.Date.AddDays(1).AddSeconds(-1));

            if (!string.IsNullOrEmpty(branchTenantId) && Guid.TryParse(branchTenantId, out var tenantId))
            {
                using (var cmdBranchName = new NpgsqlCommand(@"SELECT ""BranchName"" FROM tblbranchmaster WHERE ""TenantId"" = @Tid", con))
                {
                    cmdBranchName.Parameters.AddWithValue("@Tid", tenantId);
                    var bRes = await cmdBranchName.ExecuteScalarAsync();
                    if (bRes != null) selectedBranchName = bRes.ToString();
                }
            }

            sqlBuilder.Append(@"
                SELECT  
                    CASE 
                        WHEN COALESCE(s.issplit, false) = true THEN (
                            SELECT string_agg(pm2.paymentmode || ' (' || tp.amount || ')', ', ')
                            FROM public.tbltranspayment tp
                            JOIN public.tblpaymentmode pm2 ON tp.paymentmodeid = pm2.paymentid
                            WHERE tp.salesid = s.salesid
                        )
                        ELSE p.paymentmode 
                    END AS paymentmode,
                    
                    COALESCE(st.salestype, 'Unknown') AS salestype, 'N/A' AS orderno, s.billno, s.billdate,
                    c.""category"" AS categoryname, i.itemname,
                    t.unitprice, t.quantity, t.amount AS subtotal,
                    
                    COALESCE(t.tax, 0) AS gstpercent,  
                    COALESCE(s.tax, 0) AS gstamnt,      
                    
                    0 AS discamnt,     
                    t.amount AS totalvalue, 
                    0 AS commpercent, 
                    0 AS commamount,  
                    
                    0 AS commgstpercent,
                    0 AS commgstamnt,
                    0 AS gatewaypercent,
                    0 AS gatewaycharge,
                    0 AS grandvalue

                FROM public.tbltranssales t
                JOIN public.tblsales s ON t.salesid = s.salesid
                JOIN public.tblitems i ON t.itemid = i.itemid
                JOIN public.tblcategory c ON i.categoryid = c.""categoryid""
                JOIN public.tblbranchmaster b ON s.""TenantId"" = b.""TenantId""
                LEFT JOIN public.tblpaymentmode p ON s.ipaymode = p.paymentid
                LEFT JOIN public.tblsalestypemaster st ON s.salestypeid = st.salestypeid 
                WHERE s.""CompanyId"" = @CompanyId
                  AND s.billdate BETWEEN @FromDate AND @ToDate
                  AND s.cancelstatus = false
            ");

            if (!string.IsNullOrEmpty(branchTenantId) && Guid.TryParse(branchTenantId, out var tenantId2))
            {
                sqlBuilder.Append(@" AND s.""TenantId"" = @TenantId");
                cmd.Parameters.AddWithValue("@TenantId", tenantId2);
            }
            if (paymentModeId > 0)
            {
                sqlBuilder.Append(@" AND (
                   (COALESCE(s.issplit, false) = false AND s.ipaymode = @PaymentModeId)
                   OR
                   (COALESCE(s.issplit, false) = true AND EXISTS (
                       SELECT 1 FROM tbltranspayment tp
                       WHERE tp.salesid = s.salesid AND tp.paymentmodeid = @PaymentModeId
                   ))
                )");
                cmd.Parameters.AddWithValue("@PaymentModeId", paymentModeId);
            }
            if (salesTypeId > 0)
            {
                sqlBuilder.Append(@" AND s.salestypeid = @SalesTypeId");
                cmd.Parameters.AddWithValue("@SalesTypeId", salesTypeId);
            }

            sqlBuilder.Append(@" ORDER BY s.billdate, s.billno;");

            cmd.Connection = con;
            cmd.CommandText = sqlBuilder.ToString();

            try
            {
                await using var reader = await cmd.ExecuteReaderAsync();

                while (await reader.ReadAsync())
                {
                    reportRows.Add(new
                    {
                        payMode = reader["paymentmode"].ToString(),
                        salesType = reader["salestype"].ToString(),
                        orderNo = reader["orderno"].ToString(),
                        billNo = reader["billno"].ToString(),
                        billDate = Convert.ToDateTime(reader["billdate"]).ToString("dd/MMM/yyyy HH:mm"),
                        category = reader["categoryname"].ToString(),
                        item = reader["itemname"].ToString(),
                        unitPrice = Convert.ToDecimal(reader["unitprice"]),
                        qty = Convert.ToDecimal(reader["quantity"]),
                        subTotal = Convert.ToDecimal(reader["subtotal"]),
                        gstPercent = Convert.ToDecimal(reader["gstpercent"]),
                        gstAmnt = Convert.ToDecimal(reader["gstamnt"]),
                        discAmnt = Convert.ToDecimal(reader["discamnt"]),
                        totalValue = Convert.ToDecimal(reader["totalvalue"]),
                        commPercent = Convert.ToDecimal(reader["commpercent"]),
                        commAmount = Convert.ToDecimal(reader["commamount"]),

                        commGstPercent = Convert.ToDecimal(reader["commgstpercent"]),
                        commGstAmnt = Convert.ToDecimal(reader["commgstamnt"]),
                        gatewayPercent = Convert.ToDecimal(reader["gatewaypercent"]),
                        gatewayCharge = Convert.ToDecimal(reader["gatewaycharge"]),
                        grandValue = Convert.ToDecimal(reader["grandvalue"])
                    });
                }

                return new JsonResult(new
                {
                    success = true,
                    rows = reportRows,
                    totals = totals,
                    storeInfo = $"Store : {selectedBranchName} - Sales Type Report from {fromDate:dd/MM/yyyy} to {toDate:dd/MM/yyyy} (Generated: {DateTime.Now:dd/MMM/yyyy HH:mm:ss})"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating sales type report.");
                _logger.LogError("Failing SQL: {SQL}", cmd.CommandText);
                return new JsonResult(new { success = false, message = "An error occurred while generating the report." });
            }
        }
    }
}