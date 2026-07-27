using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace BigBakeryERP.Pages
{
    // Model for the Master List (Left Table)
    public class ReceivedMasterModel
    {
        public string DcNo { get; set; }
        public DateTime DcDate { get; set; }
        public string BranchReqNo { get; set; }
        public string ProdReqNo { get; set; }
        public string Status { get; set; }
    }

    public class GoodsRecievedModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<GoodsRecievedModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        [BindProperty(SupportsGet = true)]
        public string SelectedProdType { get; set; }

        [BindProperty(SupportsGet = true)]
        public string SelectedDC { get; set; }

        [BindProperty(SupportsGet = true)]
        public DateTime FromDate { get; set; } = DateTime.Now;

        public List<SelectListItem> DcList { get; set; } = new();
        public List<ReceivedMasterModel> ReceivedList { get; set; } = new();

        public bool CanAdd { get; set; }

        public GoodsRecievedModel(IConfiguration configuration, ILogger<GoodsRecievedModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        private Guid GetCompanyId() => _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
        private Guid GetTenantId() => _tenantAccessor.Current?.Id ?? Guid.Empty;

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/GoodsReceived_Sales"))
            {
                return RedirectToPage("/AccessDenied");
            }

            if (string.IsNullOrEmpty(SelectedProdType)) SelectedProdType = "P";

            CanAdd = await _permissionService.CanAddAsync(User, "/GoodsReceived_Sales");

            await LoadDcDropdown();
            await LoadReceivedList();
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            _logger.LogInformation("GoodsRecieved OnPostAsync called (Search).");
            
            // Ensure permission is checked on POST as well to maintain button visibility
            CanAdd = await _permissionService.CanAddAsync(User, "/GoodsReceived_Sales");

            await LoadDcDropdown();
            await LoadReceivedList();
            return Page();
        }

        private async Task LoadDcDropdown()
        {
            var companyId = GetCompanyId();
            var tenantId = GetTenantId();
            if (companyId == Guid.Empty || tenantId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                
                var sql = @"SELECT DISTINCT dc_no FROM public.tblgoodstransfer WHERE ""CompanyId"" = @CompanyId AND dispatched = true";

                if (SelectedProdType == "Icing")
                {
                    sql += " AND transferby = 'I'";
                }
                else if (SelectedProdType == "Production" || SelectedProdType == "P")
                {
                    sql += " AND (transferby = 'P' OR transferby IS NULL)";
                }

                sql += " ORDER BY dc_no DESC";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@TenantId", tenantId);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    string dc = reader.IsDBNull(0) ? "" : reader.GetString(0);
                    if (!string.IsNullOrEmpty(dc)) DcList.Add(new SelectListItem { Value = dc, Text = dc });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error loading DC dropdown"); }
        }

        private async Task LoadReceivedList()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                var sql = @"
                    SELECT 
                        g.dc_no,        -- 0
                        g.dc_date,      -- 1
                        g.requestno,    -- 2
                        g.status,       -- 3
                        
                        (
                            SELECT p.p_id 
                            FROM public.tblpurchaserequest p
                            WHERE p.requestno = g.requestno 
                              AND p.""CompanyId"" = g.""CompanyId""
                              AND p.branch = g.branchcode
                            ORDER BY p.p_id DESC 
                            LIMIT 1
                        ) as p_id       -- 4

                    FROM public.tblgoodstransfer g
                    WHERE g.""CompanyId"" = @CompanyId
                      AND g.dc_date::date = @FromDate
                      AND g.dispatched = true"; // Only show dispatched goods

                // Filter by Production/Icing
                if (SelectedProdType == "Icing")
                {
                    sql += " AND g.transferby = 'I'";
                }
                else if (SelectedProdType == "Production" || SelectedProdType == "P")
                {
                    sql += " AND (g.transferby = 'P' OR g.transferby IS NULL)"; // Default to P for compatibility
                }
                // If empty/select, maybe show all dispatched? Or default to P? Leaving as permissive if not selected.

                if (!string.IsNullOrEmpty(SelectedDC))
                {
                    sql += " AND g.dc_no = @SelectedDC";
                }

                sql += " ORDER BY g.dc_date DESC";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@FromDate", FromDate.Date);

                if (!string.IsNullOrEmpty(SelectedDC))
                {
                    cmd.Parameters.AddWithValue("@SelectedDC", SelectedDC);
                }

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    string branchReqNo = reader.IsDBNull(2) ? "" : reader.GetString(2);
                    string prodReqNo = reader.IsDBNull(4) ? "0" : reader.GetInt64(4).ToString();

                    DateTime dcDateValue = DateTime.MinValue;
                    if (!reader.IsDBNull(1)) DateTime.TryParse(reader.GetString(1), out dcDateValue);

                    ReceivedList.Add(new ReceivedMasterModel
                    {
                        DcNo = reader.IsDBNull(0) ? "" : reader.GetString(0),
                        DcDate = dcDateValue,
                        BranchReqNo = branchReqNo,
                        ProdReqNo = prodReqNo,
                        Status = reader.IsDBNull(3) ? "Pending" : reader.GetString(3)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading received list");
            }
        }

        public async Task<JsonResult> OnGetDCDetailsAsync(string dcNo)
        {
            _logger.LogInformation("OnGetDCDetailsAsync called for DC: {DcNo}", dcNo);
            var items = new List<object>();
            var header = new { shopName = "", receivedBy = "", recDate = "", day = "", dcNo = dcNo };
            var companyId = GetCompanyId();
            var tenantId = GetTenantId();

            if (string.IsNullOrEmpty(dcNo) || companyId == Guid.Empty)
                return new JsonResult(new { header, items });

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // 1. Fetch Header Info
                string currentBranchName = "";
                const string branchNameSql = @"SELECT ""BranchName"" FROM public.tblbranchmaster WHERE ""TenantId"" = @TenantId LIMIT 1";
                await using (var cmdBranch = new NpgsqlCommand(branchNameSql, con))
                {
                    cmdBranch.Parameters.AddWithValue("@TenantId", tenantId);
                    var res = await cmdBranch.ExecuteScalarAsync();
                    currentBranchName = res?.ToString() ?? "";
                }

                const string headerSql = @"
                    SELECT 
                        COALESCE(r.receivedby, '') as receivedBy, 
                        r.recdate
                    FROM public.tblgoodstransfer g
                    LEFT JOIN public.tblgoodreceived r ON g.dc_no = r.dc_no AND g.""CompanyId"" = r.""CompanyId""
                    WHERE g.dc_no = @DcNo AND g.""CompanyId"" = @CompanyId
                    LIMIT 1";

                await using (var cmdHead = new NpgsqlCommand(headerSql, con))
                {
                    cmdHead.Parameters.AddWithValue("@DcNo", dcNo);
                    cmdHead.Parameters.AddWithValue("@CompanyId", companyId);
                    await using (var readerHead = await cmdHead.ExecuteReaderAsync())
                    {
                        if (await readerHead.ReadAsync())
                        {
                            var recDate = readerHead.IsDBNull(1) ? (DateTime?)null : readerHead.GetDateTime(1);
                            header = new
                            {
                                shopName = currentBranchName,
                                receivedBy = readerHead.GetString(0),
                                recDate = recDate?.ToString("dd-MM-yyyy hh:mm tt") ?? "",
                                day = recDate?.DayOfWeek.ToString() ?? "",
                                dcNo = dcNo
                            };
                        }
                        else
                        {
                            // If no record in tblgoodstransfer found for this DC, still show the branch name
                            header = new
                            {
                                shopName = currentBranchName,
                                receivedBy = "",
                                recDate = "",
                                day = "",
                                dcNo = dcNo
                            };
                        }
                    }
                }

                // 2. Fetch Items
                const string sql = @"
                    SELECT 
                        c.category, 
                        i.itemname, 
                        t.received_qty,
                        g.status
                    FROM public.tbltransgoodstransfer t
                    JOIN public.tblitems i ON t.itemid = i.itemid
                    JOIN public.tblcategory c ON i.categoryid = c.categoryid
                    JOIN public.tblgoodstransfer g ON t.dc_no = g.dc_no AND t.""CompanyId"" = g.""CompanyId""
                    WHERE t.dc_no = @DcNo 
                      AND t.""CompanyId"" = @CompanyId";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@DcNo", dcNo);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    items.Add(new
                    {
                        group = reader.IsDBNull(0) ? "" : reader.GetString(0),
                        item = reader.IsDBNull(1) ? "" : reader.GetString(1),
                        qty = reader.IsDBNull(2) ? 0 : reader.GetDecimal(2),
                        status = reader.IsDBNull(3) ? "Pending" : reader.GetString(3)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching DC details for {DcNo}", dcNo);
            }

            return new JsonResult(new { header, items });
        }

        public async Task<IActionResult> OnPostExportExcelAsync()
        {
            await LoadDcDropdown();
            await LoadReceivedList();

            var csv = new System.Text.StringBuilder();
            csv.AppendLine("DC No,DC Date,Branch Request No,Prod Request No,Status");

            foreach (var item in ReceivedList)
            {
                csv.AppendLine($"{EscapeCsv(item.DcNo)},{item.DcDate:yyyy-MM-dd HH:mm},{EscapeCsv(item.BranchReqNo)},{EscapeCsv(item.ProdReqNo)},{EscapeCsv(item.Status)}");
            }

            var fileName = $"GoodsReceived_{FromDate:yyyyMMdd}.csv";
            return File(System.Text.Encoding.UTF8.GetBytes(csv.ToString()), "text/csv", fileName);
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

        public async Task<IActionResult> OnPostGoToEntry(string dcNo)
        {
            if (!await _permissionService.CanAddAsync(User, "/GoodsReceived_Sales"))
            {
                return RedirectToPage("/AccessDenied");
            }

            if (string.IsNullOrEmpty(dcNo))
            {
                return Page();
            }

            TempData["SecureDcNo"] = dcNo;
            return RedirectToPage("/GoodsReceivedEntry");
        }
    }
}