using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BigBakeryERP.Services.ERP;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Logging;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Authorization;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class OCP_ProductionPlan_ListModel : PageModel
    {
        private readonly OcpPlanningService _ocpService;
        private readonly ILogger<OCP_ProductionPlan_ListModel> _logger;
        private readonly IPermissionService _permissionService;

        public OCP_ProductionPlan_ListModel(OcpPlanningService ocpService, ILogger<OCP_ProductionPlan_ListModel> logger, IPermissionService permissionService)
        {
            _ocpService = ocpService;
            _logger = logger;
            _permissionService = permissionService;
        }

        public List<OcpPlanningService.ProductionPlanHeader> Plans { get; set; } = new();

        [BindProperty(SupportsGet = true)]
        public DateTime? FromDate { get; set; }

        [BindProperty(SupportsGet = true)]
        public DateTime? ToDate { get; set; }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/OCP_ProductionPlan_List"))
            {
                return RedirectToPage("/AccessDenied");
            }

            if (!FromDate.HasValue) FromDate = DateTime.Today;
            if (!ToDate.HasValue) ToDate = DateTime.Today;

            Plans = await _ocpService.GetProductionPlanListAsync(FromDate, ToDate);
            _logger.LogInformation("Loaded {Count} production plans.", Plans.Count);
            return Page();
        }
    }
}
