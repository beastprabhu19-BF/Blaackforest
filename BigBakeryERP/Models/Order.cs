using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace BigBakeryERP.Models
{
    [Table("tblorder")]
    public class Order
    {
        [Key]
        [Column("orderid")]
        public int OrderId { get; set; }

        [Column("billno")]
        public int? BillNo { get; set; }

        [Column("orderno")]
        public int? OrderNo { get; set; }

        [Column("orderdate")]
        public DateTime OrderDate { get; set; }

        [Column("deliverydate")]
        public DateTime? DeliveryDate { get; set; }

        [Column("total")]
        public decimal? Total { get; set; }

        [Column("netamount")]
        public decimal? NetAmount { get; set; }

        [Column("advancedate")]
        public DateTime? AdvanceDate { get; set; }

        [Column("advance")]
        public decimal? Advance { get; set; }

        [Column("customerid")]
        public int? CustomerId { get; set; }

        [Column("contactid")]
        public int? ContactId { get; set; }

        [Column("messege", TypeName = "text")]
        public string? Message { get; set; }

        [Column("ordertakenby")]
        [StringLength(100)]
        public string? OrderTakenBy { get; set; }

        [Column("deliverytime")]
        [StringLength(50)]
        public string? DeliveryTime { get; set; }

        [Column("iscancel")]
        public int? IsCancel { get; set; }

        [Column("ipaymode")]
        public int? IPayMode { get; set; }

        [Column("bookno")]
        [StringLength(50)]
        public string? BookNo { get; set; }

        [Column("issplit")]
        public bool IsSplit { get; set; } = false;

        [Column("istransfer")]
        public int? IsTransfer { get; set; }

        [Column("paytype")]
        [StringLength(50)]
        public string? PayType { get; set; }

        [Column("place")]
        [StringLength(100)]
        public string? Place { get; set; }

        [Column("paybill")]
        [StringLength(50)]
        public string? PayBill { get; set; }

        [Column("cancelled")]
        [StringLength(10)]
        public string? Cancelled { get; set; }

        [Column("cgst")]
        public decimal? Cgst { get; set; }

        [Column("sgst")]
        public decimal? Sgst { get; set; }

        [Column("stotal")]
        public decimal? STotal { get; set; }

        [Column("ordertime")]
        [StringLength(50)]
        public string? OrderTime { get; set; }

        [Column("canceldate")]
        public DateTime? CancelDate { get; set; }

        [Column("ordertype")]
        public int? OrderType { get; set; }

        [Column("pickuplocation")]
        public string PickupLocation { get; set; }

        [Column("deliverycharge")]
        [StringLength(50)]
        public string? DeliveryCharge { get; set; }

        [Column("balancedate")]
        public DateTime? BalanceDate { get; set; }

        [Column("balance")]
        public decimal? Balance { get; set; }

        public decimal? BalanceToBePaid { get; set; }

        [Column("ceremonies")]
        public int? Ceremonies { get; set; } 

        [Column("status")]
        [StringLength(50)]
        public string? Status { get; set; }

        [Column("discountper")]
        public decimal? DiscountPer { get; set; }

        [Column("discountamount")]
        public decimal? DiscountAmount { get; set; }

        [Column("actualadvancedate")]
        public DateTime? ActualAdvanceDate { get; set; }

        [Column("refundamount")]
        public decimal? RefundAmount { get; set; }

        [Column("isnormal")]
        [StringLength(10)]
        public string? IsNormal { get; set; }

        [Column("deliverystatus")]
        [StringLength(50)]
        public string? DeliveryStatus { get; set; }

        [Column("deliveryby")]
        [StringLength(100)]
        public string? DeliveryBy { get; set; }

        [Column("pendingmsg", TypeName = "text")]
        public string? PendingMsg { get; set; }

        [Column("pendingentryby")]
        [StringLength(100)]
        public string? PendingEntryBy { get; set; }

        [Column("discemp")]
        public int? DiscEmp { get; set; }

        [Column("fullbookno")]
        [StringLength(50)]
        public string? FullBookNo { get; set; }

        [Column("pbranch")]
        [StringLength(50)]
        public string? PBranch { get; set; }

        [Column("onlinesync")]
        [StringLength(10)]
        public string? OnlineSync { get; set; }

        [Column("onlinecomment", TypeName = "text")]
        public string? OnlineComment { get; set; }

        [Column("onlinesyncdate")]
        public DateTime? OnlineSyncDate { get; set; }

        [Column("issync")]
        [StringLength(10)]
        public string? IsSync { get; set; }

        [Column("ordercustomername")]
        [StringLength(150)]
        public string? OrderCustomerName { get; set; }

        [Column("ordermobileno")]
        [StringLength(20)]
        public string? OrderMobileNo { get; set; }

        [Column("orderalternativeno")]
        [StringLength(20)]
        public string? OrderAlternativeNo { get; set; }

        [Column("ishomedelivery")]
        [StringLength(10)]
        public string? IsHomeDelivery { get; set; }

        [Column("ishomedeliverycharge")]
        [StringLength(10)]
        public string? IsHomeDeliveryCharge { get; set; }

        [Column("deliverytype")]
        public int? DeliveryType { get; set; }

        [Column("deliveryname")]
        [StringLength(100)]
        public string? DeliveryName { get; set; }

        [Column("isdeliverycustomerid")]
        public int? IsDeliveryCustomerId { get; set; }

        [Column("protype")]
        [StringLength(50)]
        public string? ProType { get; set; }

        [Column("notes", TypeName = "text")]
        public string? Notes { get; set; }

        [Column("isedittransfer")]
        public int? IsEditTransfer { get; set; }

        [Column("iedit")]
        [StringLength(10)]
        public string? IEdit { get; set; }

        [Column("iseditdate")]
        public DateTime? IsEditDate { get; set; }

        [Column("iscanceltransfer")]
        public int? IsCancelTransfer { get; set; }

        [Column("isorderconfirmed")]
        [StringLength(10)]
        public string? IsOrderConfirmed { get; set; }

        [Column("dummyorderno")]
        public int? DummyOrderNo { get; set; } 

        [Column("pendingadvance")]
        public decimal? PendingAdvance { get; set; }

        [Column("timeslot")]
        [StringLength(50)]
        public string? TimeSlot { get; set; }

        [Column("timeslotfrom")]
        [StringLength(50)]
        public string? TimeSlotFrom { get; set; }

        [Column("timeslotto")]
        [StringLength(50)]
        public string? TimeSlotTo { get; set; }

        [Column("discounttype")]
        [StringLength(50)]
        public string? DiscountType { get; set; }

        [Column("printcount")]
        public int? PrintCount { get; set; }

        [Column("ordertakenbyid")]
        public int? OrderTakenById { get; set; }

        [Column("CompanyId")]
        public Guid? CompanyId { get; set; }

        [Column("TenantId")]
        public Guid? TenantId { get; set; }

        [Column("orderstatus")]
        [StringLength(50)]
        public string? OrderStatus { get; set; }

        [Column("createdat")]
        public DateTime CreatedAt { get; set; }

        [Column("uploadphoto")]
        [StringLength(255)]
        public string? UploadPhoto { get; set; }

        [Column("reference1")]
        [StringLength(100)]
        public string? Reference1 { get; set; }
        public string Address { get; set; }

        [Column("reference2")]
        [StringLength(100)]
        public string? Reference2 { get; set; }

        public List<TransOrder> TransOrders { get; set; }
    }
}
