using System;

namespace BigBakeryERP.Models
{
    public class ModelSalesType
    {
        public int SalestypeId { get; set; }
        public string SalestypeName { get; set; }
        public Guid CompanyId { get; set; }
        public bool IsActive { get; set; }
    }
}
