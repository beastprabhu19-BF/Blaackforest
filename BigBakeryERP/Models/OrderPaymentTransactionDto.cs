using System;

namespace BigBakeryERP.Models
{
    public class OrderPaymentTransactionDto
    {
        public int TransId { get; set; }
        public int OrderId { get; set; }
        public string BillNo { get; set; }
        public DateTime? BillDate { get; set; }
        public string PayType { get; set; }
        public decimal Amount { get; set; }
        public int? PayModeId { get; set; }
        public string PaymentMode { get; set; }
        public DateTime TransDate { get; set; }
        public string CreatedBy { get; set; }
    }
}
