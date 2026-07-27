namespace BigBakeryERP.Models
{
    public class IngredientCategory
    {
        public int IngCatID { get; set; }
        public string IngreCategory { get; set; }
        public string IsActive { get; set; }
        public Guid CompanyId { get; set; }
    }
}
