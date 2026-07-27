using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;

namespace BigBakeryERP.Pages
{
    public class ProductionTransferHeaderModel
    {
        public string DcNo { get; set; }
        public DateTime DcDate { get; set; }
        public string TransferredTo { get; set; }
        public string BranchReqNo { get; set; }
        public string Status { get; set; }
    }

    public class GoodsTransferGrid_ProductionModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<GoodsTransferGrid_ProductionModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        [BindProperty(SupportsGet = true)]
        public string SelectedStatus { get; set; } = "All";

        [BindProperty(SupportsGet = true)]
        public DateTime FromDate { get; set; } = DateTime.Now;

        [BindProperty(SupportsGet = true)]
        public DateTime ToDate { get; set; } = DateTime.Now;

        public List<ProductionTransferHeaderModel> DcList { get; set; } = new();

        public GoodsTransferGrid_ProductionModel(IConfiguration configuration, ILogger<GoodsTransferGrid_ProductionModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out var companyId))
            {
                return companyId;
            }
            return Guid.Empty;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/GoodsTransferGrid_Production"))
            {
                return RedirectToPage("/AccessDenied");
            }

            await LoadTransfersList();
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/GoodsTransferGrid_Production"))
            {
                return RedirectToPage("/AccessDenied");
            }

            await LoadTransfersList();
            return Page();
        }

        private async Task LoadTransfersList()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                var sqlBuilder = new StringBuilder(@"
                    SELECT 
                        dc_no, 
                        dc_date, 
                        branchcode, 
                        requestno, 
                        status 
                    FROM public.tblgoodstransfer
                    WHERE ""CompanyId"" = @CompanyId
                      AND (transferby = 'P' OR transferby IS NULL)
                      AND CAST(dc_date AS TIMESTAMP) >= @FromDate 
                      AND CAST(dc_date AS TIMESTAMP) <= @ToDate");

                if (!string.IsNullOrEmpty(SelectedStatus) && SelectedStatus != "All")
                {
                    sqlBuilder.Append(" AND status = @Status");
                }

                sqlBuilder.Append(" ORDER BY dc_no DESC");

                await using var cmd = new NpgsqlCommand(sqlBuilder.ToString(), con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@FromDate", FromDate.Date);
                cmd.Parameters.AddWithValue("@ToDate", ToDate.Date.AddDays(1).AddSeconds(-1));

                if (!string.IsNullOrEmpty(SelectedStatus) && SelectedStatus != "All")
                {
                    cmd.Parameters.AddWithValue("@Status", SelectedStatus);
                }

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    DateTime dcDateValue = DateTime.MinValue;
                    if (!reader.IsDBNull(1))
                    {
                        var rawDate = reader.GetValue(1);
                        if (rawDate is DateTime dt)
                        {
                            dcDateValue = dt;
                        }
                        else if (rawDate != null)
                        {
                            DateTime.TryParse(rawDate.ToString(), out dcDateValue);
                        }
                    }

                    DcList.Add(new ProductionTransferHeaderModel
                    {
                        DcNo = reader.IsDBNull(0) ? "" : reader.GetString(0),
                        DcDate = dcDateValue,
                        TransferredTo = reader.IsDBNull(2) ? "" : reader.GetString(2),
                        BranchReqNo = reader.IsDBNull(3) ? "" : reader.GetString(3),
                        Status = reader.IsDBNull(4) ? "" : reader.GetString(4)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading Production transfers list");
            }
        }

        public async Task<JsonResult> OnGetDCDetailsAsync(string dcNo)
        {
            _logger.LogInformation("OnGetDCDetailsAsync called for DC: {DcNo}", dcNo);
            var items = new List<object>();
            var header = new { branchCode = "", dcDate = "", branchReqNo = "", status = "", dcNo = dcNo };
            var companyId = GetCompanyId();

            if (string.IsNullOrEmpty(dcNo) || companyId == Guid.Empty)
                return new JsonResult(new { header, items });

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // 1. Fetch Header Info
                const string headerSql = @"
                    SELECT branchcode, dc_date, requestno, status
                    FROM public.tblgoodstransfer
                    WHERE dc_no = @DcNo AND ""CompanyId"" = @CompanyId
                    LIMIT 1";

                await using (var cmdHead = new NpgsqlCommand(headerSql, con))
                {
                    cmdHead.Parameters.AddWithValue("@DcNo", dcNo);
                    cmdHead.Parameters.AddWithValue("@CompanyId", companyId);
                    await using (var readerHead = await cmdHead.ExecuteReaderAsync())
                    {
                        if (await readerHead.ReadAsync())
                        {
                            header = new
                            {
                                branchCode = readerHead.IsDBNull(0) ? "" : readerHead.GetString(0),
                                dcDate = readerHead.IsDBNull(1) ? "" : readerHead.GetString(1),
                                branchReqNo = readerHead.IsDBNull(2) ? "" : readerHead.GetString(2),
                                status = readerHead.IsDBNull(3) ? "" : readerHead.GetString(3),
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
                        COALESCE(CAST(NULLIF(t.order_qty::varchar, '') AS NUMERIC), 0) as order_qty,
                        COALESCE(CAST(NULLIF(t.received_qty::varchar, '') AS NUMERIC), 0) as sent_qty,
                        COALESCE(CAST(NULLIF(r.damage_qty::varchar, '') AS NUMERIC), 0) as damage_qty,
                        COALESCE(CAST(NULLIF(r.missing_qty::varchar, '') AS NUMERIC), 0) as missing_qty
                    FROM public.tbltransgoodstransfer t
                    JOIN public.tblitems i ON t.itemid = i.itemid
                    JOIN public.tblcategory c ON i.categoryid = c.categoryid
                    JOIN public.tblgoodstransfer h ON t.dc_no = h.dc_no AND t.""CompanyId"" = h.""CompanyId""
                    LEFT JOIN public.tbltransgoodreceived r ON t.dc_no = r.dc_no AND t.itemid = r.itemid
                    LEFT JOIN public.tblgoodreceived gr ON r.dc_no = gr.dc_no AND r.""TenantId"" = gr.""TenantId"" AND gr.""CompanyId"" = t.""CompanyId""
                    WHERE t.dc_no = @DcNo 
                      AND t.""CompanyId"" = @CompanyId
                    ORDER BY c.category, i.itemname";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@DcNo", dcNo);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    items.Add(new
                    {
                        category = reader.IsDBNull(0) ? "" : reader.GetString(0),
                        item = reader.IsDBNull(1) ? "" : reader.GetString(1),
                        orderQty = reader.GetDecimal(2),
                        sentQty = reader.GetDecimal(3),
                        damageQty = reader.GetDecimal(4),
                        missingQty = reader.GetDecimal(5)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching DC details for {DcNo}", dcNo);
            }

            return new JsonResult(new { header, items });
        }

        public async Task<IActionResult> OnGetExportRowAsync(string dcNo)
        {
            var companyId = GetCompanyId();
            if (string.IsNullOrEmpty(dcNo) || companyId == Guid.Empty)
            {
                return BadRequest("Invalid DC No");
            }

            var csv = new StringBuilder();
            csv.AppendLine("Category,Item,Order Qty,Sent Qty,Damage Qty,Missing Qty");

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT 
                        c.category, 
                        i.itemname, 
                        COALESCE(CAST(NULLIF(t.order_qty::varchar, '') AS NUMERIC), 0) as order_qty,
                        COALESCE(CAST(NULLIF(t.received_qty::varchar, '') AS NUMERIC), 0) as sent_qty,
                        COALESCE(CAST(NULLIF(r.damage_qty::varchar, '') AS NUMERIC), 0) as damage_qty,
                        COALESCE(CAST(NULLIF(r.missing_qty::varchar, '') AS NUMERIC), 0) as missing_qty
                    FROM public.tbltransgoodstransfer t
                    JOIN public.tblitems i ON t.itemid = i.itemid
                    JOIN public.tblcategory c ON i.categoryid = c.categoryid
                    JOIN public.tblgoodstransfer h ON t.dc_no = h.dc_no AND t.""CompanyId"" = h.""CompanyId""
                    LEFT JOIN public.tbltransgoodreceived r ON t.dc_no = r.dc_no AND t.itemid = r.itemid
                    LEFT JOIN public.tblgoodreceived gr ON r.dc_no = gr.dc_no AND r.""TenantId"" = gr.""TenantId"" AND gr.""CompanyId"" = t.""CompanyId""
                    WHERE t.dc_no = @DcNo 
                      AND t.""CompanyId"" = @CompanyId
                    ORDER BY c.category, i.itemname";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@DcNo", dcNo);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    string category = reader.IsDBNull(0) ? "" : reader.GetString(0);
                    string item = reader.IsDBNull(1) ? "" : reader.GetString(1);
                    decimal orderQty = reader.GetDecimal(2);
                    decimal sentQty = reader.GetDecimal(3);
                    decimal damageQty = reader.GetDecimal(4);
                    decimal missingQty = reader.GetDecimal(5);

                    csv.AppendLine($"{EscapeCsv(category)},{EscapeCsv(item)},{orderQty:0.0000},{sentQty:0.0000},{damageQty:0.0000},{missingQty:0.0000}");
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error exporting DC {DcNo}", dcNo);
            }

            var fileName = $"DC_{dcNo}_Details.csv";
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
