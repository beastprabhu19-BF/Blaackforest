using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using BigBakeryERP.Models;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Authorization;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class ThemeMasterModel : PageModel
    {
        private readonly ICompanyService _companyService;
        private readonly IPermissionService _permissionService;

        public ThemeMasterModel(ICompanyService companyService, IPermissionService permissionService)
        {
            _companyService = companyService;
            _permissionService = permissionService;
        }

        [BindProperty]
        public ThemeSettings Theme { get; set; }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/Theme_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            var companyId = GetCompanyId();
            Theme = await _companyService.GetThemeSettingsAsync(companyId);
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            if (!await _permissionService.CanEditAsync(User, "/Theme_Master"))
            {
                TempData["ErrorMessage"] = "You do not have permission to update themes.";
                return RedirectToPage();
            }

            Theme.CompanyId = GetCompanyId();
            await _companyService.SaveThemeSettingsAsync(Theme);

            TempData["SuccessMessage"] = "Theme updated successfully!";
            return RedirectToPage();
        }

        private Guid GetCompanyId()
        {
            var claim = User.FindFirst("CompanyId");
            return claim != null && Guid.TryParse(claim.Value, out Guid id) ? id : Guid.Empty;
        }
    }
}
