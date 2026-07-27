using System;
using System.Threading.Tasks;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using System.Linq;
using System.Security.Claims;

namespace BigBakeryERP.Pages
{
    public class LogoutModel : PageModel
    {
        private readonly ActiveTokenManager _tokenManager;
        private readonly IPermissionService _permissionService;

        public LogoutModel(ActiveTokenManager tokenManager, IPermissionService permissionService)
        {
            _tokenManager = tokenManager;
            _permissionService = permissionService;
        }

        public IActionResult OnGet()
        {
            // 1. Get User Details from Claims
            var role = User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value;
            var companyId = User.FindFirst("CompanyId")?.Value;
            var tenantId = User.FindFirst("TenantId")?.Value;

            // 2. Remove Token from ActiveTokenManager
            if (!string.IsNullOrEmpty(role))
            {
                string key = null;
                if (role == "Admin" && !string.IsNullOrEmpty(companyId))
                {
                    key = $"Admin_{companyId}";
                }
                else if (role == "User" && !string.IsNullOrEmpty(tenantId))
                {
                    key = $"User_{tenantId}";
                }

                if (!string.IsNullOrEmpty(key))
                {
                    _tokenManager.RemoveToken(key);
                }
            }

            // 2b. Clear Redis permission cache for Employee role
            var empRoleIdClaim = User.FindFirst("EmpRoleId")?.Value;
            if (!string.IsNullOrEmpty(empRoleIdClaim) && int.TryParse(empRoleIdClaim, out int empRoleId) && empRoleId > 0)
            {
                _ = _permissionService.ClearPermissionsAsync(empRoleId);
            }

            // 3. Delete Cookie
            Response.Cookies.Delete("X-Access-Token");

            // 4. Redirect to Login
            return RedirectToPage("/CompanyLogin");
        }
    }
}
