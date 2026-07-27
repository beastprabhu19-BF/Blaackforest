using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace BigBakeryERP.Models
{
    public class TransSales
    {
        [Key]
        public int TransSalesId { get; set; }
        public Guid CompanyId { get; set; }
        public Guid? TenantId { get; set; }

        [ForeignKey("Billing")]
        public int SalesId { get; set; }
        public virtual Billing Billing { get; set; }

        public int? CategoryId { get; set; }
        public int? ItemId { get; set; }
        public int? SubCategoryId { get; set; }
        public decimal? UnitPrice { get; set; }
        public decimal? Quantity { get; set; }
        public decimal? Amount { get; set; }
        public decimal? Disc { get; set; }
        public int? StockId { get; set; }
        public bool? IsTransfer { get; set; }
        public decimal? Tax { get; set; }
        public decimal? Margin { get; set; }
        public bool? IsNormal { get; set; }
        public int? KotId { get; set; }
        public string? SalesUniqueId { get; set; }
        public DateTime? SalesEntryDate { get; set; }
        public decimal? ShowwQty { get; set; }
        public string? CatType { get; set; }
        public bool? IsCombo { get; set; }
        public decimal? CQty { get; set; }
        public DateTime? SyncDate { get; set; }
        public bool? MaintainStock { get; set; }
        public bool? Addon { get; set; }
        public string? CookingInstruction { get; set; }
        public bool? KotReq { get; set; }
        public string? CookingNotes { get; set; }
        public decimal? AddonItemTotRate { get; set; }
        public decimal? AddonItemTotAmount { get; set; }
        public decimal? AddonRate { get; set; }
        public decimal? AddonTotAmount { get; set; }
        public decimal? AddonAmount { get; set; }
        public decimal? CessPer { get; set; }
        public decimal? Mrp { get; set; }
        public decimal? MrpTotAmount { get; set; }
        public int? RowId { get; set; }
        public decimal? Total_Tax_Amount { get; set; }
        public decimal? Tax_Amount { get; set; }
        public bool? Reduced { get; set; }
        public decimal? OQty { get; set; }

        [NotMapped]
        public string ItemName { get; set; }

        [NotMapped]
        public string? Uom { get; set; }

        [NotMapped]
        public decimal StockQty { get; set; }
    }
}
