namespace BigBakeryERP.Api.Services
{
    public interface ITenantAccessor
    {
        TenantInfo Current { get; }
    }

    public class TenantInfo
    {
        public Guid Id { get; set; }
        public Guid CompanyId { get; set; }
        public string Name { get; set; }
        public string SubDomain { get; set; }
    }
}
