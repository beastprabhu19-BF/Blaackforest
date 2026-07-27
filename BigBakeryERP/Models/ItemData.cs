using Microsoft.AspNetCore.Mvc.Rendering;
using System.Collections.Generic;

namespace BigBakeryERP.Models
{
    public class ItemData
    {
        public string? CompanyId { get; set; }  // UUID
        public string? ItemType { get; set; }

        public string? ItemName { get; set; }

        public int? SubCategoryId { get; set; }
        public string? CatType { get; set; }

        public int CategoryId { get; set; }
        public int? ItemId { get; set; }

        public string? PrintItemName { get; set; }
        public string? SerialNo { get; set; }
        public string? HSNCode { get; set; }
        public string? UOM { get; set; }
        public string? FoodType { get; set; }
        public string? BarCode { get; set; }
        public string? Description { get; set; }
        public string? ProductionUOM { get; set; }
        public decimal MinimumQty { get; set; }
        public decimal BufferQty { get; set; }
        public decimal ProdMinQty { get; set; }
        public decimal MinQty { get; set; }
        public string? ItemCreatedBy { get; set; }
        public string? RateType { get; set; }
        public decimal? TaxRate { get; set; }
        public decimal MRPPrice { get; set; }
        public decimal Rate { get; set; }
        public decimal MRPPrice2 { get; set; }
        public decimal Rate2 { get; set; }
        public string? ImagePath { get; set; }
        public int? MinStockAlert { get; set; }
        public int? ExpiryDays { get; set; }


        public bool IsDisplayOnline { get; set; }
        public bool IsOpenRateRequired { get; set; }
        public string? QtyType { get; set; }
        public bool IsAddon { get; set; }
        public bool MaintenanceStock { get; set; }
        public bool IsNegativeStockAllowed { get; set; }
        public bool IsKOTRequired { get; set; }
        public bool IsCookingInstructionRequired { get; set; }
        public bool IsBarcodeRequired { get; set; }
        public bool IsActive { get; set; } = true;
        public decimal StockQty { get; set; } // Added for Billing Views

        // Dropdowns
        public List<SelectListItem> CategoryList { get; set; } = new();
        public List<SelectListItem> SubCategoryList { get; set; } = new();
        public List<SelectListItem> TaxList { get; set; } = new();
    }
}