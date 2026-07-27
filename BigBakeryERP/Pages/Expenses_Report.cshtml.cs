using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using Microsoft.AspNetCore.Mvc.Rendering;
using System.IO;
using System.Text;

namespace BigBakeryERP.Pages
{
    public class ExpenseReportItem
    {
        public DateTime Date { get; set; }
        public string ExpenseName { get; set; }
        public decimal Amount { get; set; }
        public string Description { get; set; }
        public string BranchName { get; set; }
    }

    public class ExpensesReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<ExpensesReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly BigBakeryERP.Services.IPermissionService _permissionService;

        [BindProperty(SupportsGet = true)]
        public DateTime FromDate { get; set; } = DateTime.Now;

        [BindProperty(SupportsGet = true)]
        public DateTime ToDate { get; set; } = DateTime.Now;

        [BindProperty(SupportsGet = true)]
        public Guid? BranchId { get; set; }

        public List<SelectListItem> BranchList { get; set; } = new();
        public List<ExpenseReportItem> ReportList { get; set; } = new();
        public decimal TotalAmount { get; set; }
        public string ReportHeaderInfo { get; set; } = "Expenses Report";

        public ExpensesReportModel(IConfiguration configuration, ILogger<ExpensesReportModel> logger, ITenantAccessor tenantAccessor, BigBakeryERP.Services.IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
            {
                return companyId;
            }
            return Guid.Empty;
        }

        public bool IsAdmin { get; set; }

        public async Task<IActionResult> OnGetAsync()
        {
             if (!await _permissionService.CanViewAsync(User, "/Expenses_Report"))
            {
                return RedirectToPage("/Dashboard");
            }

            var role = User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin";

            await LoadBranchList();
            
            if (!IsAdmin && BranchId == null && BranchList.Count > 0)
            {
                 // Auto-select the only option if not selected (though BranchList will have only 1 valid if logic correct)
                 if(Guid.TryParse(BranchList[0].Value, out var bId))
                 {
                     BranchId = bId;
                 }
            }
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
             if (!await _permissionService.CanViewAsync(User, "/Expenses_Report"))
            {
                return RedirectToPage("/Dashboard");
            }

            var role = User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin";

            await LoadBranchList();
            await LoadReportData();
            return Page();
        }

        private async Task LoadBranchList()
        {
            BranchList = new List<SelectListItem>();
            if (IsAdmin)
            {
                BranchList.Add(new SelectListItem { Value = "", Text = "All Branches" });
            }

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string sql;
                if (IsAdmin)
                {
                     sql = "SELECT \"TenantId\", \"BranchName\" FROM public.tblbranchmaster WHERE \"CompanyId\" = @CompanyId ORDER BY \"BranchName\"";
                }
                else
                {
                     sql = "SELECT \"TenantId\", \"BranchName\" FROM public.tblbranchmaster WHERE \"CompanyId\" = @CompanyId AND \"TenantId\" = @TenantId ORDER BY \"BranchName\"";
                }

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                if (!IsAdmin)
                {
                     var tenantId = _tenantAccessor.Current?.Id;
                     if (tenantId == null)
                     {
                          var tClaim = User.FindFirst("TenantId"); 
                          if(tClaim != null && Guid.TryParse(tClaim.Value, out var guidT)) tenantId = guidT;
                     }

                     if (tenantId.HasValue)
                     {
                         cmd.Parameters.AddWithValue("@TenantId", tenantId.Value);
                         // Also force set BranchId for the report query logic
                         BranchId = tenantId.Value;
                     }
                     else
                     {
                         return;
                     }
                }

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    BranchList.Add(new SelectListItem
                    {
                        Value = reader.GetGuid(0).ToString(),
                        Text = reader.GetString(1)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading branch list");
            }
        }

        private async Task LoadReportData()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string bName = "All Branches";
                if (BranchId.HasValue)
                {
                    using (var cmdName = new NpgsqlCommand("SELECT \"BranchName\" FROM tblbranchmaster WHERE \"TenantId\" = @Bid", con))
                    {
                        cmdName.Parameters.AddWithValue("@Bid", BranchId.Value);
                        var res = await cmdName.ExecuteScalarAsync();
                        if (res != null) bName = res.ToString();
                    }
                }
                ReportHeaderInfo = $"Branch : {bName} - Expenses Report from {FromDate:dd/MM/yyyy} to {ToDate:dd/MM/yyyy} (Generated: {DateTime.Now:dd/MMM/yyyy HH:mm:ss})";

                var sql = @"
                    SELECT 
                        e.date,
                        e.expense,
                        e.amount,
                        e.description,
                        b.""BranchName""
                    FROM public.tblexpenses e
                    LEFT JOIN public.tblbranchmaster b ON e.""TenantId"" = b.""TenantId""
                    WHERE e.""CompanyId"" = @CompanyId
                      AND e.date::date >= @FromDate
                      AND e.date::date <= @ToDate";

                if (BranchId.HasValue)
                {
                    sql += " AND e.\"TenantId\" = @BranchId";
                }

                sql += " ORDER BY e.date DESC, b.\"BranchName\", e.expense";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@FromDate", FromDate.Date);
                cmd.Parameters.AddWithValue("@ToDate", ToDate.Date);

                if (BranchId.HasValue)
                {
                    cmd.Parameters.AddWithValue("@BranchId", BranchId.Value);
                }

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var item = new ExpenseReportItem
                    {
                        Date = reader.GetDateTime(0),
                        ExpenseName = reader.GetString(1),
                        Amount = reader.GetDecimal(2),
                        Description = reader.IsDBNull(3) ? "" : reader.GetString(3),
                        BranchName = reader.IsDBNull(4) ? "Unknown" : reader.GetString(4)
                    };
                    ReportList.Add(item);
                    TotalAmount += item.Amount;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading report data");
            }
        }

        public async Task<IActionResult> OnPostExportExcelAsync()
        {
             if (!await _permissionService.CanViewAsync(User, "/Expenses_Report"))
            {
                return RedirectToPage("/Dashboard");
            }

            await LoadReportData();

            var csv = new StringBuilder();
            csv.AppendLine("S.No,Date,Branch,Expense Name,Description,Amount");

            int sn = 1;
            foreach (var item in ReportList)
            {
                csv.AppendLine($"{sn},{item.Date:dd/MMM/yyyy},{EscapeCsv(item.BranchName)},{EscapeCsv(item.ExpenseName)},{EscapeCsv(item.Description)},{item.Amount}");
                sn++;
            }
            csv.AppendLine($",,,,,Total: {TotalAmount}");

            var fileName = $"ExpensesReport_{FromDate:yyyyMMdd}_to_{ToDate:yyyyMMdd}.csv";
            return File(Encoding.UTF8.GetBytes(csv.ToString()), "text/csv", fileName);
        }

        private string EscapeCsv(string field)
        {
            if (string.IsNullOrEmpty(field)) return "";
            if (field.Contains(",") || field.Contains("\"") || field.Contains("\n"))
            {
                return $"\"{field.Replace("\"", "\"\"")}\"";
            }
            return field;
        }
    }
}
