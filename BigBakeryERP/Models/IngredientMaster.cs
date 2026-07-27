namespace BigBakeryERP.Models
{
    public class IngredientMaster
    {
        public int IngridID { get; set; }
        public string IngredientName { get; set; }
        public int SupplierId { get; set; }
       
        public double Quantity { get; set; }
        public string Units { get; set; }
        public int IngCatID { get; set; }
        public string IsActive { get; set; }
        public string IngredientCode { get; set; }
        public string IsAllow { get; set; }
        public int TaxId { get; set; }
        public double TaxValue { get; set; }
        public string HsnCode { get; set; }
        public double BufferQty { get; set; }
        public double StoreMinQty { get; set; }
        public double StoreBufferQty { get; set; }
        public string IsExpiry { get; set; }
        
        public int PrimaryUOMId { get; set; }
        public double CostPerKg { get; set; }
        public double LastPurRate { get; set; }
        public double Qty { get; set; }
        public string IngreCategory { get; set; }
        public int DefaultPrimaryUOMId { get; set; }

        public int LocationId { get; set; }
        public string MaintainStock { get; set; }
        public int SelfLifeDay { get; set; }
        public Guid CompanyId { get; set; }
    }
}
