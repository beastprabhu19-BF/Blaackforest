using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using BigBakeryERP.Services.ERP;
using System.Threading.Tasks;
using System.Linq;

namespace BigBakeryERP.Pages
{
    public class OCPProductionPlanPrintModel : PageModel
    {
        private readonly OcpPlanningService _ocpService;

        public OCPProductionPlanPrintModel(OcpPlanningService ocpService)
        {
            _ocpService = ocpService;
        }

        public OcpPlanningService.ProductionPlanHeader PlanHeader { get; set; }
        public OcpPlanningService.MaterialRequirementResult Requirements { get; set; }

        public async Task<IActionResult> OnGetAsync(int planId)
        {
            var headers = await _ocpService.GetProductionPlanListAsync(null, null);
            PlanHeader = headers.FirstOrDefault(h => h.PlanId == planId);
            
            if (PlanHeader == null) return NotFound();

            Requirements = await _ocpService.GetMaterialRequirementAsync(planId);
            return Page();
        }
    }
}
