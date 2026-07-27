using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace BigBakeryERP.Models
{
    [Table("tblflavourmaster")]
    public class FlavourMaster
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
        public int flavourid { get; set; }  // Auto-increment primary key

        [Required]
        [MaxLength(100)]
        public string flavourname { get; set; } = string.Empty;  // Flavour name

        [Required]
        public bool isactive { get; set; } = true;  // Active status

        [Required]
        public Guid CompanyId { get; set; }   // UUID for company reference
    }
}
