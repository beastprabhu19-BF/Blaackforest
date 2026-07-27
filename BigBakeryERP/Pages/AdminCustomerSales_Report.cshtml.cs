using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using System.Linq;

namespace BigBakeryERP.Pages
{
    // Model for customer purchase summary
    public class CustomerPurchaseSummary
    {
        public int ContactId { get; set; }
        public string CustomerName { get; set; }
        public string MobileNo { get; set; }
        public string Address { get; set; }
        public decimal TotalPurchase { get; set; }
        public int BillCount { get; set; }
    }

    // Model for branch-wise breakdown
    public class BranchPurchaseBreakdown
    {
        public string BranchName { get; set; }
        public decimal TotalAmount { get; set; }
        public decimal SalesAmount { get; set; }
        public int SalesCount { get; set; }
        public decimal OrderFormAmount { get; set; }
        public int OrderFormCount { get; set; }
    }

    public class AdminCustomerSalesReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<AdminCustomerSalesReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public AdminCustomerSalesReportModel(
            IConfiguration configuration,
            ILogger<AdminCustomerSalesReportModel> logger,
            ITenantAccessor tenantAccessor,
            IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb")
                    ?? throw new ArgumentNullException(nameof(configuration));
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
            _logger.LogWarning("Could not get CompanyId from User claims.");
            return Guid.Empty;
        }

        public async Task<IActionResult> OnGet()
        {
            var accessCheck = await CheckAdminAccess();
            if (accessCheck != null) return accessCheck;
            // Page initialization
            return Page();
        }

        private async Task<IActionResult> CheckAdminAccess()
        {
            if (!User.Identity.IsAuthenticated)
            {
                return new ContentResult
                {
                    ContentType = "text/html",
                    Content = "<script>alert('You don\\'t have access'); window.location.href = '/Home';</script>"
                };
            }

            if (!await _permissionService.CanViewAsync(User, "/AdminCustomerSales_Report"))
            {
                return new ContentResult
                {
                    ContentType = "text/html",
                    Content = "<script>alert('You don\\'t have access'); window.location.href = '/Home';</script>"
                };
            }

            return null; // Access granted
        }

        // Handler to get all customers with their total purchases
        public async Task<JsonResult> OnPostGetCustomersAsync([FromForm] string mobileFilter)
        {
            var accessCheck = await CheckAdminAccess();
            if (accessCheck != null) return new JsonResult(new { success = false, message = "You don't have access" }) { StatusCode = 403 };
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                return new JsonResult(new { success = false, message = "Session timeout. Please log in again." });
            }

            var customers = new List<CustomerPurchaseSummary>();

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Build query to get customer purchase summary grouped by mobile number
                // We use subqueries to aggregate sales and orders separately to avoid Cartesian product
                var sql = @"
                    SELECT 
                        MIN(c.contactid) as contactid,
                        MIN(c.customername) as customername,
                        c.mobileno,
                        MIN(c.address) as address,
                        COALESCE(SUM(s_agg.sales_total), 0) + COALESCE(SUM(o_agg.order_total), 0) AS totalpurchase,
                        COALESCE(SUM(s_agg.bill_count), 0) + COALESCE(SUM(o_agg.order_count), 0) AS billcount
                    FROM public.tblcontactmaster c
                    LEFT JOIN (
                        SELECT contactid, SUM(total) as sales_total, COUNT(billno) as bill_count
                        FROM public.tblsales
                        WHERE ""CompanyId"" = @CompanyId
                          AND cancelstatus = false
                        GROUP BY contactid
                    ) s_agg ON s_agg.contactid = c.contactid
                    LEFT JOIN (
                        SELECT contactid, SUM(total) as order_total, COUNT(orderno) as order_count
                        FROM public.tblorder
                        WHERE ""CompanyId"" = @CompanyId
                          AND (iscancel IS NULL OR iscancel != 1)
                        GROUP BY contactid
                    ) o_agg ON o_agg.contactid = c.contactid
                    WHERE c.""CompanyId"" = @CompanyId";

                // Add mobile filter if provided
                if (!string.IsNullOrWhiteSpace(mobileFilter))
                {
                    sql += " AND c.mobileno LIKE @MobileFilter";
                }

