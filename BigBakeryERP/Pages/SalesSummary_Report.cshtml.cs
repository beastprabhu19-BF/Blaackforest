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
    public class SalesSummaryRow
    {
        public string Item { get; set; }
        public decimal Qty { get; set; }
        public string Branch { get; set; }
        public decimal Rec { get; set; }
    }

    public class SummaryReportTotals
    {
        public decimal TotalNetAmount { get; set; } = 0;
        public decimal TotalDiscountAmount { get; set; } = 0;
        public decimal TotalAmount { get; set; } = 0;
    }

    public class SalesSummaryReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<SalesSummaryReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;

        public List<SelectListItem> Branches { get; set; }

        public SalesSummaryReportModel(IConfiguration configuration, ILogger<SalesSummaryReportModel> logger, ITenantAccessor tenantAccessor)
        {
            _conn = configuration.GetConnectionString("MainDb")
                    ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            Branches = new List<SelectListItem>();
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
            await LoadBranchesAsync();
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

        public async Task<JsonResult> OnPostGenerateSummaryReportAsync(
            [FromForm] string branchTenantId,
            [FromForm] DateTime fromDate,
            [FromForm] DateTime toDate,
            [FromForm] string reportMode)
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
            var totals = new SummaryReportTotals();
            string selectedBranchName = "All Branches";

            Guid? branchIdForHeader = null;
            if (!string.IsNullOrEmpty(branchTenantId) && Guid.TryParse(branchTenantId, out var parsedId))
            {
                branchIdForHeader = parsedId;
            }

            var sqlBuilder = new StringBuilder();
            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            await using var cmd = new NpgsqlCommand();

            cmd.Parameters.AddWithValue("@CompanyId", companyId);
            cmd.Parameters.AddWithValue("@FromDate", fromDate.Date);
            cmd.Parameters.AddWithValue("@ToDate", toDate.Date.AddDays(1).AddSeconds(-1));

            if (branchIdForHeader.HasValue)
            {
                using (var cmdBranchName = new NpgsqlCommand(@"SELECT ""BranchName"" FROM tblbranchmaster WHERE ""TenantId"" = @Tid", con))
                {
                    cmdBranchName.Parameters.AddWithValue("@Tid", branchIdForHeader.Value);
                    var bRes = await cmdBranchName.ExecuteScalarAsync();
                    if (bRes != null) selectedBranchName = bRes.ToString();
                }
            }

            // Base query for detailed reports
            const string detailedSqlBase = @"
                SELECT  
                    b.""BranchName"", s.billno, s.billdate, s.customername, 
                    
                    CASE 
                        WHEN COALESCE(s.issplit, false) = true THEN (
                            SELECT string_agg(pm2.paymentmode || ' (' || tp.amount || ')', ', ')
                            FROM public.tbltranspayment tp
                            JOIN public.tblpaymentmode pm2 ON tp.paymentmodeid = pm2.paymentid
                            WHERE tp.salesid = s.salesid
                        )
                        ELSE p.paymentmode 
                    END AS paymentmode,
                    
                    c.""category"" AS categoryname, i.itemname, 
                    t.quantity, t.unitprice, t.amount
                FROM  
                    public.tbltranssales t
                JOIN public.tblsales s ON t.salesid = s.salesid
                JOIN public.tblitems i ON t.itemid = i.itemid
                JOIN public.tblcategory c ON i.categoryid = c.""categoryid""
                JOIN public.tblbranchmaster b ON s.""TenantId"" = b.""TenantId""
                LEFT JOIN public.tblpaymentmode p ON s.ipaymode = p.paymentid
                WHERE  
                    s.""CompanyId"" = @CompanyId
                    AND s.billdate BETWEEN @FromDate AND @ToDate
                    AND s.cancelstatus = false
            ";

            if (reportMode == "Category" || reportMode == "Product")
            {
                sqlBuilder.Append(detailedSqlBase);
                if (!string.IsNullOrEmpty(branchTenantId) && Guid.TryParse(branchTenantId, out var tenantId))
                {
                    sqlBuilder.Append(@" AND s.""TenantId"" = @TenantId");
                    cmd.Parameters.AddWithValue("@TenantId", tenantId);
                }

                if (reportMode == "Category")
                {
                    sqlBuilder.Append(@" ORDER BY c.""category"", s.billdate, s.billno;");
                }
                else
                {
                    sqlBuilder.Append(@" ORDER BY i.itemname, s.billdate, s.billno;");
                }
            }
            else if (reportMode == "CategoryWiseQty")
            {
                sqlBuilder.Append(@"
                    SELECT  
                        b.""BranchName"" AS Branch, c.""category"" AS Category, SUM(t.quantity) AS Quantity
                    FROM public.tbltranssales t
                    JOIN public.tblsales s ON t.salesid = s.salesid
                    JOIN public.tblitems i ON t.itemid = i.itemid
                    JOIN public.tblcategory c ON i.categoryid = c.""categoryid""
                    JOIN public.tblbranchmaster b ON s.""TenantId"" = b.""TenantId""
                    WHERE s.""CompanyId"" = @CompanyId AND s.billdate BETWEEN @FromDate AND @ToDate AND s.cancelstatus = false
                ");
                if (!string.IsNullOrEmpty(branchTenantId) && Guid.TryParse(branchTenantId, out var tenantId))
                {
                    sqlBuilder.Append(@" AND s.""TenantId"" = @TenantId");
                    cmd.Parameters.AddWithValue("@TenantId", tenantId);
                }
                sqlBuilder.Append(@" GROUP BY b.""BranchName"", c.""category"" ORDER BY b.""BranchName"", c.""category"";");
            }
            else // Default (ProductWiseQty)
            {
                sqlBuilder.Append(@"
                    SELECT  
                        i.itemname AS Item, SUM(t.quantity) AS Qty, b.""BranchName"" AS Branch, 0 AS Rec 
                    FROM public.tbltranssales t
                    JOIN public.tblsales s ON t.salesid = s.salesid
                    JOIN public.tblitems i ON t.itemid = i.itemid
                    JOIN public.tblbranchmaster b ON s.""TenantId"" = b.""TenantId""
                    WHERE s.""CompanyId"" = @CompanyId AND s.billdate BETWEEN @FromDate AND @ToDate AND s.cancelstatus = false
                ");
                if (!string.IsNullOrEmpty(branchTenantId) && Guid.TryParse(branchTenantId, out var tenantId))
                {
                    sqlBuilder.Append(@" AND s.""TenantId"" = @TenantId");
                    cmd.Parameters.AddWithValue("@TenantId", tenantId);
                }
                sqlBuilder.Append(@" GROUP BY i.itemname, b.""BranchName"" ORDER BY Item;");
            }

            cmd.Connection = con;
            cmd.CommandText = sqlBuilder.ToString();

            try
            {
                await using var reader = await cmd.ExecuteReaderAsync();

                if (reportMode == "Category" || reportMode == "Product")
                {
                    string currentGroupKey = null;
                    decimal subQty = 0, subUnitPrice = 0, subSalesAmount = 0;

                    while (await reader.ReadAsync())
                    {
                        string groupName = (reportMode == "Category")
                            ? reader["categoryname"].ToString()
                            : reader["itemname"].ToString();

                        if (groupName != currentGroupKey)
                        {
                            if (currentGroupKey != null)
                            {
                                reportRows.Add(new
                                {
                                    rowType = "subtotal",
                                    quantity = subQty,
                                    unitPrice = subUnitPrice,
                                    salesAmount = subSalesAmount
                                });
                            }

                            string headerText = (reportMode == "Category")
                                ? $"CATEGORY: {groupName}"
                                : $"PRODUCT NAME: {groupName}";
                            reportRows.Add(new
                            {
                                rowType = "header",
                                headerText = headerText
                            });

                            currentGroupKey = groupName;
                            subQty = 0;
                            subUnitPrice = 0;
                            subSalesAmount = 0;
                        }

                        var qty = Convert.ToDecimal(reader["quantity"]);
                        var unitPrice = Convert.ToDecimal(reader["unitprice"]);
                        var salesAmount = Convert.ToDecimal(reader["amount"]);

                        reportRows.Add(new
                        {
                            rowType = "data",
                            branchName = reader["BranchName"].ToString(),
                            billNo = reader["billno"].ToString(),
                            billDate = Convert.ToDateTime(reader["billdate"]).ToString("dd/MMM/yyyy"),
                            customer = reader["customername"].ToString(),
                            paymentMode = reader["paymentmode"].ToString(),
                            category = reader["categoryname"].ToString(),
                            item = reader["itemname"].ToString(),
                            quantity = qty,
                            unitPrice = unitPrice,
                            salesAmount = salesAmount
                        });

                        subQty += qty;
                        subUnitPrice += unitPrice;
                        subSalesAmount += salesAmount;
                    }

                    if (currentGroupKey != null)
                    {
                        reportRows.Add(new
                        {
                            rowType = "subtotal",
                            quantity = subQty,
                            unitPrice = subUnitPrice,
                            salesAmount = subSalesAmount
                        });
                    }
                }
                else if (reportMode == "CategoryWiseQty")
                {
                    while (await reader.ReadAsync())
                    {
                        reportRows.Add(new
                        {
                            branch = reader["Branch"].ToString(),
                            category = reader["Category"].ToString(),
                            quantity = Convert.ToDecimal(reader["Quantity"])
                        });
                    }
                }
                else
                {
                    while (await reader.ReadAsync())
                    {
                        reportRows.Add(new
                        {
                            item = reader["Item"].ToString(),
                            qty = Convert.ToDecimal(reader["Qty"]),
                            branch = reader["Branch"].ToString(),
                            rec = Convert.ToDecimal(reader["Rec"])
                        });
                    }
                }

                // Try to get the branch name for the header if we have a tenant ID
                if (!string.IsNullOrEmpty(branchTenantId) && Guid.TryParse(branchTenantId, out var tid))
                {
                    // We can't easily query again here without closing reader, but we can check if any row has it
                    // Or just leave it as "Selected Branch" if we didn't get it from the dropdown list logic (which we don't have access to here easily without reloading)
                    // A simple query to get branch name would be better if we really need it perfect.
                    // For now, let's just use what we have.
                }

                return new JsonResult(new
                {
                    success = true,
                    reportMode = reportMode,
                    rows = reportRows,
                    totals = totals,
                    storeInfo = $"Store : {selectedBranchName} - Sales Summary from {fromDate:dd/MM/yyyy} to {toDate:dd/MM/yyyy} (Generated: {DateTime.Now:dd/MMM/yyyy HH:mm:ss})"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating sales summary report. Mode: {ReportMode}", reportMode);
                _logger.LogError("Failing SQL: {SQL}", cmd.CommandText);
                return new JsonResult(new { success = false, message = "An error occurred while generating the report." });
            }
        }
    }
}