namespace BigBakeryERP.Models
{
    public class Uom
    {
        public int UnitId { get; set; }
        public string UomName { get; set; }
        public string IsActive { get; set; }
        public Guid? CompanyId { get; set; }
        public int PrimaryUomId { get; set; }
        public string PrimaryUomName { get; set; }
    }
}
