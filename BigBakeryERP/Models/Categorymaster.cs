using System;
using System.ComponentModel.DataAnnotations.Schema;

namespace BigBakeryERP.Models // Added namespace
{
    public class Categorymaster
    {
        public int Categoryid { get; set; }

        [Column("CatType")]
        public string? CatType { get; set; }

        public string? CategoryCode { get; set; }

        public string? Category { get; set; }

        public string? ImagePath { get; set; }   // Nullable

        public string? InvoiceShown { get; set; } // Nullable

        public string? IsActive { get; set; }     // Nullable

        public int? IsLiveKitchen { get; set; }

        [Column("MandatoryCheck")]
        public int? MandatoryCheck { get; set; }

        public int? ManualGrn { get; set; }

        [Column("MinHours")]
        public decimal? MinHours { get; set; }

        public string? Pagepath { get; set; }

        [Column("Poduction")]
        public int? Poduction { get; set; }

        public string? PrintCategory { get; set; } // Nullable

        [Column("PrinterId")]
        public int? PrinterId { get; set; }

        public string? ProductionType { get; set; } // Nullable

        public int? Request { get; set; }

        public string? ShownOrder { get; set; }     // Nullable

        public Guid CompanyId { get; set; }
        public Guid TenantId { get; set; }
    }
}
