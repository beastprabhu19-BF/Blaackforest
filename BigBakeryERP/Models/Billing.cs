using System;
using System.ComponentModel.DataAnnotations;

namespace BigBakeryERP.Models
{
    public class Billing
    {
        [Key]
        public int SalesId { get; set; }
        public Guid CompanyId { get; set; }
        public Guid? TenantId { get; set; }
        public string? BillNo { get; set; }
        public DateTime? BillDate { get; set; }
        public int? ContactId { get; set; } // replaces CustomerId

        public decimal? Total { get; set; }
        public decimal? Tax { get; set; }
        public decimal? NetAmount { get; set; }
        public decimal? Discount { get; set; }
        public bool? IEdit { get; set; }
        public int? ContactTypeId { get; set; }
        public decimal? Advance { get; set; }
        public string? OrderNo { get; set; }
        public string? Messege { get; set; }
        public DateTime? DeliveryDate { get; set; }
        public TimeSpan? DeilveryTime { get; set; }
        public string? OrderTakenBy { get; set; }
        public string? Notes { get; set; }
        public int? IPayMode { get; set; }
        public string? PayMode { get; set; }
        public bool? CancelStatus { get; set; }
        public decimal? CashPaid { get; set; }
        public decimal? Balance { get; set; }
        public string? Reference { get; set; }
        public bool? IsTransfer { get; set; }
        public string? Provider { get; set; }
        public bool? Approved { get; set; }
        public int? EmpId { get; set; }
        public string? AttenderNameInput { get; set; } // New property for attender name input
        public int? AttId { get; set; } // New property for Attender ID
        public string? Reason { get; set; }
        public DateTime? CancelTime { get; set; }
        public decimal? Cgst { get; set; }
        public decimal? Sgst { get; set; }
        public decimal? STotal { get; set; }
        public decimal? RoundOff { get; set; }
        public decimal? SaleTypeMargin { get; set; }
        public decimal? GstMargin { get; set; }
        public int? SalesTypeId { get; set; }
        public bool? IsNormal { get; set; }
        public string? SalesOrder { get; set; }
        public string? KotTblNo { get; set; }
        public bool? IsPrint { get; set; }
        public decimal? OnlineAmount { get; set; }
        public string? CustomerName { get; set; }
        public string? MobileNo { get; set; }
        public int? OldCustomerId { get; set; }
        public DateTime? SyncDate { get; set; }
        public string? GstBill { get; set; }
        public string? Status { get; set; }
        public string? BillCode { get; set; }
        public string? BillTaxSetting { get; set; }
        public string? CurrencyType { get; set; }
        public decimal? OCgst { get; set; }
        public decimal? OSgst { get; set; }
        public decimal? OTotal { get; set; }
        public decimal? OTax { get; set; }
        public decimal? ODiscount { get; set; }
        public decimal? ReceiptAmount { get; set; }
        public decimal? OCess { get; set; }
        public decimal? Cess { get; set; }
        public string? DiscountType { get; set; }
        public int? PrintCount { get; set; }
        public bool? IsTransferCancel { get; set; }
        public bool? IsPaymentChanged { get; set; }
        public bool? IsPaymentStatus { get; set; }
        public int? ItemId { get; set; }
        public bool? IsSplit { get; set; }

    }
}