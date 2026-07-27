using System.ComponentModel.DataAnnotations;

namespace BigBakeryERP.Models
{
    public class Taxmaster
    {
        [Key]
        public int TaxId { get; set; }

        [Required]
        [StringLength(50)]
        public string Tax { get; set; } = string.Empty;  // just Tax
    }
}
