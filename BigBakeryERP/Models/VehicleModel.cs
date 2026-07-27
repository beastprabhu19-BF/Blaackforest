using System;

namespace BigBakeryERP.Models
{
    public class VehicleModel
    {
        public int VehicleID { get; set; }
        public string VehicleNumber { get; set; }
        public string VehicleType { get; set; }
        public string Notes { get; set; }
        public string IsActive { get; set; }
        public string Status { get; set; }
        public Guid CompanyId { get; set; }
    }
}
