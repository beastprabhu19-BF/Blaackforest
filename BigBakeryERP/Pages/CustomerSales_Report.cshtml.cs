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
    public class SalesReportRow
    {
        public int SalesId { get; set; }
        public string BranchName { get; set; }
        public string BillNo { get; set; }
        public string BillDate { get; set; }
        public decimal Tax { get; set; }
        public string SalesType { get; set; }
        public string BillType { get; set; } = "Sales";
        public decimal NetAmount { get; set; }
        public decimal DiscountAmount { get; set; }
        public decimal TotalAmount { get; set; }
        public string CustomerName { get; set; }
        public string MobileNo { get; set; }
    }

    public class ReportTotals
    {
        public decimal TotalNetAmount { get; set; }
        public decimal TotalDiscountAmount { get; set; }
        public decimal TotalAmount { get; set; }
    }

    public class SalesDetailItem
    {
        public string ProductName { get; set; }
        public decimal Quantity { get; set; }
        public decimal UnitPrice { get; set; }
        public decimal TotalAmount { get; set; }
    }

    public class SalesDetailViewModel
    {
        public string PaymentType { get; set; }
        public decimal TotalAmount { get; set; }
        public decimal NetAmount { get; set; }
        public decimal Tax { get; set; }
        public decimal Discount { get; set; }
        public List<SalesDetailItem> Items { get; set; } = new List<SalesDetailItem>();
    }

    public class CustomerSalesReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<CustomerSalesReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;

        public List<SelectListItem> Branches { get; set; }
        public List<SelectListItem> PaymentModes { get; set; }
        public List<SelectListItem> SalesTypes { get; set; }
        public List<SelectListItem> Attenders { get; set; }
        [BindProperty]
        public IEnumerable<SelectListItem> Customers { get; set; }

        public CustomerSalesReportModel(IConfiguration configuration, ILogger<CustomerSalesReportModel> logger, ITenantAccessor tenantAccessor)
        {
            _conn = configuration.GetConnectionString("MainDb")
                    ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            Branches = new List<SelectListItem>();
            PaymentModes = new List<SelectListItem>();
            SalesTypes = new List<SelectListItem>();
            Attenders = new List<SelectListItem>();
            Customers = new List<SelectListItem>();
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
                LoadSalesTypesAsync(),
                LoadAttendersAsync(),
                LoadCustomersAsync()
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
            { new SelectListItem { Value = "", Text = "All Payment Modes" } };

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"SELECT paymentid, paymentmode  
                                     FROM tblpaymentmode  
                                     WHERE ""CompanyId"" = @CompanyId  
                                     ORDER BY paymentmode;";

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
                _logger.LogError(ex, "Error loading payment modes for customer sales report.");
            }
        }

        private async Task LoadSalesTypesAsync()
        {
            SalesTypes = new List<SelectListItem>
            { new SelectListItem { Value = "", Text = "All Sales Types" } };

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"SELECT salestypeid, salestype  
                                     FROM tblsalestypemaster  
                                     WHERE ""CompanyId"" = @CompanyId  
                                     ORDER BY salestype;";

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
                _logger.LogError(ex, "Error loading sales types for customer sales report.");
            }
        }

        private async Task LoadAttendersAsync()
        {
            Attenders = new List<SelectListItem>
            { new SelectListItem { Value = "", Text = "All Attenders" } };

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"SELECT attid, name 
                                     FROM public.tblattender 
                                     WHERE ""CompanyId"" = @CompanyId 
                                     ORDER BY name;";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    Attenders.Add(new SelectListItem
                    {
                        Value = reader.GetInt32(reader.GetOrdinal("attid")).ToString(),
                        Text = reader.GetString(reader.GetOrdinal("name"))
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading attenders for customer sales report.");
            }
        }

        private async Task LoadCustomersAsync()
        {
            var customerList = new List<SelectListItem>
            {
                new SelectListItem { Value = "0", Text = "All Customers" }
            };

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                Customers = customerList;
                return;
            }

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"SELECT contactid, customername, mobileno 
                                     FROM public.tblcontactmaster 
                                     WHERE ""CompanyId"" = @CompanyId 
                                     ORDER BY customername;";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var name = !reader.IsDBNull(reader.GetOrdinal("customername"))
                        ? reader.GetString(reader.GetOrdinal("customername"))
                        : "Unknown";
                    var mobile = !reader.IsDBNull(reader.GetOrdinal("mobileno"))
                        ? reader.GetString(reader.GetOrdinal("mobileno"))
                        : "N/A";

                    customerList.Add(new SelectListItem
                    {
                        Value = reader.GetInt32(reader.GetOrdinal("contactid")).ToString(),
                        Text = $"{name} ({mobile})"
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading customers for customer sales report.");
            }

            Customers = customerList;
        }

        public async Task<JsonResult> OnPostGenerateReportAsync(
            [FromForm] string branchTenantId,
            [FromForm] int? paymentModeId,
            [FromForm] int? salesTypeId,
            [FromForm] int? attenderId,
            [FromForm] int customerId,
            [FromForm] DateTime fromDate,
            [FromForm] DateTime toDate,
            [FromForm] bool discountOnly,
            [FromForm] string reportType = "Normal")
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

            var reportRows = new List<object>();
            string selectedBranchName = "All Branches";

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            await using var cmd = new NpgsqlCommand();

            cmd.Parameters.AddWithValue("@CompanyId", companyId);
            cmd.Parameters.AddWithValue("@FromDate", fromDate.Date);
            cmd.Parameters.AddWithValue("@ToDate", toDate.Date.AddDays(1).AddSeconds(-1));

            // Fetch actual branch name if specified
            if (!string.IsNullOrEmpty(branchTenantId) && Guid.TryParse(branchTenantId, out var tenantId))
            {
                const string branchNameSql = @"SELECT ""BranchName"" FROM tblbranchmaster WHERE ""TenantId"" = @TenantId AND ""CompanyId"" = @CompanyId";
                await using (var branchCmd = new NpgsqlCommand(branchNameSql, con))
                {
                    branchCmd.Parameters.AddWithValue("@TenantId", tenantId);
                    branchCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    var bName = await branchCmd.ExecuteScalarAsync();
                    if (bName != null) selectedBranchName = bName.ToString();
                }
            }

            if (reportType == "Normal" || reportType == "Cancel")
            {
                string cancelCondition = (reportType == "Cancel") ? "AND s.cancelstatus = true" : "AND s.cancelstatus = false";
                var sqlBuilder = new StringBuilder($@"
                    SELECT  
                        s.salesid,
                        b.""BranchName"" AS branchname,
                        s.billdate,
                        s.billno,
                        COALESCE(s.customername, '') AS customername,
                        COALESCE(s.mobileno, '') AS mobileno,
                        COALESCE(st.salestype, 'N/A') AS salestype,
                        CASE 
                            WHEN COALESCE(s.issplit, false) = true THEN (
                                SELECT string_agg(pm2.paymentmode || ' (' || tp.amount || ')', ', ')
                                FROM public.tbltranspayment tp
                                JOIN public.tblpaymentmode pm2 ON tp.paymentmodeid = pm2.paymentid
                                WHERE tp.salesid = s.salesid
                            )
                            ELSE COALESCE(p.paymentmode, 'N/A')
                        END AS paymentmode,
                        COALESCE(att.name, s.ordertakenby, '') AS attender,
                        COALESCE(c.category, '') AS category,
                        COALESCE(i.itemname, 'Unknown Item') AS product,
                        COALESCE(i.hsncode, '') AS hsncode,
                        COALESCE(t.unitprice, i.mrpprice, 0) AS mrpperpcs,
                        COALESCE(i.taxrate, 0) AS gstpercent,
                        COALESCE(t.quantity, 0) AS qty,
                        COALESCE(ms.""MarginPercent"", 0) AS marginpercent,
                        COALESCE(t.tax, 0) AS tax,
                        COALESCE(t.amount, 0) AS netamount,
                        COALESCE(s.discount, 0) AS discountamount,
                        (COALESCE(t.amount, 0) + COALESCE(t.tax, 0)) AS totalamount
                    FROM  
                        public.tblsales s
                    JOIN  
                        public.tblbranchmaster b ON s.""TenantId"" = b.""TenantId""
                    JOIN
                        public.tbltranssales t ON s.salesid = t.salesid
                    LEFT JOIN
                        public.tblitems i ON t.itemid = i.itemid
                    LEFT JOIN
                        public.tblcategory c ON i.categoryid = c.categoryid
                    LEFT JOIN  
                        public.tblpaymentmode p ON s.ipaymode = p.paymentid
                    LEFT JOIN
                        public.tblsalestypemaster st ON s.salestypeid = st.salestypeid
                    LEFT JOIN
                        public.tblattender att ON s.attid = att.attid
                    LEFT JOIN
                        public.tblbranch_margin_setting ms ON s.""TenantId"" = ms.""TenantId"" AND i.categoryid = ms.""CategoryId""
                    WHERE  
                        s.""CompanyId"" = @CompanyId
                        AND s.billdate BETWEEN @FromDate AND @ToDate
                        {cancelCondition}
                ");

                if (!string.IsNullOrEmpty(branchTenantId) && Guid.TryParse(branchTenantId, out var tenantIdVal))
                {
                    sqlBuilder.Append(@" AND s.""TenantId"" = @TenantId");
                    cmd.Parameters.AddWithValue("@TenantId", tenantIdVal);
                }

                if (paymentModeId.HasValue && paymentModeId.Value > 0)
                {
                    sqlBuilder.Append(@" AND (
                       (COALESCE(s.issplit, false) = false AND s.ipaymode = @PaymentModeId)
                       OR
                       (COALESCE(s.issplit, false) = true AND EXISTS (
                           SELECT 1 FROM tbltranspayment tp
                           WHERE tp.salesid = s.salesid AND tp.paymentmodeid = @PaymentModeId
                       ))
                     )");
                    cmd.Parameters.AddWithValue("@PaymentModeId", paymentModeId.Value);
                }

                if (salesTypeId.HasValue && salesTypeId.Value > 0)
                {
                    sqlBuilder.Append(@" AND s.salestypeid = @SalesTypeId");
                    cmd.Parameters.AddWithValue("@SalesTypeId", salesTypeId.Value);
                }

                if (attenderId.HasValue && attenderId.Value > 0)
                {
                    sqlBuilder.Append(@" AND s.attid = @AttenderId");
                    cmd.Parameters.AddWithValue("@AttenderId", attenderId.Value);
                }

                if (customerId > 0)
                {
                    sqlBuilder.Append(" AND s.contactid = @CustomerId");
                    cmd.Parameters.AddWithValue("@CustomerId", customerId);
                }

                if (discountOnly)
                {
                    sqlBuilder.Append(" AND s.discount > 0");
                }

                sqlBuilder.Append(@" ORDER BY s.billdate DESC, s.billno DESC;");

                cmd.Connection = con;
                cmd.CommandText = sqlBuilder.ToString();

                decimal totalNet = 0;
                decimal totalDisc = 0;
                decimal totalTax = 0;
                decimal totalTotal = 0;

                try
                {
                    await using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        var lineTotalVal = reader["netamount"] == DBNull.Value ? 0m : Convert.ToDecimal(reader["netamount"]);
                        var gstPercentVal = reader["gstpercent"] == DBNull.Value ? 0m : Convert.ToDecimal(reader["gstpercent"]);
                        var dbTaxVal = reader["tax"] == DBNull.Value ? 0m : Convert.ToDecimal(reader["tax"]);
                        var discountVal = reader["discountamount"] == DBNull.Value ? 0m : Convert.ToDecimal(reader["discountamount"]);

                        // Inclusive tax calculation: LineTotal - (LineTotal / (1 + GST%/100))
                        decimal inclusiveTax = 0m;
                        if (gstPercentVal > 0 && lineTotalVal > 0)
                        {
                            inclusiveTax = Math.Round(lineTotalVal - (lineTotalVal / (1m + (gstPercentVal / 100m))), 2);
                        }
                        else
                        {
                            inclusiveTax = dbTaxVal;
                        }

                        // Taxable Base Net Amount
                        decimal calculatedNetAmount = lineTotalVal - inclusiveTax;
                        decimal calculatedTotalAmount = lineTotalVal;

                        var row = new
                        {
                            salesId = Convert.ToInt32(reader["salesid"]),
                            branchName = reader["branchname"]?.ToString() ?? "",
                            billDate = Convert.ToDateTime(reader["billdate"]).ToString("dd/MMM/yyyy"),
                            billNo = reader["billno"]?.ToString() ?? "",
                            customerName = reader["customername"]?.ToString() ?? "",
                            mobileNo = reader["mobileno"]?.ToString() ?? "",
                            salesType = reader["salestype"]?.ToString() ?? "",
                            paymentMode = reader["paymentmode"]?.ToString() ?? "",
                            attender = reader["attender"]?.ToString() ?? "",
                            category = reader["category"]?.ToString() ?? "",
                            product = reader["product"]?.ToString() ?? "",
                            hsnCode = reader["hsncode"]?.ToString() ?? "",
                            mrpPerPcs = reader["mrpperpcs"] == DBNull.Value ? 0m : Convert.ToDecimal(reader["mrpperpcs"]),
                            gstPercent = gstPercentVal,
                            qty = reader["qty"] == DBNull.Value ? 0m : Convert.ToDecimal(reader["qty"]),
                            marginPercent = reader["marginpercent"] == DBNull.Value ? 0m : Convert.ToDecimal(reader["marginpercent"]),
                            tax = inclusiveTax,
                            netAmount = calculatedNetAmount,
                            discountAmount = discountVal,
                            totalAmount = calculatedTotalAmount
                        };
                        reportRows.Add(row);

                        totalNet += row.netAmount;
                        totalDisc += row.discountAmount;
                        totalTax += row.tax;
                        totalTotal += row.totalAmount;
                    }

                    string reportTitleText = (reportType == "Cancel") ? "Cancelled Customer Sales Report" : "Customer Sales Report";
                    return new JsonResult(new
                    {
                        success = true,
                        rows = reportRows,
                        totals = new
                        {
                            totalNetAmount = totalNet,
                            totalDiscountAmount = totalDisc,
                            totalTaxAmount = totalTax,
                            totalAmount = totalTotal
                        },
                        storeInfo = $"Store : {selectedBranchName} {reportTitleText} from {fromDate:dd/MM/yyyy} to {toDate:dd/MM/yyyy}"
                    });
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error generating customer sales report (Normal/Cancel).");
                    return new JsonResult(new { success = false, message = "An error occurred while generating the report." });
                }
            }
            else // Detailed or Summary
            {
                decimal totalAmountSum = 0;
                var sqlBuilder = new StringBuilder(@"
                    WITH RawSales AS (
                        SELECT 
                            s.salesid,
                            b.""BranchName"" AS branchname,
                            COALESCE(st.salestype, 'Unknown') AS salestype,
                            COALESCE(p.paymentmode, 'Unknown') AS paymentmode,
                            s.total AS amount,
                            s.billdate,
                            s.""TenantId"" AS tenantid,
                            s.contactid,
                            s.discount,
                            s.ipaymode AS paymentmodeid,
                            s.salestypeid,
                            s.attid
                        FROM 
                            public.tblsales s
                        JOIN 
                            public.tblbranchmaster b ON s.""TenantId"" = b.""TenantId""
                        LEFT JOIN 
                            public.tblpaymentmode p ON s.ipaymode = p.paymentid
                        LEFT JOIN 
                            public.tblsalestypemaster st ON s.salestypeid = st.salestypeid
                        WHERE 
                            s.""CompanyId"" = @CompanyId
                            AND s.cancelstatus = false
                            AND COALESCE(s.issplit, false) = false

                        UNION ALL

                        SELECT 
                            s.salesid,
                            b.""BranchName"" AS branchname,
                            COALESCE(st.salestype, 'Unknown') AS salestype,
                            COALESCE(pm.paymentmode, 'Unknown') AS paymentmode,
                            tp.amount AS amount,
                            s.billdate,
                            s.""TenantId"" AS tenantid,
                            s.contactid,
                            s.discount,
                            tp.paymentmodeid,
                            s.salestypeid,
                            s.attid
                        FROM 
                            public.tblsales s
                        JOIN 
                            public.tblbranchmaster b ON s.""TenantId"" = b.""TenantId""
                        LEFT JOIN 
                            public.tblsalestypemaster st ON s.salestypeid = st.salestypeid
                        JOIN 
                            public.tbltranspayment tp ON s.salesid = tp.salesid
                        JOIN 
                            public.tblpaymentmode pm ON tp.paymentmodeid = pm.paymentid
                        WHERE 
                            s.""CompanyId"" = @CompanyId
                            AND s.cancelstatus = false
                            AND COALESCE(s.issplit, false) = true
                    )
                ");

                if (reportType == "Summary")
                {
                    sqlBuilder.Append(@"
                        SELECT 
                            branchname,
                            paymentmode,
                            SUM(amount) AS amount
                        FROM RawSales
                        WHERE billdate BETWEEN @FromDate AND @ToDate
                    ");
                }
                else // Detailed
                {
                    sqlBuilder.Append(@"
                        SELECT 
                            branchname,
                            salestype,
                            paymentmode,
                            SUM(amount) AS amount
                        FROM RawSales
                        WHERE billdate BETWEEN @FromDate AND @ToDate
                    ");
                }

                if (!string.IsNullOrEmpty(branchTenantId) && Guid.TryParse(branchTenantId, out var tenantIdVal))
                {
                    sqlBuilder.Append(@" AND tenantid = @TenantId");
                    cmd.Parameters.AddWithValue("@TenantId", tenantIdVal);
                }

                if (paymentModeId.HasValue && paymentModeId.Value > 0)
                {
                    sqlBuilder.Append(@" AND paymentmodeid = @PaymentModeId");
                    cmd.Parameters.AddWithValue("@PaymentModeId", paymentModeId.Value);
                }

                if (salesTypeId.HasValue && salesTypeId.Value > 0)
                {
                    sqlBuilder.Append(@" AND salestypeid = @SalesTypeId");
                    cmd.Parameters.AddWithValue("@SalesTypeId", salesTypeId.Value);
                }

                if (attenderId.HasValue && attenderId.Value > 0)
                {
                    sqlBuilder.Append(@" AND attid = @AttenderId");
                    cmd.Parameters.AddWithValue("@AttenderId", attenderId.Value);
                }

                if (customerId > 0)
                {
                    sqlBuilder.Append(" AND contactid = @CustomerId");
                    cmd.Parameters.AddWithValue("@CustomerId", customerId);
                }

                if (discountOnly)
                {
                    sqlBuilder.Append(" AND discount > 0");
                }

                if (reportType == "Summary")
                {
                    sqlBuilder.Append(@" GROUP BY branchname, paymentmode ORDER BY branchname, paymentmode;");
                }
                else // Detailed
                {
                    sqlBuilder.Append(@" GROUP BY branchname, salestype, paymentmode ORDER BY branchname, salestype, paymentmode;");
                }

                cmd.Connection = con;
                cmd.CommandText = sqlBuilder.ToString();

                try
                {
                    await using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        if (reportType == "Summary")
                        {
                            var row = new
                            {
                                branchName = reader["branchname"].ToString(),
                                paymentMode = reader["paymentmode"].ToString(),
                                amount = Convert.ToDecimal(reader["amount"])
                            };
                            reportRows.Add(row);
                            totalAmountSum += row.amount;
                        }
                        else // Detailed
                        {
                            var row = new
                            {
                                branchName = reader["branchname"].ToString(),
                                salesType = reader["salestype"].ToString(),
                                paymentMode = reader["paymentmode"].ToString(),
                                amount = Convert.ToDecimal(reader["amount"])
                            };
                            reportRows.Add(row);
                            totalAmountSum += row.amount;
                        }
                    }

                    return new JsonResult(new
                    {
                        success = true,
                        rows = reportRows,
                        totals = new
                        {
                            totalAmount = totalAmountSum
                        },
                        storeInfo = $"Store : {selectedBranchName} Customer Sales Report ({reportType}) from {fromDate:dd/MM/yyyy} to {toDate:dd/MM/yyyy}"
                    });
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error generating customer sales report (Detailed/Summary).");
                    return new JsonResult(new { success = false, message = "An error occurred while generating the report." });
                }
            }
        }

        public async Task<JsonResult> OnGetSalesDetailsAsync(int salesId)
        {
            var viewModel = new SalesDetailViewModel();
            var companyId = GetCompanyId();

            if (companyId == Guid.Empty)
            {
                return new JsonResult(new { success = false, message = "Session timeout. Please log in again." });
            }

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string paymentSql = @"
                    SELECT p.paymentmode, s.total, s.netamount, s.tax, s.discount  
                    FROM public.tblsales s
                    LEFT JOIN public.tblpaymentmode p ON s.ipaymode = p.paymentid
                    WHERE s.salesid = @SalesId";

                await using (var cmd = new NpgsqlCommand(paymentSql, con))
                {
                    cmd.Parameters.AddWithValue("@SalesId", salesId);
                    await using var reader = await cmd.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        viewModel.PaymentType = reader.IsDBNull(0) ? "N/A" : reader.GetString(0);
                        viewModel.TotalAmount = reader.IsDBNull(1) ? 0 : reader.GetDecimal(1);
                        viewModel.NetAmount = reader.IsDBNull(2) ? 0 : reader.GetDecimal(2);
                        viewModel.Tax = reader.IsDBNull(3) ? 0 : reader.GetDecimal(3);
                        viewModel.Discount = reader.IsDBNull(4) ? 0 : reader.GetDecimal(4);
                    }
                    else
                    {
                        viewModel.PaymentType = "N/A";
                    }
                }

                const string itemsSql = @"
                    SELECT  
                        i.itemname,  
                        t.quantity,  
                        t.unitprice,  
                        t.amount  
                    FROM  
                        public.tbltranssales t
                    JOIN  
                        public.tblitems i ON t.itemid = i.itemid
                    WHERE  
                        t.salesid = @SalesId  
                        AND i.""CompanyId"" = @CompanyId";

                await using (var cmd = new NpgsqlCommand(itemsSql, con))
                {
                    cmd.Parameters.AddWithValue("@SalesId", salesId);
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);

                    await using var reader = await cmd.ExecuteReaderAsync();

                    Func<string, decimal> getDecimal = (colName) =>
                        !reader.IsDBNull(reader.GetOrdinal(colName)) ? reader.GetDecimal(reader.GetOrdinal(colName)) : 0;

                    while (await reader.ReadAsync())
                    {
                        viewModel.Items.Add(new SalesDetailItem
                        {
                            ProductName = !reader.IsDBNull(reader.GetOrdinal("itemname")) ? reader.GetString(reader.GetOrdinal("itemname")) : "Unknown Item",
                            Quantity = getDecimal("quantity"),
                            UnitPrice = getDecimal("unitprice"),
                            TotalAmount = getDecimal("amount")
                        });
                    }
                }

                return new JsonResult(new { success = true, details = viewModel });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching sales details for salesId {SalesId}", salesId);
                return new JsonResult(new { success = false, message = "Error fetching details." });
            }
        }
    }
}