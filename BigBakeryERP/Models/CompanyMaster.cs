using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace BigBakeryERP.Models
{
    [Table("tblcompanymaster")]
    public class CompanyMaster
    {
        [Key]
        [Column("CompanyId")]
        public Guid CompanyId { get; set; }

        [Required]
        [Column("CompanyName")]
        public string CompanyName { get; set; }

        [Required]
        [Column("Password")]
        public string Password { get; set; }
    }
}
