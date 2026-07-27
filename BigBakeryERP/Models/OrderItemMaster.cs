using Microsoft.AspNetCore.Mvc.Rendering;
using System.Collections.Generic;

namespace BigBakeryERP.Models
{
    public class OrderItemMaster
    {
        public string? CompanyId { get; set; }  // UUID
        public int CategoryId { get; set; }

        public string? RateType { get; set; }
        public decimal TaxRate { get; set; }

        // ==== New fields for Min Stock & Expiry (from UI) ====
        public int? MinStockAlert { get; set; }
        public int? ExpiryDays { get; set; }

        // ==== Option flags ====
        public bool IsDisplayOnline { get; set; }
        public bool IsOpenRateRequired { get; set; }
        public string? QtyType { get; set; }
        public bool IsAddon { get; set; }
        public bool MaintenanceStock { get; set; }
        public bool IsNegativeStockAllowed { get; set; }
        public bool IsKOTRequired { get; set; }
        public bool IsCookingInstructionRequired { get; set; }
        public bool IsBarcodeRequired { get; set; }

        // ==== Dropdowns ====
        public List<SelectListItem> CategoryList { get; set; } = new();
        public List<SelectListItem> TaxList { get; set; } = new();

        // ==== New: Flavours from tblflavourmaster ====
        public List<FlavourMaster> Flavours { get; set; } = new();

        // ==== New: Selected Flavour MRP/Rate Values ====
        public List<FlavourRate> SelectedFlavours { get; set; } = new();
    }

    // Helper for saving flavour + MRP + Rate info
    public class FlavourRate
    {
        public int FlavourId { get; set; }
        public decimal MRP { get; set; }
        public decimal Rate { get; set; }
    }
}
