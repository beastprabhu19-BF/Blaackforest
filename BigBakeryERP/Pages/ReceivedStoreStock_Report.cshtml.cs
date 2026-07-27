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
using System.Security.Claims;

namespace BigBakeryERP.Pages
{
    public class ReceivedStoreStockReportItem
    {
        public string ItemName { get; set; }
        public decimal ReceivedQty { get; set; }
        public decimal Rate { get; set; }
        public decimal TotalValue { get; set; }
        public string DCNo { get; set; }
        public DateTime DCDate { get; set; }
        public string BranchName { get; set; }
        public string StoreName { get; set; }
    }

    public class ReceivedStoreStockReportModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<ReceivedStoreStockReportModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly BigBakeryERP.Services.IPermissionService _permissionService;

        [BindProperty(SupportsGet = true)]
        public DateTime FromDate { get; set; } = DateTime.Now;

        [BindProperty(SupportsGet = true)]
        public DateTime ToDate { get; set; } = DateTime.Now;

        [BindProperty(SupportsGet = true)]
        public Guid? BranchId { get; set; }

        public List<SelectListItem> BranchList { get; set; } = new();
        public List<ReceivedStoreStockReportItem> ReportList { get; set; } = new();
        public decimal TotalAmount { get; set; }
        public string StoreInfo { get; set; }

        public ReceivedStoreStockReportModel(IConfiguration configuration, ILogger<ReceivedStoreStockReportModel> logger, ITenantAccessor tenantAccessor, BigBakeryERP.Services.IPermissionService permissionService)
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
            if (!await _permissionService.CanViewAsync(User, "/ReceivedStoreStock_Report"))
            {
                return RedirectToPage("/Dashboard");
            }

            var role = User.FindFirst(ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin";

            await LoadBranchList();
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/ReceivedStoreStock_Report"))
            {
                return RedirectToPage("/Dashboard");
            }

            var role = User.FindFirst(ClaimTypes.Role)?.Value;
            IsAdmin = role == "Admin";

            await LoadBranchList();
            await LoadReportData();
            return Page();
        }

        private async Task LoadBranchList()
        {
            BranchList = new List<SelectListItem>();
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            if (IsAdmin)
            {
                BranchList.Add(new SelectListItem { Value = "", Text = "All Branches" });
            }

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
                    sql = "SELECT \"TenantId\", \"BranchName\" FROM public.tblbranchmaster WHERE \"TenantId\" = @TenantId AND \"CompanyId\" = @CompanyId";
                }
                
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                if (!IsAdmin)
                {
                    var userTenantId = User.FindFirst("TenantId")?.Value;
                    if (Guid.TryParse(userTenantId, out Guid tid))
                    {
                        cmd.Parameters.AddWithValue("@TenantId", tid);
                    }
                }

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var item = new SelectListItem
                    {
                        Value = reader.GetGuid(0).ToString(),
                        Text = reader.GetString(1)
                    };

                    if (!IsAdmin)
                    {
                         item.Selected = true;
                         BranchId = reader.GetGuid(0);
                    }
                    
                    BranchList.Add(item);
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
            
            if (!IsAdmin)
            {
                 var userTenantId = User.FindFirst("TenantId")?.Value;
                 if (Guid.TryParse(userTenantId, out Guid tid))
                 {
                     BranchId = tid;
                 }
            }

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string selectedBranchName = "All Branches";
                if (BranchId.HasValue)
                {
                    using (var cmdName = new NpgsqlCommand(@"SELECT ""BranchName"" FROM tblbranchmaster WHERE ""TenantId"" = @Tid", con))
                    {
                        cmdName.Parameters.AddWithValue("@Tid", BranchId.Value);
                        var bRes = await cmdName.ExecuteScalarAsync();
                        if (bRes != null) selectedBranchName = bRes.ToString();
                    }
                }
                StoreInfo = $"Store : {selectedBranchName} - Received Store Stock Report from {FromDate:dd/MM/yyyy} to {ToDate:dd/MM/yyyy} (Generated: {DateTime.Now:dd/MMM/yyyy HH:mm:ss})";

                var sql = @"
                    SELECT 
                        i.""IngredientName"",
                        CAST(tr.received_qty AS NUMERIC),
                        CAST(i.""LastPurRate"" AS NUMERIC),
                        CAST(tr.received_qty AS NUMERIC) * CAST(i.""LastPurRate"" AS NUMERIC) AS TotalValue,
                        gt.dc_no,
                        gt.dc_date::date,
                        b.""BranchName"",
                        COALESCE(s.storename, 'Unknown') AS StoreName
                    FROM public.tbltransstockgoodreceived tr
                    JOIN public.tblingridents i ON tr.itemid = i.""IngridID""
                    JOIN public.tblstockgoodstransfer gt 
                        ON tr.dc_no = gt.dc_no 
                         AND gt.""CompanyId"" = @CompanyId
                    LEFT JOIN public.tblbranchmaster b ON tr.""TenantId"" = b.""TenantId""
                    LEFT JOIN public.tblstore s ON gt.storeid = s.storeid
                    WHERE gt.dc_date::date >= @FromDate
                      AND gt.dc_date::date <= @ToDate";

                if (BranchId.HasValue)
                {
                    sql += " AND tr.\"TenantId\" = @BranchId";
                }

                sql += " ORDER BY gt.dc_date DESC, b.\"BranchName\", i.\"IngredientName\"";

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
                    var item = new ReceivedStoreStockReportItem
                    {
                        ItemName = reader.GetString(0),
                        ReceivedQty = reader.GetDecimal(1),
                        Rate = reader.GetDecimal(2),
                        TotalValue = reader.GetDecimal(3),
                        DCNo = reader.GetString(4),
                        DCDate = reader.GetDateTime(5),
                        BranchName = reader.IsDBNull(6) ? "Unknown" : reader.GetString(6),
                        StoreName = reader.GetString(7)
                    };
                    ReportList.Add(item);
                    TotalAmount += item.TotalValue;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading report data");
            }
        }

        public async Task<IActionResult> OnPostExportExcelAsync()
        {
             if (!await _permissionService.CanViewAsync(User, "/ReceivedStoreStock_Report"))
            {
                return RedirectToPage("/Dashboard");
            }

            await LoadReportData();

            var csv = new StringBuilder();
            csv.AppendLine("S.No,DC No,DC Date,Branch,Store,Item Name,Received Qty,Rate,Total Value");

            int sn = 1;
            foreach (var item in ReportList)
            {
                 csv.AppendLine($"{sn},{EscapeCsv(item.DCNo)},{item.DCDate:dd/MMM/yyyy},{EscapeCsv(item.BranchName)},{EscapeCsv(item.StoreName)},{EscapeCsv(item.ItemName)},{item.ReceivedQty},{item.Rate},{item.TotalValue}");
                sn++;
            }
             csv.AppendLine($",,,,,,,,Total: {TotalAmount}");

            var fileName = $"ReceivedStoreStock_{FromDate:yyyyMMdd}_to_{ToDate:yyyyMMdd}.csv";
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
