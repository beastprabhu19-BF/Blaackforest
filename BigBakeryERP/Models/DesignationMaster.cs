namespace BigBakeryERP.Models
{
    public class DesignationMaster
    {
        public int DesignationId { get; set; }
        public string Designation { get; set; }
        public int DepartmentId { get; set; }
        public Guid CompanyId { get; set; }
        public String IsActive { get; set; }
    }
}
