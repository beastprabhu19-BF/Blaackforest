using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace BigBakeryERP.Models
{
    public class PurchaseHeader
    {
        public string BillNo { get; set; }
        public DateTime? BillDate { get; set; }
        public int SupplierID { get; set; }
        public int PaymentId { get; set; }
        public decimal SubTotal { get; set; }
        public decimal Tax { get; set; }
        public decimal Total { get; set; }
        public decimal FreightCharge { get; set; }
        public decimal Discount { get; set; }
        public decimal CGST { get; set; }
        public decimal SGST { get; set; }
        public decimal IGST { get; set; }
        public decimal RoundOff { get; set; }
        public int PurchaseOrderId { get; set; }
        public int PurchaseId { get; set; }
    }

    public class PurchaseItem
    {
        [Key]
        public int TransID { get; set; }

        public int PurchaseID { get; set; }
        public int IngredientID { get; set; }

        [Column(TypeName = "decimal(18,3)")]
        public decimal Qty { get; set; }

        [Column(TypeName = "decimal(18,3)")]
        public decimal Rate { get; set; }

        [Column(TypeName = "decimal(18,3)")]
        public decimal Amount { get; set; }

        [Column(TypeName = "decimal(18,3)")]
        public decimal Tax { get; set; }

        [StringLength(10)]
        public string? Units { get; set; }

        [Column(TypeName = "decimal(8,2)")]
        public decimal Disc { get; set; }

        [Column(TypeName = "decimal(10,2)")]
        public decimal DiscountAmnt { get; set; }

        [DataType(DataType.Date)]
        public DateTime? ExpiryDate { get; set; }

        [StringLength(200)]
        public string? Narrations { get; set; }

        [Column(TypeName = "decimal(18,3)")]
        public decimal PUqty { get; set; }

        [Column(TypeName = "decimal(18,3)")]
        public decimal PerKgRate { get; set; }

        public int Punitsid { get; set; }

        [Column(TypeName = "decimal(18,3)")]
        public decimal Pvalue { get; set; }

        public int BrandId { get; set; }

        [Column(TypeName = "decimal(18,3)")]
        public decimal RQty { get; set; }

        [Column(TypeName = "decimal(18,3)")]
        public decimal RPUQTY { get; set; }

        [StringLength(10)]
        public string? Status { get; set; }

        [StringLength(5)]
        public string? StckMaintain { get; set; }

        public Guid CompanyId { get; set; }
    }
}
