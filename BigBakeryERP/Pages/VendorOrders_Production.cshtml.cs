using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using Microsoft.AspNetCore.Http;

namespace BigBakeryERP.Pages
{
    public class VendorOrderMaster
    {
        public int VendorOrderId { get; set; }
        public int VendorOrderNo { get; set; }
        public DateTime OrderDate { get; set; }
        public DateTime DeliveryDateTime { get; set; }
        public string VendorName { get; set; } = string.Empty;
        public string VendorMobile { get; set; } = string.Empty;
        public decimal NetAmount { get; set; }
        public decimal Tax { get; set; }
        public decimal TotalAmount { get; set; }
        public string OrderStatus { get; set; } = string.Empty;
        public int ItemCount { get; set; }
    }

    public class VendorOrderDetail
    {
        public string CategoryName { get; set; } = string.Empty;
        public string ItemName { get; set; } = string.Empty;
        public decimal Quantity { get; set; }
        public decimal Rate { get; set; }
        public decimal Tax { get; set; }
        public decimal Amount { get; set; }
    }

    public class VendorOrders_ProductionModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<VendorOrders_ProductionModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public List<SelectListItem> Vendors { get; set; }
        public List<SelectListItem> StatusList { get; set; }

        [BindProperty(SupportsGet = true)]
        public DateTime FromDate { get; set; } = DateTime.Today.AddDays(-7);

        [BindProperty(SupportsGet = true)]
        public DateTime ToDate { get; set; } = DateTime.Today;

        [BindProperty(SupportsGet = true)]
        public string SelectedVendor { get; set; } = "";

        [BindProperty(SupportsGet = true)]
        public string SelectedStatus { get; set; } = "";

        public List<VendorOrderMaster> Orders { get; set; }

        public VendorOrders_ProductionModel(
            IConfiguration configuration,
            ILogger<VendorOrders_ProductionModel> logger,
            ITenantAccessor tenantAccessor,
            IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
            Vendors = new List<SelectListItem>();
            StatusList = new List<SelectListItem>();
            Orders = new List<VendorOrderMaster>();
        }

        private Guid GetCompanyId() => _tenantAccessor.Current?.CompanyId ?? Guid.Empty;

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/VendorOrders_Production"))
            {
                return RedirectToPage("/AccessDenied");
            }

            await Task.WhenAll(LoadVendorsAsync(), LoadOrdersAsync());
            LoadStatusList();
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/VendorOrders_Production"))
            {
                return RedirectToPage("/AccessDenied");
            }

