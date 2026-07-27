using Microsoft.AspNetCore.Http;

namespace BigBakeryERP.Api.Services
{
    public class HttpContextTenantAccessor : ITenantAccessor
    {
        private readonly IHttpContextAccessor _httpContextAccessor;
        public const string TenantKey = "_CurrentTenant";
        public HttpContextTenantAccessor(IHttpContextAccessor httpContextAccessor)
        {
            _httpContextAccessor = httpContextAccessor;
        }

        public TenantInfo Current => _httpContextAccessor.HttpContext?.Items[TenantKey] as TenantInfo;
    }
}