                sql += @"
                    GROUP BY c.mobileno
                    ORDER BY MIN(c.customername)";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                if (!string.IsNullOrWhiteSpace(mobileFilter))
                {
                    cmd.Parameters.AddWithValue("@MobileFilter", $"%{mobileFilter}%");
                }

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    customers.Add(new CustomerPurchaseSummary
                    {
                        ContactId = reader.GetInt32(reader.GetOrdinal("contactid")),
                        CustomerName = !reader.IsDBNull(reader.GetOrdinal("customername"))
                            ? reader.GetString(reader.GetOrdinal("customername"))
                            : "N/A",
                        MobileNo = !reader.IsDBNull(reader.GetOrdinal("mobileno"))
                            ? reader.GetString(reader.GetOrdinal("mobileno"))
                            : "N/A",
                        Address = !reader.IsDBNull(reader.GetOrdinal("address"))
                            ? reader.GetString(reader.GetOrdinal("address"))
                            : "N/A",
                        TotalPurchase = reader.GetDecimal(reader.GetOrdinal("totalpurchase")),
                        BillCount = reader.GetInt32(reader.GetOrdinal("billcount"))
                    });
                }

                return new JsonResult(new { success = true, customers = customers });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching customer purchase data.");
                return new JsonResult(new { success = false, message = "An error occurred while fetching customer data." });
            }
        }

        // Handler to get branch-wise breakdown for a specific customer by mobile number
        public async Task<JsonResult> OnGetBranchBreakdownAsync(string mobileNo)
        {
            var accessCheck = await CheckAdminAccess();
            if (accessCheck != null) return new JsonResult(new { success = false, message = "You don't have access" }) { StatusCode = 403 };
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                return new JsonResult(new { success = false, message = "Session timeout. Please log in again." });
            }

            var breakdown = new List<BranchPurchaseBreakdown>();

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Query to get branch-wise breakdown using mobile number
                // We use subqueries to aggregate sales and orders separately to avoid Cartesian product
                var sql = @"
                    SELECT 
                        b.""BranchName"",
                        COALESCE(s_agg.sales_total, 0) AS salesamount,
                        COALESCE(s_agg.sales_count, 0) AS salescount,
                        COALESCE(o_agg.order_total, 0) AS orderformamount,
                        COALESCE(o_agg.order_count, 0) AS orderformcount
                    FROM public.tblbranchmaster b
                    LEFT JOIN (
                        SELECT ""TenantId"", SUM(total) as sales_total, COUNT(billno) as sales_count
                        FROM public.tblsales
                        WHERE mobileno = @MobileNo 
                          AND ""CompanyId"" = @CompanyId
                          AND cancelstatus = false
                        GROUP BY ""TenantId""
                    ) s_agg ON b.""TenantId"" = s_agg.""TenantId""
                    LEFT JOIN (
                        SELECT o.""TenantId"", SUM(o.total) as order_total, COUNT(o.orderno) as order_count
                        FROM public.tblorder o
                        JOIN public.tblcontactmaster c ON o.contactid = c.contactid
                        WHERE c.mobileno = @MobileNo
                          AND o.""CompanyId"" = @CompanyId
                          AND (o.iscancel IS NULL OR o.iscancel != 1)
                        GROUP BY o.""TenantId""
                    ) o_agg ON b.""TenantId"" = o_agg.""TenantId""
                    WHERE b.""CompanyId"" = @CompanyId
                      AND (COALESCE(s_agg.sales_total, 0) + COALESCE(o_agg.order_total, 0)) > 0
                    ORDER BY b.""BranchName""";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@MobileNo", mobileNo);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var salesAmount = reader.GetDecimal(reader.GetOrdinal("salesamount"));
                    var salesCount = reader.GetInt32(reader.GetOrdinal("salescount"));
                    var orderFormAmount = reader.GetDecimal(reader.GetOrdinal("orderformamount"));
                    var orderFormCount = reader.GetInt32(reader.GetOrdinal("orderformcount"));

                    breakdown.Add(new BranchPurchaseBreakdown
                    {
                        BranchName = reader.GetString(reader.GetOrdinal("BranchName")),
                        SalesAmount = salesAmount,
                        SalesCount = salesCount,
                        OrderFormAmount = orderFormAmount,
                        OrderFormCount = orderFormCount,
                        TotalAmount = salesAmount + orderFormAmount
                    });
                }

                return new JsonResult(new { success = true, breakdown = breakdown });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching branch breakdown for mobile {MobileNo}", mobileNo);
                return new JsonResult(new { success = false, message = "An error occurred while fetching branch breakdown." });
            }
        }
    }
}
