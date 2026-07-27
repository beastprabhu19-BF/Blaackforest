namespace BigBakeryERP.Models
{
    public class ContactType
    {
        public int ContactTypeId { get; set; }
        public string ContactTypeName { get; set; }
        public Guid CompanyId { get; set; }
    }
}
