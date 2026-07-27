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
    public class VendorSalesReportRow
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
        public string VendorName { get; set; }
        public string MobileNo { get; set; }
    }

    public class VendorReportTotals
    {
        public decimal TotalNetAmount { get; set; }
        public decimal TotalDiscountAmount { get; set; }
        public decimal TotalAmount { get; set; }
    }

    public class VendorSalesDetailItem
    {
        public string ProductName { get; set; }
        public decimal Quantity { get; set; }
        public decimal UnitPrice { get; set; }
        public decimal TotalAmount { get; set; }
    }

    public class VendorSalesDetailViewModel
    {
        public string PaymentType { get; set; }
        public List<VendorSalesDetailItem> Items { get; set; } = new List<VendorSalesDetailItem>();
    }

    public class VendorSalesReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<VendorSalesReportModel> _logger;

        private readonly ITenantAccessor _tenantAccessor;
        private readonly BigBakeryERP.Services.IPermissionService _permissionService;

        public List<SelectListItem> Branches { get; set; }
        public List<SelectListItem> PaymentModes { get; set; }
        [BindProperty]
        public IEnumerable<SelectListItem> Vendors { get; set; }

        public VendorSalesReportModel(IConfiguration configuration, ILogger<VendorSalesReportModel> logger, ITenantAccessor tenantAccessor, BigBakeryERP.Services.IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb")
                    ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
            Branches = new List<SelectListItem>();
            PaymentModes = new List<SelectListItem>();
            Vendors = new List<SelectListItem>();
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

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/VendorSales_Report"))
            {
                return RedirectToPage("/AccessDenied");
            }
            await Task.WhenAll(
                LoadBranchesAsync(),
                LoadPaymentModesAsync(),
                LoadVendorsAsync()
            );
            return Page();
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

                if (role == "Admin" || role == "SuperAdmin") // Assuming SuperAdmin exists too, just in case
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
                _logger.LogError(ex, "Error loading payment modes for vendor sales report.");
            }
        }

        private async Task LoadVendorsAsync()
        {
            var vendorList = new List<SelectListItem>
            {
                new SelectListItem { Value = "0", Text = "All Vendors" }
            };

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                Vendors = vendorList;
                return;
            }

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // ContactTypeId 3 = Vendor
                const string sql = @"SELECT contactid, companyname, customername, mobileno 
                                     FROM public.tblcontactmaster 
                                     WHERE ""CompanyId"" = @CompanyId 
                                       AND contacttypeid = 3
                                       AND isactive = 'Y'
                                     ORDER BY companyname;";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var compName = reader["companyname"]?.ToString();
                    var custName = reader["customername"]?.ToString();
                    var name = !string.IsNullOrEmpty(compName) ? compName : custName;
                    var mobile = !reader.IsDBNull(reader.GetOrdinal("mobileno")) ? reader.GetString(reader.GetOrdinal("mobileno")) : "N/A";

                    vendorList.Add(new SelectListItem
                    {
                        Value = reader.GetInt32(reader.GetOrdinal("contactid")).ToString(),
                        Text = $"{name} ({mobile})"
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading vendors for vendor sales report.");
            }

            Vendors = vendorList;
        }

        public async Task<JsonResult> OnPostGenerateReportAsync(
            [FromForm] string branchTenantId,
            [FromForm] int? paymentModeId,
            [FromForm] int vendorId,
            [FromForm] DateTime fromDate,
            [FromForm] DateTime toDate,
            [FromForm] bool discountOnly)
        {
            if (!await _permissionService.CanViewAsync(User, "/VendorSales_Report"))
            {
                return new JsonResult(new { success = false, message = "Access Denied" });
            }

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                return new JsonResult(new { success = false, message = "Session timeout. Please log in again." });
            }

            // Ensure non-admin users can only query their own branch
            var role = User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value;
            if (role != "Admin" && role != "SuperAdmin")
            {
                var userTenantId = User.FindFirst("TenantId")?.Value;
                branchTenantId = userTenantId;
            }

            var reportRows = new List<VendorSalesReportRow>();
            var totals = new VendorReportTotals();
            string selectedBranchName = "All Branches";

            // Only Select sales where the Contact is a Vendor
            var sqlBuilder = new StringBuilder(@"
                SELECT  
                    s.salesid,
                    b.""BranchName"",
                    s.billno,
                    s.billdate,
                    s.tax,
                    CASE 
                        WHEN COALESCE(s.issplit, false) = true THEN (
                            SELECT string_agg(pm2.paymentmode || ' (' || tp.amount || ')', ', ')
                            FROM public.tbltranspayment tp
                            JOIN public.tblpaymentmode pm2 ON tp.paymentmodeid = pm2.paymentid
                            WHERE tp.salesid = s.salesid
                        )
                        ELSE p.paymentmode 
                    END AS paymentmode,
                    s.netamount,
                    s.discount,
                    s.total,
                    s.customername,
                    s.mobileno
                FROM  
                    public.tblsales s
                JOIN  
                    public.tblbranchmaster b ON s.""TenantId"" = b.""TenantId""
                LEFT JOIN  
                    public.tblpaymentmode p ON s.ipaymode = p.paymentid
                JOIN
                    public.tblcontactmaster c ON s.contactid = c.contactid
                WHERE  
                    s.""CompanyId"" = @CompanyId
                    AND c.contacttypeid = 3
                    AND s.billdate BETWEEN @FromDate AND @ToDate
                    AND s.cancelstatus = false
            ");

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            await using var cmd = new NpgsqlCommand();

            cmd.Parameters.AddWithValue("@CompanyId", companyId);
            cmd.Parameters.AddWithValue("@FromDate", fromDate.Date);
            cmd.Parameters.AddWithValue("@ToDate", toDate.Date.AddDays(1).AddSeconds(-1));

            if (!string.IsNullOrEmpty(branchTenantId) && Guid.TryParse(branchTenantId, out var tenantId))
            {
                sqlBuilder.Append(@" AND s.""TenantId"" = @TenantId");
                cmd.Parameters.AddWithValue("@TenantId", tenantId);
                selectedBranchName = "Selected Branch";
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

            if (vendorId > 0)
            {
                sqlBuilder.Append(" AND s.contactid = @VendorId");
                cmd.Parameters.AddWithValue("@VendorId", vendorId);
            }

            if (discountOnly)
            {
                sqlBuilder.Append(" AND s.discount > 0");
            }

            sqlBuilder.Append(@" ORDER BY s.billdate DESC, s.billno DESC;");

            cmd.Connection = con;
            cmd.CommandText = sqlBuilder.ToString();

            try
            {
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var row = new VendorSalesReportRow
                    {
                        SalesId = Convert.ToInt32(reader["salesid"]),
                        BranchName = reader["BranchName"].ToString(),
                        BillNo = reader["billno"].ToString(),
                        BillDate = Convert.ToDateTime(reader["billdate"]).ToString("dd/MMM/yyyy"),
                        Tax = Convert.ToDecimal(reader["tax"]),
                        SalesType = reader["paymentmode"]?.ToString() ?? "",
                        NetAmount = Convert.ToDecimal(reader["netamount"]),
                        DiscountAmount = Convert.ToDecimal(reader["discount"]),
                        TotalAmount = Convert.ToDecimal(reader["total"]),
                        VendorName = reader["customername"]?.ToString() ?? "",
                        MobileNo = reader["mobileno"]?.ToString() ?? ""
                    };
                    reportRows.Add(row);

                    totals.TotalNetAmount += row.NetAmount;
                    totals.TotalDiscountAmount += row.DiscountAmount;
                    totals.TotalAmount += row.TotalAmount;
                }

                return new JsonResult(new
                {
                    success = true,
                    rows = reportRows,
                    totals = totals,
                    storeInfo = $"Store : {selectedBranchName} Vendor Sales Report from {fromDate:dd/MM/yyyy} to {toDate:dd/MM/yyyy}"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating vendor sales report.");
                return new JsonResult(new { success = false, message = "An error occurred while generating the report." });
            }
        }

        public async Task<JsonResult> OnGetSalesDetailsAsync(int salesId)
        {
            var viewModel = new VendorSalesDetailViewModel();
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
                    SELECT p.paymentmode  
                    FROM public.tblsales s
                    JOIN public.tblpaymentmode p ON s.ipaymode = p.paymentid
                    WHERE s.salesid = @SalesId";

                await using (var cmd = new NpgsqlCommand(paymentSql, con))
                {
                    cmd.Parameters.AddWithValue("@SalesId", salesId);
                    var result = await cmd.ExecuteScalarAsync();
                    if (result != null && result != DBNull.Value)
                    {
                        viewModel.PaymentType = result.ToString();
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

                    while (await reader.ReadAsync())
                    {
                        viewModel.Items.Add(new VendorSalesDetailItem
                        {
                            ProductName = reader["itemname"]?.ToString() ?? "Unknown Item",
                            Quantity = reader["quantity"] != DBNull.Value ? Convert.ToDecimal(reader["quantity"]) : 0,
                            UnitPrice = reader["unitprice"] != DBNull.Value ? Convert.ToDecimal(reader["unitprice"]) : 0,
                            TotalAmount = reader["amount"] != DBNull.Value ? Convert.ToDecimal(reader["amount"]) : 0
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
