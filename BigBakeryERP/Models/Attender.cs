using System;

namespace BigBakeryERP.Models
{
    public class Attender
    {
        public int AttId { get; set; }
        public string Code { get; set; }
        public string Name { get; set; }
        public string PhoneNumber { get; set; }
        public Guid TenantId { get; set; } // This maps to BranchId
        public Guid CompanyId { get; set; }
        public bool IsActive { get; set; } = true;
        public string BranchName { get; set; } // For display
    }
}
