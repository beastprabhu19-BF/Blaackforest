using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using BigBakeryERP.Models;
using BigBakeryERP.Api.Services;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace BigBakeryERP.Pages.Api
{
    [IgnoreAntiforgeryToken]
    public class VendorOrderApiModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<VendorOrderApiModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;

        public VendorOrderApiModel(
            IConfiguration configuration,
            ILogger<VendorOrderApiModel> logger,
            ITenantAccessor tenantAccessor)
        {
            _conn = configuration.GetConnectionString("MainDb")
                ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
        }

        private Guid GetCompanyId(Guid? passedId = null)
        {
            if (passedId.HasValue && passedId.Value != Guid.Empty)
                return passedId.Value;

            var tenant = _tenantAccessor.Current;
            if (tenant != null)
            {
                return tenant.CompanyId;
            }
            return Guid.Empty;
        }



        /// <summary>
        /// GET: Get all product categories
        /// </summary>
        public async Task<IActionResult> OnGetCategoriesAsync(Guid? companyId)
        {
            try
            {
                var targetCompanyId = GetCompanyId(companyId);
                if (targetCompanyId == Guid.Empty)
                    return new JsonResult(new { error = "Invalid session" });

                var categories = new List<object>();

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT categoryid, category, ""CatType""
                    FROM tblcategory
                    WHERE ""CompanyId"" = @CompanyId
                    ORDER BY category";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", targetCompanyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    categories.Add(new
                    {
                        id = reader.GetInt32(0),
                        name = reader.GetString(1),
                        catType = reader.IsDBNull(2) ? "" : reader.GetString(2)
                    });
                }

                return new JsonResult(new { success = true, data = categories });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting categories");
                return new JsonResult(new { success = false, error = ex.Message });
            }
        }

        /// <summary>
        /// GET: Get items by category with wholesale pricing
        /// </summary>
        public async Task<IActionResult> OnGetItemsAsync(int categoryId, Guid? companyId)
        {
            try
            {
                var targetCompanyId = GetCompanyId(companyId);
                // For mobile app which bypasses middleware, we might not have tenantId. 
                // We should use CompanyId for filtering. Stock table needs TenantId though...
                // Assuming for now simple company-wide stock or relying on the fact that 
                // mobile app users belong to a specific tenant which we need to resolve/lookup if missing.
                // However, for now, let's proceed with CompanyId.
                
                if (targetCompanyId == Guid.Empty)
                    return new JsonResult(new { error = "Invalid session" });

                var items = new List<CatalogItemDto>();

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT 
                        i.itemid,
                        i.itemname,
                        i.categoryid,
                        c.category,
                        COALESCE(i.mrpprice, 0) AS wholesaleprice,
                        COALESCE(i.taxrate, 0) AS taxrate,
                        i.description,
                        COALESCE(CAST(s.quantity AS NUMERIC), 0) AS stock
                    FROM tblitems i
                    LEFT JOIN tblcategory c ON i.categoryid = c.categoryid AND i.""CompanyId"" = c.""CompanyId""
                    LEFT JOIN tblstock s ON i.itemid = s.itemid -- AND s.""TenantId"" = @TenantId  <-- Removed TenantId check for now if null
                    WHERE i.""CompanyId"" = @CompanyId
                      AND i.categoryid = @CategoryId
                    ORDER BY i.itemname";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", targetCompanyId);
                // cmd.Parameters.AddWithValue("@TenantId", tenantId.Value); 
                cmd.Parameters.AddWithValue("@CategoryId", categoryId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    items.Add(new CatalogItemDto
                    {
                        ItemId = reader.GetInt32(0),
                        ItemName = reader.GetString(1),
                        CategoryId = reader.GetInt32(2),
                        CategoryName = reader.IsDBNull(3) ? "" : reader.GetString(3),
                        WholesalePrice = reader.GetDecimal(4),
                        TaxRate = reader.GetDecimal(5),
                        Description = reader.IsDBNull(6) ? null : reader.GetString(6),
                        AvailableStock = reader.GetDecimal(7)
                    });
                }

                return new JsonResult(new { success = true, data = items });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting items");
                return new JsonResult(new { success = false, error = ex.Message });
            }
        }

        /// <summary>
        /// GET: Search items by name
        /// </summary>
        public async Task<IActionResult> OnGetSearchItemsAsync(string term, Guid? companyId)
        {
            try
            {
                var targetCompanyId = GetCompanyId(companyId);
                // var tenantId = GetTenantId();

                if (targetCompanyId == Guid.Empty || string.IsNullOrWhiteSpace(term))
                    return new JsonResult(new { success = true, data = new List<object>() });

                var items = new List<CatalogItemDto>();

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT 
                        i.itemid,
                        i.itemname,
                        i.categoryid,
                        c.category,
                        COALESCE(i.mrpprice, 0) AS wholesaleprice,
                        COALESCE(i.taxrate, 0) AS taxrate,
                        i.description,
                        COALESCE(CAST(s.quantity AS NUMERIC), 0) AS stock
                    FROM tblitems i
                    LEFT JOIN tblcategory c ON i.categoryid = c.categoryid AND i.""CompanyId"" = c.""CompanyId""
                    LEFT JOIN tblstock s ON i.itemid = s.itemid -- AND s.""TenantId"" = @TenantId
                    WHERE i.""CompanyId"" = @CompanyId
                      AND LOWER(i.itemname) LIKE LOWER(@Search)
                    ORDER BY i.itemname
                    LIMIT 50";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", targetCompanyId);
                // cmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
                cmd.Parameters.AddWithValue("@Search", $"%{term.Trim()}%");

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    items.Add(new CatalogItemDto
                    {
                        ItemId = reader.GetInt32(0),
                        ItemName = reader.GetString(1),
                        CategoryId = reader.GetInt32(2),
                        CategoryName = reader.IsDBNull(3) ? "" : reader.GetString(3),
                        WholesalePrice = reader.GetDecimal(4),
                        TaxRate = reader.GetDecimal(5),
                        Description = reader.IsDBNull(6) ? null : reader.GetString(6),
                        AvailableStock = reader.GetDecimal(7)
                    });
                }

                return new JsonResult(new { success = true, data = items });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error searching items");
                return new JsonResult(new { success = false, error = ex.Message });
            }
        }

        /// <summary>
        /// POST: Place a new vendor order
        /// </summary>
        public async Task<IActionResult> OnPostPlaceOrderAsync([FromBody] PlaceOrderRequest request)
        {
            try
            {
                var targetCompanyId = GetCompanyId(request.CompanyId);
                if (targetCompanyId == Guid.Empty)
                    return new JsonResult(new { success = false, error = "Invalid session" });

                if (request == null || request.Items == null || request.Items.Count == 0)
                    return new JsonResult(new { success = false, error = "No items in order" });

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                await using var transaction = await con.BeginTransactionAsync();

                try
                {
                    // Get next order number
                    const string getOrderNoSql = "SELECT NEXTVAL('seq_vendororderno')";
                    int vendorOrderNo;
                    await using (var cmd = new NpgsqlCommand(getOrderNoSql, con, transaction))
                    {
                        vendorOrderNo = Convert.ToInt32(await cmd.ExecuteScalarAsync());
                    }

                    // Calculate totals
                    decimal netAmount = 0;
                    decimal totalTax = 0;
                    var orderItems = new List<(int categoryId, int itemId, decimal qty, decimal rate, decimal taxRate)>();

                    // Fetch item details and calculate amounts
                    foreach (var item in request.Items)
                    {
                        const string itemSql = @"
                            SELECT COALESCE(mrpprice, 0), COALESCE(taxrate, 0)
                            FROM tblitems
                            WHERE itemid = @ItemId AND ""CompanyId"" = @CompanyId";

                        await using var itemCmd = new NpgsqlCommand(itemSql, con, transaction);
                        itemCmd.Parameters.AddWithValue("@ItemId", item.ItemID);
                        itemCmd.Parameters.AddWithValue("@CompanyId", targetCompanyId);

                        await using var reader = await itemCmd.ExecuteReaderAsync();
                        if (await reader.ReadAsync())
                        {
                            decimal rate = reader.GetDecimal(0);
                            decimal taxRate = reader.GetDecimal(1);
                            
                            // Rate is inclusive of tax
                            decimal itemTotalInclusive = rate * item.Quantity;
                            
                            // Calculate tax component using reverse calculation: Tax = Total - (Total / (1 + Rate/100))
                            decimal itemTax = itemTotalInclusive - (itemTotalInclusive / (1 + (taxRate / 100)));
                            decimal itemTotalNet = itemTotalInclusive - itemTax;

                            // We store the Net Amount as the total excluding tax
                            netAmount += itemTotalNet;
                            totalTax += itemTax;

                            orderItems.Add((item.CategoryId, item.ItemID, item.Quantity, rate, taxRate));
                        }
                    }

                    decimal totalAmount = netAmount + totalTax;

                    // Insert order header
                    const string insertOrderSql = @"
                        INSERT INTO tblVendorOrder (
                            VendorOrderNo, VendorID, OrderDate, DeliveryDateTime,
                            NetAmount, Tax, TotalAmount, OrderStatus,
                            ""CompanyId"", CreatedAt, UpdatedAt
                        )
                        VALUES (
                            @VendorOrderNo, @VendorID, @OrderDate, @DeliveryDateTime,
                            @NetAmount, @Tax, @TotalAmount, @OrderStatus,
                            @CompanyId, @CreatedAt, @UpdatedAt
                        )
                        RETURNING VendorOrderId";

                    int vendorOrderId;
                    await using (var cmd = new NpgsqlCommand(insertOrderSql, con, transaction))
                    {
                        cmd.Parameters.AddWithValue("@VendorOrderNo", vendorOrderNo);
                        cmd.Parameters.AddWithValue("@VendorID", request.VendorID);
                        cmd.Parameters.AddWithValue("@OrderDate", DateTime.Now);
                        cmd.Parameters.AddWithValue("@DeliveryDateTime", request.DeliveryDateTime);
                        cmd.Parameters.AddWithValue("@NetAmount", netAmount);
                        cmd.Parameters.AddWithValue("@Tax", totalTax);
                        cmd.Parameters.AddWithValue("@TotalAmount", totalAmount);
                        cmd.Parameters.AddWithValue("@OrderStatus", "Pending");
                        cmd.Parameters.AddWithValue("@CompanyId", targetCompanyId);
                        cmd.Parameters.AddWithValue("@CreatedAt", DateTime.Now);
                        cmd.Parameters.AddWithValue("@UpdatedAt", DateTime.Now);

                        vendorOrderId = Convert.ToInt32(await cmd.ExecuteScalarAsync());
                    }

                    // Insert order items
                    const string insertItemSql = @"
                        INSERT INTO tblTransVendorOrder (
                            VendorOrderId, CategoryId, ItemID, OrderQuantity,
                            Rate, Tax, ItemAmount, ""CompanyId""
                        )
                        VALUES (
                            @VendorOrderId, @CategoryId, @ItemID, @OrderQuantity,
                            @Rate, @Tax, @ItemAmount, @CompanyId
                        )";

                    foreach (var (categoryId, itemId, qty, rate, taxRate) in orderItems)
                    {
                        // Re-calculate checks to ensure consistency
                        decimal itemTotalInclusive = rate * qty;
                        decimal itemTax = itemTotalInclusive - (itemTotalInclusive / (1 + (taxRate / 100)));
                        
                        await using var cmd = new NpgsqlCommand(insertItemSql, con, transaction);
                        cmd.Parameters.AddWithValue("@VendorOrderId", vendorOrderId);
                        cmd.Parameters.AddWithValue("@CategoryId", categoryId);
                        cmd.Parameters.AddWithValue("@ItemID", itemId);
                        cmd.Parameters.AddWithValue("@OrderQuantity", qty);
                        cmd.Parameters.AddWithValue("@Rate", rate);
                        cmd.Parameters.AddWithValue("@Tax", itemTax);
                        // ItemAmount in tblTransVendorOrder is commonly the total amount for line item
                        cmd.Parameters.AddWithValue("@ItemAmount", itemTotalInclusive);
                        cmd.Parameters.AddWithValue("@CompanyId", targetCompanyId);

                        await cmd.ExecuteNonQueryAsync();
                    }

                    await transaction.CommitAsync();

                    return new JsonResult(new PlaceOrderResponse
                    {
                        Success = true,
                        Message = "Order placed successfully",
                        VendorOrderId = vendorOrderId,
                        VendorOrderNo = vendorOrderNo
                    });
                }
                catch (Exception ex)
                {
                    await transaction.RollbackAsync();
                    _logger.LogError(ex, "Error placing order");
                    return new JsonResult(new PlaceOrderResponse
                    {
                        Success = false,
                        Message = $"Failed to place order: {ex.Message}"
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in PlaceOrder");
                return new JsonResult(new PlaceOrderResponse
                {
                    Success = false,
                    Message = $"Error: {ex.Message}"
                });
            }
        }

        /// <summary>
        /// GET: Get vendor's order history
        /// </summary>
        public async Task<IActionResult> OnGetMyOrdersAsync(int vendorId, Guid? companyId)
        {
            try
            {
                var targetCompanyId = GetCompanyId(companyId);
                // var tenantId = GetTenantId();

                if (targetCompanyId == Guid.Empty)
                    return new JsonResult(new { success = false, error = "Invalid session" });

                var orders = new List<VendorOrderListDto>();

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT 
                        vo.VendorOrderId,
                        vo.VendorOrderNo,
                        vo.OrderDate,
                        vo.DeliveryDateTime,
                        vo.TotalAmount,
                        vo.OrderStatus,
                        COUNT(tvo.TransVendorOrderID) as ItemCount
                    FROM tblVendorOrder vo
                    LEFT JOIN tblTransVendorOrder tvo ON vo.VendorOrderId = tvo.VendorOrderId
                    WHERE vo.VendorID = @VendorId
                      AND vo.""CompanyId"" = @CompanyId
                      -- AND vo.""TenantId"" = @TenantId
                    GROUP BY vo.VendorOrderId, vo.VendorOrderNo, vo.OrderDate, 
                             vo.DeliveryDateTime, vo.TotalAmount, vo.OrderStatus
                    ORDER BY vo.OrderDate DESC";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@VendorId", vendorId);
                cmd.Parameters.AddWithValue("@CompanyId", targetCompanyId);
                // cmd.Parameters.AddWithValue("@TenantId", tenantId.Value);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    orders.Add(new VendorOrderListDto
                    {
                        VendorOrderId = reader.GetInt32(0),
                        VendorOrderNo = reader.GetInt32(1),
                        OrderDate = reader.GetDateTime(2),
                        DeliveryDateTime = reader.GetDateTime(3),
                        TotalAmount = reader.GetDecimal(4),
                        OrderStatus = reader.GetString(5),
                        ItemCount = Convert.ToInt32(reader.GetInt64(6))
                    });
                }

                return new JsonResult(new { success = true, data = orders });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting orders");
                return new JsonResult(new { success = false, error = ex.Message });
            }
        }

        /// <summary>
        /// GET: Get order details
        /// </summary>
        public async Task<IActionResult> OnGetOrderDetailsAsync(int orderId, Guid? companyId)
        {
            try
            {
                var targetCompanyId = GetCompanyId(companyId);
                // var tenantId = GetTenantId();

                if (targetCompanyId == Guid.Empty)
                    return new JsonResult(new { success = false, error = "Invalid session" });

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Get order header
                const string orderSql = @"
                    SELECT 
                        vo.VendorOrderId, vo.VendorOrderNo, vo.OrderDate, vo.DeliveryDateTime,
                        vo.NetAmount, vo.Tax, vo.TotalAmount, vo.OrderStatus,
                        c.companyname, c.customername, c.mobileno
                    FROM tblVendorOrder vo
                    LEFT JOIN tblcontactmaster c ON vo.VendorID = c.contactid
                    WHERE vo.VendorOrderId = @OrderId
                      AND vo.""CompanyId"" = @CompanyId
                      -- AND vo.""TenantId"" = @TenantId";

                VendorOrderDetailsDto? orderDetails = null;

                await using (var cmd = new NpgsqlCommand(orderSql, con))
                {
                    cmd.Parameters.AddWithValue("@OrderId", orderId);
                    cmd.Parameters.AddWithValue("@CompanyId", targetCompanyId);
                    // cmd.Parameters.AddWithValue("@TenantId", tenantId.Value);

                    await using var reader = await cmd.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        string vendorName = reader.IsDBNull(8) ? "" : reader.GetString(8);
                        if (string.IsNullOrEmpty(vendorName))
                            vendorName = reader.IsDBNull(9) ? "" : reader.GetString(9);

                        orderDetails = new VendorOrderDetailsDto
                        {
                            VendorOrderId = reader.GetInt32(0),
                            VendorOrderNo = reader.GetInt32(1),
                            OrderDate = reader.GetDateTime(2),
                            DeliveryDateTime = reader.GetDateTime(3),
                            NetAmount = reader.GetDecimal(4),
                            Tax = reader.GetDecimal(5),
                            TotalAmount = reader.GetDecimal(6),
                            OrderStatus = reader.GetString(7),
                            VendorName = vendorName,
                            VendorMobile = reader.IsDBNull(10) ? "" : reader.GetString(10)
                        };
                    }
                }

                if (orderDetails == null)
                    return new JsonResult(new { success = false, error = "Order not found" });

                // Get order items
                const string itemsSql = @"
                    SELECT 
                        tvo.TransVendorOrderID,
                        i.itemname,
                        c.category,
                        tvo.OrderQuantity,
                        tvo.Rate,
                        tvo.Tax,
                        tvo.ItemAmount
                    FROM tblTransVendorOrder tvo
                    LEFT JOIN tblitems i ON tvo.ItemID = i.itemid
                    LEFT JOIN tblcategory c ON tvo.CategoryId = c.categoryid
                    WHERE tvo.VendorOrderId = @OrderId";

                await using (var cmd = new NpgsqlCommand(itemsSql, con))
                {
                    cmd.Parameters.AddWithValue("@OrderId", orderId);

                    await using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        orderDetails.Items.Add(new OrderLineItemDto
                        {
                            TransVendorOrderID = reader.GetInt32(0),
                            ItemName = reader.IsDBNull(1) ? "" : reader.GetString(1),
                            CategoryName = reader.IsDBNull(2) ? "" : reader.GetString(2),
                            Quantity = reader.GetDecimal(3),
                            Rate = reader.GetDecimal(4),
                            Tax = reader.GetDecimal(5),
                            Amount = reader.GetDecimal(6)
                        });
                    }
                }

                return new JsonResult(new { success = true, data = orderDetails });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting order details");
                return new JsonResult(new { success = false, error = ex.Message });
            }
        }

        /// <summary>
        /// PUT: Cancel order
        /// </summary>
        public async Task<IActionResult> OnPutCancelOrderAsync([FromBody] CancelOrderRequest request)
        {
            try
            {
                var targetCompanyId = GetCompanyId(request.CompanyId);
                // var tenantId = GetTenantId();

                if (targetCompanyId == Guid.Empty)
                    return new JsonResult(new { success = false, error = "Invalid session" });

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Check if order can be cancelled (only Pending orders)
                const string checkSql = @"
                    SELECT OrderStatus 
                    FROM tblVendorOrder 
                    WHERE VendorOrderId = @OrderId 
                      AND ""CompanyId"" = @CompanyId 
                      -- AND ""TenantId"" = @TenantId";

                string? currentStatus = null;
                await using (var cmd = new NpgsqlCommand(checkSql, con))
                {
                    cmd.Parameters.AddWithValue("@OrderId", request.VendorOrderId);
                    cmd.Parameters.AddWithValue("@CompanyId", targetCompanyId);
                    // cmd.Parameters.AddWithValue("@TenantId", tenantId.Value);

                    var result = await cmd.ExecuteScalarAsync();
                    currentStatus = result?.ToString();
                }

                if (currentStatus == null)
                    return new JsonResult(new { success = false, error = "Order not found" });

                if (currentStatus != "Pending")
                    return new JsonResult(new { success = false, error = $"Cannot cancel order with status: {currentStatus}" });

                // Update order status
                const string updateSql = @"
                    UPDATE tblVendorOrder 
                    SET OrderStatus = 'Cancelled', UpdatedAt = @UpdatedAt
                    WHERE VendorOrderId = @OrderId";

                await using (var cmd = new NpgsqlCommand(updateSql, con))
                {
                    cmd.Parameters.AddWithValue("@OrderId", request.VendorOrderId);
                    cmd.Parameters.AddWithValue("@UpdatedAt", DateTime.Now);

                    await cmd.ExecuteNonQueryAsync();
                }

                return new JsonResult(new { success = true, message = "Order cancelled successfully" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error cancelling order");
                return new JsonResult(new { success = false, error = ex.Message });
            }
        }

        /// <summary>
        /// GET: Get vendor profile
        /// </summary>
        public async Task<IActionResult> OnGetVendorProfileAsync(int vendorId, Guid? companyId)
        {
            try
            {
                var targetCompanyId = GetCompanyId(companyId);

                if (targetCompanyId == Guid.Empty)
                    return new JsonResult(new { success = false, error = "Invalid session" });
                
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT 
                        contactid, companyname, customername, mobileno,
                        email, address, city, state, pincode
                    FROM tblcontactmaster
                    WHERE contactid = @VendorId
                      AND contacttypeid = 3
                      AND ""CompanyId"" = @CompanyId";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@VendorId", vendorId);
                cmd.Parameters.AddWithValue("@CompanyId", targetCompanyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                if (await reader.ReadAsync())
                {
                    string name = reader.IsDBNull(1) ? "" : reader.GetString(1);
                    if (string.IsNullOrEmpty(name))
                        name = reader.IsDBNull(2) ? "" : reader.GetString(2);

                    var profile = new
                    {
                        vendorId = reader.GetInt32(0),
                        name = name,
                        mobile = reader.IsDBNull(3) ? "" : reader.GetString(3),
                        email = reader.IsDBNull(4) ? "" : reader.GetString(4),
                        address = reader.IsDBNull(5) ? "" : reader.GetString(5),
                        city = reader.IsDBNull(6) ? "" : reader.GetString(6),
                        state = reader.IsDBNull(7) ? "" : reader.GetString(7),
                        pincode = reader.IsDBNull(8) ? "" : reader.GetString(8)
                    };

                    return new JsonResult(new { success = true, data = profile });
                }

                return new JsonResult(new { success = false, error = "Vendor not found" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting vendor profile");
                return new JsonResult(new { success = false, error = ex.Message });
            }
        }
    }
}
