using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BigBakeryERP.Services.ERP;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Logging;

namespace BigBakeryERP.Pages
{
    public class OCP_MaterialRequirementModel : PageModel
    {
        private readonly OcpPlanningService _ocpService;
        private readonly ILogger<OCP_MaterialRequirementModel> _logger;

        public OCP_MaterialRequirementModel(OcpPlanningService ocpService, ILogger<OCP_MaterialRequirementModel> logger)
        {
            _ocpService = ocpService;
            _logger = logger;
        }

        public OcpPlanningService.MaterialRequirementResult Requirements { get; set; } = new();
        public OcpPlanningService.DetailedMaterialRequirementResult DetailedRequirements { get; set; } = new();
        public string PlanNo { get; set; } = string.Empty;
        public int? PlanId { get; set; }
        public decimal TotalEstimateCost { get; set; }
        public bool ShowDetailed { get; set; }

        public async Task<IActionResult> OnGetAsync(int? planId, bool detailed = false)
        {
            if (!planId.HasValue || planId <= 0)
            {
                _logger.LogWarning("MaterialRequirement: No valid PlanId provided.");
                return Page();
            }

            PlanNo = "PLAN-" + planId.Value.ToString().PadLeft(5, '0');
            PlanId = planId.Value;
            ShowDetailed = detailed;
            
            Requirements = await _ocpService.GetMaterialRequirementAsync(planId.Value);

            if (ShowDetailed)
            {
                DetailedRequirements = await _ocpService.GetDetailedMaterialRequirementAsync(planId.Value);
            }
            
            if (Requirements?.RawMaterials?.Any() == true)
            {
                TotalEstimateCost = Requirements.RawMaterials.Sum(r => r.EstimatedCost);
            }

            return Page();
        }
    }
}
