using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace BigBakeryERP.Models
{
    [Table("tblstore")]
    public class Store
    {
        [Key]
        [Column("storeid")]
        public Guid StoreId { get; set; }

        [Required]
        [Column("companyid")]
        public Guid CompanyId { get; set; }

        [Required]
        [StringLength(150)]
        [Column("storename")]
        [Display(Name = "Store Name")]
        public string StoreName { get; set; } = string.Empty;

        [Required]
        [StringLength(100)]
        [Column("city")]
        [Display(Name = "City")]
        public string City { get; set; } = string.Empty;

        [Required]
        [StringLength(100)]
        [Column("state")]
        [Display(Name = "State")]
        public string State { get; set; } = string.Empty;
    }
}
