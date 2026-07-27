namespace BigBakeryERP.Models
{
    public class FloorModel
    {
        public int FloorId { get; set; }
        public string FloorName { get; set; }
        public string IsActive { get; set; } = "Yes";
        public Guid CompanyId { get; set; }
    }

    public class FloorFormModel
    {
        public int FloorId { get; set; }
        public string FloorName { get; set; }
        public string IsActive { get; set; } = "Yes";
        public Guid CompanyId { get; set; }
    }
}
