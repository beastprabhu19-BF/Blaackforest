using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Npgsql;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using BigBakeryERP.Services.ERP;
using GovPermissionService = BigBakeryERP.Services.ERP.PermissionService;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class DayClose_FinancialModel : PageModel
    {
        private readonly ILogger<DayClose_FinancialModel> _logger;
        private readonly IConfiguration _configuration;
        private readonly string _connectionString;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly GovPermissionService _permission;

        public DayClose_FinancialModel(ILogger<DayClose_FinancialModel> logger, IConfiguration configuration, ITenantAccessor tenantAccessor, GovPermissionService permission)
        {
            _logger = logger;
            _configuration = configuration;
            _connectionString = _configuration.GetConnectionString("MainDb");
            _tenantAccessor = tenantAccessor;
            _permission = permission;
        }

        // --- Data Models ---
        public FinancialSummary Summary { get; set; } = new FinancialSummary();
        public List<DenominationRow> Denominations { get; set; } = new List<DenominationRow>();
        public List<ExpenseRow> DayExpenses { get; set; } = new List<ExpenseRow>();
        public bool IsLocked { get; set; } = false;
        public string LockedBy { get; set; }
        public DateTime? LockedTime { get; set; }
        
        [BindProperty(SupportsGet = true)]
        public DateTime BusinessDate { get; set; } = DateTime.Today;

        public async Task<IActionResult> OnGetAsync()
        {
            var tenantId = _tenantAccessor.Current?.Id;
            if (tenantId == null) return RedirectToPage("/Login");

            // Enforcement: Check Role Permission
            Guid currentUserId = Guid.TryParse(User.FindFirst("UserId")?.Value, out var uid) ? uid : Guid.Empty;
            if (!await _permission.HasPermissionAsync(currentUserId, "day_closing", "view")) 
                return RedirectToPage("/AccessDenied");

            await LoadDayStatus(tenantId.Value);
            await LoadSalesSummary(tenantId.Value);
            InitializeDenominations();
            await LoadExpenses(tenantId.Value);
            
            return Page();
        }

        private async Task LoadDayStatus(Guid tenantId)
        {
            using (var conn = new NpgsqlConnection(_connectionString))
            {
                await conn.OpenAsync();
                string sql = "SELECT Status, LockedBy, LockedDate, OpeningBalance FROM DayClosing_Header WHERE BranchId = @bid AND BusinessDate = @date";
                using (var cmd = new NpgsqlCommand(sql, conn))
                {
                    cmd.Parameters.AddWithValue("bid", tenantId);
                    cmd.Parameters.AddWithValue("date", BusinessDate);
                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        if (await reader.ReadAsync())
                        {
                            string status = reader.GetString(0);
                            IsLocked = status == "Locked";
                            LockedTime = reader.IsDBNull(2) ? (DateTime?)null : reader.GetDateTime(2);
                            Summary.OpeningBalance = reader.GetDecimal(3);
                            
                            // Load username if locked
                            if (IsLocked && !reader.IsDBNull(1))
                            {
                                // Placeholder for user lookup
                                LockedBy = "Branch Manager"; 
                            }
                        }
                        else
                        {
                            // Auto-fetch Opening Balance from previous day
                            Summary.OpeningBalance = await GetPreviousDayClosing(tenantId, conn);
                        }
                    }
                }
            }
        }

        private async Task<decimal> GetPreviousDayClosing(Guid tenantId, NpgsqlConnection conn)
        {
            string sql = "SELECT PhysicalCash FROM DayClosing_Header WHERE BranchId = @bid AND BusinessDate < @date ORDER BY BusinessDate DESC LIMIT 1";
            using (var cmd = new NpgsqlCommand(sql, conn))
            {
                cmd.Parameters.AddWithValue("bid", tenantId);
                cmd.Parameters.AddWithValue("date", BusinessDate);
                var result = await cmd.ExecuteScalarAsync();
                return result != null ? (decimal)result : 0;
            }
        }

        private async Task LoadSalesSummary(Guid tenantId)
        {
            using (var conn = new NpgsqlConnection(_connectionString))
            {
                await conn.OpenAsync();
                
                // 1. Basic Aggregation from tblsales
                string sql = @"
                    SELECT 
                        COALESCE(SUM(total), 0) as TotalNet,
                        COUNT(*) as BillCount,
                        COALESCE(SUM(total) FILTER (WHERE ipaymode = (SELECT paymentid FROM tblpaymentmode WHERE paymentmode ILIKE 'Cash' LIMIT 1)), 0) as CashTotal,
                        COALESCE(SUM(total) FILTER (WHERE ipaymode = (SELECT paymentid FROM tblpaymentmode WHERE paymentmode ILIKE 'Card' LIMIT 1)), 0) as CardTotal,
                        COALESCE(SUM(total) FILTER (WHERE ipaymode NOT IN (
                            SELECT paymentid FROM tblpaymentmode WHERE paymentmode ILIKE 'Cash' OR paymentmode ILIKE 'Card'
                        )), 0) as OnlineTotal
                    FROM tblsales 
                    WHERE ""TenantId"" = @bid AND billdate::date = @date AND status = 'Active'";

                using (var cmd = new NpgsqlCommand(sql, conn))
                {
                    cmd.Parameters.AddWithValue("bid", tenantId);
                    cmd.Parameters.AddWithValue("date", BusinessDate);
                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        if (await reader.ReadAsync())
                        {
                            Summary.NetSales = reader.GetDecimal(0);
                            Summary.TotalBills = (int)reader.GetInt64(1);
                            Summary.CashSales = reader.GetDecimal(2);
                            Summary.CardSales = reader.GetDecimal(3);
                            Summary.OnlineSales = reader.GetDecimal(4);
                        }
                    }
                }
            }
        }

        private void InitializeDenominations()
        {
            int[] values = { 500, 200, 100, 50, 20, 10, 5, 2, 1 };
            foreach (var v in values)
            {
                Denominations.Add(new DenominationRow { Value = v, Count = 0 });
            }
        }

        private async Task LoadExpenses(Guid tenantId)
        {
            // Load types for dropdown
            // Load existing if draft
            await Task.CompletedTask;
        }

        public async Task<IActionResult> OnPostLockAsync(FinancialSummary formData, List<DenominationRow> denoms, List<ExpenseRow> exps, string reason)
        {
            var tenantId = _tenantAccessor.Current?.Id;
            if (tenantId == null) return RedirectToPage("/Login");

            // Enforcement: Check Role Permission
            Guid currentUserId = Guid.TryParse(User.FindFirst("UserId")?.Value, out var uid) ? uid : Guid.Empty;
            if (!await _permission.HasPermissionAsync(currentUserId, "day_closing", "lock"))
                return Forbid();

            // Enforcement: Prevent double lock or tampering
            if (await _permission.IsRecordLockedAsync("Day", BusinessDate.ToString("yyyy-MM-dd")))
                throw new InvalidOperationException("This day is already locked globally.");

            Guid userId = currentUserId;

            using (var conn = new NpgsqlConnection(_connectionString))
            {
                await conn.OpenAsync();
                using (var trans = await conn.BeginTransactionAsync())
                {
                    try
                    {
                        // 1. Upsert Header & Lock
                        string upsertSql = @"
                            INSERT INTO DayClosing_Header 
                            (BranchId, BusinessDate, OpeningBalance, CashSales, OnlineSales, CardSales, NetSales, TotalExpense, PhysicalCash, Difference, Status, LockedBy, LockedDate)
                            VALUES (@bid, @date, @open, @cash, @online, @card, @net, @exps, @phys, @diff, 'Locked', @uid, CURRENT_TIMESTAMP)
                            ON CONFLICT (BranchId, BusinessDate) DO UPDATE SET
                            Status = 'Locked', LockedBy = @uid, LockedDate = CURRENT_TIMESTAMP,
                            PhysicalCash = EXCLUDED.PhysicalCash, Difference = EXCLUDED.Difference, TotalExpense = EXCLUDED.TotalExpense
                            RETURNING DayCloseId";

                        int dayCloseId;
                        using (var cmd = new NpgsqlCommand(upsertSql, conn, trans))
                        {
                            cmd.Parameters.AddWithValue("bid", tenantId);
                            cmd.Parameters.AddWithValue("uid", userId == Guid.Empty ? (object)DBNull.Value : userId);
                            cmd.Parameters.AddWithValue("date", BusinessDate);
                            cmd.Parameters.AddWithValue("open", formData.OpeningBalance);
                            cmd.Parameters.AddWithValue("cash", formData.CashSales);
                            cmd.Parameters.AddWithValue("online", formData.OnlineSales);
                            cmd.Parameters.AddWithValue("card", formData.CardSales);
                            cmd.Parameters.AddWithValue("net", formData.NetSales);
                            cmd.Parameters.AddWithValue("exps", exps.Sum(e => e.Amount));
                            cmd.Parameters.AddWithValue("phys", denoms.Sum(d => d.Value * d.Count));
                            cmd.Parameters.AddWithValue("diff", (denoms.Sum(d => d.Value * d.Count)) - (formData.OpeningBalance + formData.CashSales - exps.Where(e => e.PaymentMode == "Cash").Sum(e => e.Amount)));
                            dayCloseId = (int)await cmd.ExecuteScalarAsync();
                        }

                        // 2. Save Denominations
                        foreach (var d in denoms.Where(x => x.Count > 0))
                        {
                            string dSql = "INSERT INTO DayClosing_Denominations (DayCloseId, DenomValue, DenomCount, TotalAmount) VALUES (@did, @val, @cnt, @tot)";
                            using (var cmd = new NpgsqlCommand(dSql, conn, trans))
                            {
                                cmd.Parameters.AddWithValue("did", dayCloseId);
                                cmd.Parameters.AddWithValue("val", d.Value);
                                cmd.Parameters.AddWithValue("cnt", d.Count);
                                cmd.Parameters.AddWithValue("tot", d.Value * d.Count);
                                await cmd.ExecuteNonQueryAsync();
                            }
                        }

                        // 3. Save Expenses
                        foreach (var e in exps.Where(x => x.Amount > 0))
                        {
                            string eSql = "INSERT INTO DayClosing_Expenses (DayCloseId, CategoryId, Description, Amount, PaymentMode, Remarks) VALUES (@did, 1, @desc, @amt, @mode, @rem)";
                            using (var cmd = new NpgsqlCommand(eSql, conn, trans))
                            {
                                cmd.Parameters.AddWithValue("did", dayCloseId);
                                cmd.Parameters.AddWithValue("desc", e.Description ?? "");
                                cmd.Parameters.AddWithValue("amt", e.Amount);
                                cmd.Parameters.AddWithValue("mode", e.PaymentMode ?? "Cash");
                                cmd.Parameters.AddWithValue("rem", e.Remarks ?? "");
                                await cmd.ExecuteNonQueryAsync();
                            }
                        }

                        await trans.CommitAsync();
                        return RedirectToPage(new { BusinessDate = BusinessDate.ToString("yyyy-MM-dd") });
                    }
                    catch (Exception ex)
                    {
                        await trans.RollbackAsync();
                        ModelState.AddModelError("", "Lock failed: " + ex.Message);
                        return Page();
                    }
                }
            }
        }

        // --- Helper Classes ---
        public class FinancialSummary
        {
            public decimal OpeningBalance { get; set; }
            public decimal CashSales { get; set; }
            public decimal OnlineSales { get; set; }
            public decimal CardSales { get; set; }
            public decimal NetSales { get; set; }
            public int TotalBills { get; set; }
        }

        public class DenominationRow
        {
            public int Value { get; set; }
            public int Count { get; set; }
        }

        public class ExpenseRow
        {
            public string Description { get; set; }
            public decimal Amount { get; set; }
            public string PaymentMode { get; set; }
            public string Remarks { get; set; }
        }
    }
}
