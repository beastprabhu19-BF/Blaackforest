using System;
using System.Collections.Generic;

namespace BigBakeryERP.Models
{
    /// <summary>
    /// Vendor Order Header - Represents a wholesale order placed by a vendor
    /// </summary>
    public class VendorOrder
    {
        public int VendorOrderId { get; set; }
        public int VendorOrderNo { get; set; }
        public int VendorID { get; set; }
        public DateTime OrderDate { get; set; }
        public DateTime DeliveryDateTime { get; set; }
        public decimal NetAmount { get; set; }
        public decimal Tax { get; set; }
        public decimal TotalAmount { get; set; }
        public string OrderStatus { get; set; } = "Pending";
        public Guid TenantId { get; set; }
        public Guid CompanyId { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime UpdatedAt { get; set; }

        // Navigation properties
        public string? VendorName { get; set; }
        public string? VendorMobile { get; set; }
        public List<TransVendorOrder> Items { get; set; } = new();
    }

    /// <summary>
    /// Vendor Order Line Item - Represents individual items in a vendor order
    /// </summary>
    public class TransVendorOrder
    {
        public int TransVendorOrderID { get; set; }
        public int VendorOrderId { get; set; }
        public int CategoryId { get; set; }
        public int ItemID { get; set; }
        public decimal OrderQuantity { get; set; }
        public decimal Rate { get; set; }
        public decimal Tax { get; set; }
        public decimal ItemAmount { get; set; }
        public Guid TenantId { get; set; }
        public Guid CompanyId { get; set; }

        // Navigation properties
        public string? ItemName { get; set; }
        public string? CategoryName { get; set; }
    }

    /// <summary>
    /// Request DTO for placing a new vendor order
    /// </summary>
    public class PlaceOrderRequest
    {
        public int VendorID { get; set; }
        public DateTime DeliveryDateTime { get; set; }
        public Guid CompanyId { get; set; }
        public List<OrderItemRequest> Items { get; set; } = new List<OrderItemRequest>();
    }

    /// <summary>
    /// Individual item in order request
    /// </summary>
    public class OrderItemRequest
    {
        public int CategoryId { get; set; }
        public int ItemID { get; set; }
        public decimal Quantity { get; set; }
    }

    /// <summary>
    /// Response DTO for order placement
    /// </summary>
    public class PlaceOrderResponse
    {
        public bool Success { get; set; }
        public string Message { get; set; } = string.Empty;
        public int? VendorOrderId { get; set; }
        public int? VendorOrderNo { get; set; }
    }

    /// <summary>
    /// DTO for vendor order list view
    /// </summary>
    public class VendorOrderListDto
    {
        public int VendorOrderId { get; set; }
        public int VendorOrderNo { get; set; }
        public DateTime OrderDate { get; set; }
        public DateTime DeliveryDateTime { get; set; }
        public decimal TotalAmount { get; set; }
        public string OrderStatus { get; set; } = string.Empty;
        public int ItemCount { get; set; }
    }

    /// <summary>
    /// DTO for vendor order details view
    /// </summary>
    public class VendorOrderDetailsDto
    {
        public int VendorOrderId { get; set; }
        public int VendorOrderNo { get; set; }
        public DateTime OrderDate { get; set; }
        public DateTime DeliveryDateTime { get; set; }
        public decimal NetAmount { get; set; }
        public decimal Tax { get; set; }
        public decimal TotalAmount { get; set; }
        public string OrderStatus { get; set; } = string.Empty;
        public string VendorName { get; set; } = string.Empty;
        public string VendorMobile { get; set; } = string.Empty;
        public List<OrderLineItemDto> Items { get; set; } = new();
    }

    /// <summary>
    /// DTO for order line item in details view
    /// </summary>
    public class OrderLineItemDto
    {
        public int TransVendorOrderID { get; set; }
        public string ItemName { get; set; } = string.Empty;
        public string CategoryName { get; set; } = string.Empty;
        public decimal Quantity { get; set; }
        public decimal Rate { get; set; }
        public decimal Tax { get; set; }
        public decimal Amount { get; set; }
    }

    /// <summary>
    /// DTO for catalog item with pricing
    /// </summary>
    public class CatalogItemDto
    {
        public int ItemId { get; set; }
        public string ItemName { get; set; } = string.Empty;
        public int CategoryId { get; set; }
        public string CategoryName { get; set; } = string.Empty;
        public decimal WholesalePrice { get; set; }
        public decimal TaxRate { get; set; }
        public string? ImageUrl { get; set; }
        public string? Description { get; set; }
        public decimal AvailableStock { get; set; }
    }

    /// <summary>
    /// Request to update order status
    /// </summary>
    public class UpdateOrderStatusRequest
    {
        public int VendorOrderId { get; set; }
        public string NewStatus { get; set; } = string.Empty;
    }

    /// <summary>
    /// Request to cancel order
    /// </summary>
    public class CancelOrderRequest
    {
        public int VendorOrderId { get; set; }
        public string Reason { get; set; } = string.Empty;
        public Guid CompanyId { get; set; }
    }
}
