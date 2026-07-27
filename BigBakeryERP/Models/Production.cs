using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace BigBakeryERP.Models
{
    [Table("tblproduction")]
    public class Production
    {
        [Key]
        [Column("productionid")]
        public Guid ProductionId { get; set; }

        [Required]
        [StringLength(150)]
        [Column("productionname")]
        [Display(Name = "Production Name")]
        public string ProductionName { get; set; } = string.Empty;

        [Required]
        [Column("storeid")]
        [Display(Name = "Store")]
        public Guid StoreId { get; set; }

        [Required]
        [Column("companyid")]
        public Guid CompanyId { get; set; }

        [Required]
        [StringLength(100)]
        [Column("city")]
        [Display(Name = "City")]
        public string City { get; set; } = string.Empty;

        [Required]
        [StringLength(30)]
        [Column("state")]
        [Display(Name = "State")]
        public string State { get; set; } = string.Empty;

        // Navigation property (not mapped to database)
        [NotMapped]
        public string? StoreName { get; set; }
    }
}
