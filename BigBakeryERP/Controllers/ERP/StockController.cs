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
    public class StockController : ControllerBase
    {
        private readonly StockService _stockService;

        public StockController(StockService stockService)
        {
            _stockService = stockService;
        }

        private Guid GetUserId()
        {
            return Guid.TryParse(User.FindFirst("UserId")?.Value, out var id) ? id : Guid.Empty;
        }

        [HttpPost("stockin/confirm")]
        public async Task<IActionResult> ConfirmStockIn([FromBody] ConfirmStockInRequest request)
        {
            try
            {
                await _stockService.ConfirmStockInAsync(request.BranchId, request.DispatchId, GetUserId(), request.Details);
                return Ok(new { Success = true, Message = "Stock confirmation processed successfully." });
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

    public class ConfirmStockInRequest
    {
        public int BranchId { get; set; }
        public int DispatchId { get; set; }
        public List<StockService.StockInDetail> Details { get; set; }
    }
}
