using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace BigBakeryERP.Models
{
    [Table("tblsalestypemaster")]
    public class SalesTypeMaster
    {
        [Key]
        [Column("salestypeid")]
        public int SalesTypeId { get; set; }

        [Column("salestype")]
        public string SalesType { get; set; } = string.Empty;
    }
}