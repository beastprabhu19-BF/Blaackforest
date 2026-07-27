using System;

namespace BigBakeryERP.Models
{
    public class PrimaryUom
    {
        public int PrimaryUomid { get; set; }
        public string PrimaryName { get; set; }
        public double? PrimaryValue { get; set; }
        public string IsActive { get; set; }
        public Guid CompanyId { get; set; }
    }
}
