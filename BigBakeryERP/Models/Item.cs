using System.ComponentModel.DataAnnotations;

namespace BigBakeryERP.Api.Models
{
    public class Item
    {
        [Key]
        public int ItemId { get; set; }
        public string Name { get; set; }
        public string Category { get; set; }
        public string Unit { get; set; }
        public decimal Rate { get; set; }
        public bool IsActive { get; set; } = true;

        public Guid CompanyId { get; set; }
        public Guid TenantId { get; set; }
    }
}
