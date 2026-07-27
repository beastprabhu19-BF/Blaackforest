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
    public class DayCloseController : ControllerBase
    {
        private readonly DayClosingService _dayClosingService;

        public DayCloseController(DayClosingService dayClosingService)
        {
            _dayClosingService = dayClosingService;
        }

        private Guid GetUserId()
        {
            return Guid.TryParse(User.FindFirst("UserId")?.Value, out var id) ? id : Guid.Empty;
        }

        [HttpPost("lock")]
        public async Task<IActionResult> LockDay([FromBody] LockDayRequest request)
        {
            try
            {
                await _dayClosingService.LockDayAsync(
                    request.BranchId, request.BusinessDate, request.OpeningBalance, 
                    request.TotalSales, request.TotalExpense, request.PhysicalCash, 
                    GetUserId(), request.Denominations);
                
                return Ok(new { Success = true, Message = "Business day successfully locked. Financials sealed." });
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

    public class LockDayRequest
    {
        public int BranchId { get; set; }
        public DateTime BusinessDate { get; set; }
        public decimal OpeningBalance { get; set; }
        public decimal TotalSales { get; set; }
        public decimal TotalExpense { get; set; }
        public decimal PhysicalCash { get; set; }
        public List<DayClosingService.CashDenom> Denominations { get; set; }
    }
}
