using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BigBakeryERP.Services.ERP;
using System.Security.Claims;

namespace BigBakeryERP.Controllers.ERP
{
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class DemandController : ControllerBase
    {
        private readonly DemandService _demandService;

        public DemandController(DemandService demandService)
        {
            _demandService = demandService;
        }

        private Guid GetUserId()
        {
            return Guid.TryParse(User.FindFirst("UserId")?.Value, out var id) ? id : Guid.Empty;
        }

        [HttpPost("submit")]
        public async Task<IActionResult> SubmitDemand([FromBody] SubmitDemandRequest request)
        {
            try
            {
                int demandId = await _demandService.SubmitBranchDemandAsync(
                    request.BranchId, request.TemplateId, request.Version, 
                    request.DemandDate, request.DeliveryDate, GetUserId(), request.Details);
                
                return Ok(new { Success = true, Message = "Demand submitted successfully", DemandId = demandId });
            }
            catch (UnauthorizedAccessException ex)
            {
                return StatusCode(403, new { Success = false, Message = ex.Message });
            }
            catch (Exception ex)
            {
                return BadRequest(new { Success = false, Message = ex.Message });
            }
        }

        [HttpPut("update/{id}")]
        public async Task<IActionResult> UpdateDemand(int id, [FromBody] UpdateDemandRequest request)
        {
            try
            {
                await _demandService.UpdateDemandAsync(id, GetUserId(), request.VersionProvided, request.Details);
                
                return Ok(new { Success = true, Message = "Demand updated successfully" });
            }
            catch (UnauthorizedAccessException ex)
            {
                return StatusCode(403, new { Success = false, Message = ex.Message });
            }
            catch (Exception ex)
            {
                return BadRequest(new { Success = false, Message = ex.Message });
            }
        }
    }

    public class SubmitDemandRequest
    {
        public int BranchId { get; set; }
        public int TemplateId { get; set; }
        public decimal Version { get; set; }
        public DateTime DemandDate { get; set; }
        public DateTime DeliveryDate { get; set; }
        public List<DemandService.DemandDetail> Details { get; set; }
    }

    public class UpdateDemandRequest
    {
        public int VersionProvided { get; set; }
        public List<DemandService.DemandDetail> Details { get; set; }
    }
}
