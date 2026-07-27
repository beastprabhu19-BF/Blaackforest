using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace BigBakeryERP.Models
{
    [Table("tblpaymentmode")]
    public class PaymentMode
    {
        [Key]
        [Column("paymentid")]
        public int PaymentId { get; set; }

        [Column("paymentmode")]
        public string PaymentModeName { get; set; } = string.Empty;

        [Column("CompanyId")]
        public Guid CompanyId { get; set; }
    }
}
