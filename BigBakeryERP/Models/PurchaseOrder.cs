namespace BigBakeryERP.Models
{
    public class PurchaseOrder
    {
        public int PurchaseOrderId { get; set; }
        public int OrderNo { get; set; }
        public DateTime OrderDate { get; set; }
        public int SupplierId { get; set; }
        public decimal Subtotal { get; set; }
        public decimal CGST { get; set; }
        public decimal SGST { get; set; }
        public decimal IGST { get; set; }
        public decimal Total { get; set; }
        public Guid CompanyId { get; set; }
        public List<PurchaseOrderItem> Items { get; set; } = new();
    }

    public class PurchaseOrderItem
    {
        public int TransId { get; set; }
        public int PurchaseOrderId { get; set; }
        public int IngredientId { get; set; }
        public decimal Qty { get; set; }
        public decimal Rate { get; set; }
        public decimal Amount { get; set; }
        public decimal Tax { get; set; }
        public string Units { get; set; }
        public int PQty { get; set; }
        public int RQty { get; set; }
        public int PunitsId { get; set; }
        public float Pvalue { get; set; }
        public float PUqty { get; set; }
        public int BrandId { get; set; }
        public Guid CompanyId { get; set; }
    }

}
