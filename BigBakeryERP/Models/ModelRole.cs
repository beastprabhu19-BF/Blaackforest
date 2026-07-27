namespace BigBakeryERP.Models
{
    public class ModelRole
    {
        public int RoleId { get; set; }
        public string RoleName { get; set; } = string.Empty;
        public int DeptId { get; set; }
        public int DesgnId { get; set; }
        public bool IsActive { get; set; } = true;
        public Guid CompanyId { get; set; }
        public DateTime CreatedDate { get; set; }
        
        // Navigation properties for display
        public string? DepartmentName { get; set; }
        public string? DesignationName { get; set; }
    }
}