            await Task.WhenAll(LoadVendorsAsync(), LoadOrdersAsync());
            LoadStatusList();
            return Page();
        }

        private void LoadStatusList()
        {
            StatusList = new List<SelectListItem>
            {
                new SelectListItem { Value = "", Text = "All Status", Selected = string.IsNullOrEmpty(SelectedStatus) },
                new SelectListItem { Value = "Pending", Text = "Pending", Selected = SelectedStatus == "Pending" },
                new SelectListItem { Value = "Confirmed", Text = "Confirmed", Selected = SelectedStatus == "Confirmed" },
                new SelectListItem { Value = "Processing", Text = "Processing", Selected = SelectedStatus == "Processing" },
                new SelectListItem { Value = "Ready", Text = "Ready", Selected = SelectedStatus == "Ready" },
                new SelectListItem { Value = "Delivered", Text = "Delivered", Selected = SelectedStatus == "Delivered" },
                new SelectListItem { Value = "Cancelled", Text = "Cancelled", Selected = SelectedStatus == "Cancelled" }
            };
        }

        private async Task LoadVendorsAsync()
        {
            Vendors = new List<SelectListItem> { new SelectListItem { Value = "", Text = "All Vendors", Selected = string.IsNullOrEmpty(SelectedVendor) } };
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            const string sql = @"
                SELECT contactid, COALESCE(companyname, customername) as name
                FROM tblcontactmaster
                WHERE ""CompanyId"" = @CompanyId AND contacttypeid = 3
                ORDER BY COALESCE(companyname, customername)";

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var vendorId = reader.GetInt32(0).ToString();
                    Vendors.Add(new SelectListItem { Value = vendorId, Text = reader.GetString(1), Selected = SelectedVendor == vendorId });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading vendors."); }
        }

        private async Task LoadOrdersAsync()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            var sql = @"
                SELECT 
                    vo.VendorOrderId,
                    vo.VendorOrderNo,
                    vo.OrderDate,
                    vo.DeliveryDateTime,
                    COALESCE(c.companyname, c.customername) as VendorName,
                    COALESCE(c.mobileno, '') as VendorMobile,
                    vo.NetAmount,
                    vo.Tax,
                    vo.TotalAmount,
                    vo.OrderStatus,
                    COUNT(tvo.TransVendorOrderID) as ItemCount
                FROM tblVendorOrder vo
                LEFT JOIN tblcontactmaster c ON vo.VendorID = c.contactid
                LEFT JOIN tblTransVendorOrder tvo ON vo.VendorOrderId = tvo.VendorOrderId
                WHERE vo.""CompanyId"" = @CompanyId
                  AND vo.OrderDate::date BETWEEN @FromDate AND @ToDate";

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                await using var cmd = new NpgsqlCommand();
                cmd.Connection = con;
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@FromDate", FromDate.Date);
                cmd.Parameters.AddWithValue("@ToDate", ToDate.Date);

                if (!string.IsNullOrEmpty(SelectedVendor) && int.TryParse(SelectedVendor, out var vendorId))
                {
                    sql += " AND vo.VendorID = @VendorId";
                    cmd.Parameters.AddWithValue("@VendorId", vendorId);
                }

                if (!string.IsNullOrEmpty(SelectedStatus))
                {
                    sql += " AND vo.OrderStatus = @Status";
                    cmd.Parameters.AddWithValue("@Status", SelectedStatus);
                }

                sql += @" GROUP BY vo.VendorOrderId, vo.VendorOrderNo, vo.OrderDate, vo.DeliveryDateTime,
                          c.companyname, c.customername, c.mobileno, vo.NetAmount, vo.Tax, vo.TotalAmount, vo.OrderStatus
                          ORDER BY vo.OrderDate DESC, vo.VendorOrderNo DESC";

                cmd.CommandText = sql;
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    Orders.Add(new VendorOrderMaster
                    {
                        VendorOrderId = reader.GetInt32(0),
                        VendorOrderNo = reader.GetInt32(1),
                        OrderDate = reader.GetDateTime(2),
                        DeliveryDateTime = reader.GetDateTime(3),
                        VendorName = reader.IsDBNull(4) ? "" : reader.GetString(4),
                        VendorMobile = reader.IsDBNull(5) ? "" : reader.GetString(5),
                        NetAmount = reader.GetDecimal(6),
                        Tax = reader.GetDecimal(7),
                        TotalAmount = reader.GetDecimal(8),
                        OrderStatus = reader.GetString(9),
                        ItemCount = Convert.ToInt32(reader.GetInt64(10))
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading vendor orders.");
            }
        }

        public async Task<JsonResult> OnGetOrderDetailsAsync(int orderId)
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty || orderId == 0)
                return new JsonResult(new List<VendorOrderDetail>());

            var details = new List<VendorOrderDetail>();
            const string sql = @"
                SELECT 
                    c.category,
                    i.itemname,
                    tvo.OrderQuantity,
                    tvo.Rate,
                    tvo.Tax,
                    tvo.ItemAmount
                FROM tblTransVendorOrder tvo
                LEFT JOIN tblitems i ON tvo.ItemID = i.itemid
                LEFT JOIN tblcategory c ON tvo.CategoryId = c.categoryid
                WHERE tvo.VendorOrderId = @OrderId";

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@OrderId", orderId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    details.Add(new VendorOrderDetail
                    {
                        CategoryName = reader.IsDBNull(0) ? "" : reader.GetString(0),
                        ItemName = reader.IsDBNull(1) ? "" : reader.GetString(1),
                        Quantity = reader.GetDecimal(2),
                        Rate = reader.GetDecimal(3),
                        Tax = reader.GetDecimal(4),
                        Amount = reader.GetDecimal(5)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching order details for OrderId: {OrderId}", orderId);
            }

            return new JsonResult(details);
        }

        public async Task<JsonResult> OnPostUpdateStatusAsync(int orderId, string newStatus)
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty || orderId == 0 || string.IsNullOrEmpty(newStatus))
                return new JsonResult(new { success = false, message = "Invalid parameters" });

            const string sql = @"
                UPDATE tblVendorOrder
                SET OrderStatus = @Status, UpdatedAt = @UpdatedAt
                WHERE VendorOrderId = @OrderId AND ""CompanyId"" = @CompanyId";

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@Status", newStatus);
                cmd.Parameters.AddWithValue("@UpdatedAt", DateTime.Now);
                cmd.Parameters.AddWithValue("@OrderId", orderId);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                var rowsAffected = await cmd.ExecuteNonQueryAsync();
                return new JsonResult(new { success = rowsAffected > 0, message = rowsAffected > 0 ? "Status updated successfully" : "Order not found" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating order status for OrderId: {OrderId}", orderId);
                return new JsonResult(new { success = false, message = "Error updating status" });
            }
        }

        public IActionResult OnGetStartBilling(int id)
        {
            HttpContext.Session.SetInt32("VendorBilling_OrderId", id);
            return RedirectToPage("VendorBilling_Production");
        }
    }
}
