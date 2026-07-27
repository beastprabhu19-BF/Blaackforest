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
    public class ReturnController : ControllerBase
    {
        private readonly ReturnService _returnService;

        public ReturnController(ReturnService returnService)
        {
            _returnService = returnService;
        }

        private Guid GetUserId()
        {
            return Guid.TryParse(User.FindFirst("UserId")?.Value, out var id) ? id : Guid.Empty;
        }

        [HttpPost("submit")]
        public async Task<IActionResult> SubmitReturn([FromBody] SubmitReturnRequest request)
        {
            try
            {
                await _returnService.ProcessReturnAsync(request.BranchId, request.DispatchId, GetUserId(), request.Details);
                
                return Ok(new { Success = true, Message = "FG Return processed and Ledger updated successfully." });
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

    public class SubmitReturnRequest
    {
        public int BranchId { get; set; }
        public int DispatchId { get; set; }
        public List<ReturnService.FGReturnDetail> Details { get; set; }
    }
}
