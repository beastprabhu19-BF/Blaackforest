using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace BigBakeryERP.Models
{
    [Table("tblicing")]
    public class Icing
    {
        [Key]
        [Column("icingid")]
        public Guid IcingId { get; set; }

        [Required]
        [StringLength(150)]
        [Column("icingname")]
        [Display(Name = "Icing Name")]
        public string IcingName { get; set; } = string.Empty;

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
