using System;

namespace BigBakeryERP.Models
{
    public class ModelDepartment
    {
        public int DepartmentId { get; set; }
        public string DepartmentName { get; set; }
        public bool IsActive { get; set; }
        public Guid CompanyId { get; set; }
    }
}
