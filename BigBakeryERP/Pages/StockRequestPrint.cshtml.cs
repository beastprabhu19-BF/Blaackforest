using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace BigBakeryERP.Pages
{
    public class StockPrintHeader
    {
        public string RequestNo { get; set; } = string.Empty;
        public string BranchName { get; set; } = string.Empty;
        public DateTime RequestDate { get; set; }
        public string RequestBy { get; set; } = string.Empty;
        public string EntryTime { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
    }

    public class StockPrintDetail
    {
        public string Category { get; set; } = string.Empty;
        public string ItemName { get; set; } = string.Empty;
        public string Unit { get; set; } = string.Empty;
        public decimal OrderQty { get; set; }
        public decimal ReceivedQty { get; set; }
    }

    public class StockRequestPrintModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<StockRequestPrintModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;

        public StockPrintHeader Header { get; set; } = new StockPrintHeader();
        public List<StockPrintDetail> Details { get; set; } = new List<StockPrintDetail>();

        public StockRequestPrintModel(IConfiguration configuration, ILogger<StockRequestPrintModel> logger, ITenantAccessor tenantAccessor)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
        }

        private Guid GetTenantId() => _tenantAccessor.Current?.Id ?? Guid.Empty;

        public async Task<IActionResult> OnGetAsync(string reqNo, string type)
        {
            var tenantId = GetTenantId();
            if (tenantId == Guid.Empty || string.IsNullOrEmpty(reqNo) || string.IsNullOrEmpty(type))
            {
                return Page();
            }

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string headerSql = "";
                string detailSql = "";

                if (type.Equals("Daily", StringComparison.OrdinalIgnoreCase))
                {
                    headerSql = @"
                        SELECT requestno, branch as BranchName, requestdate, requestby, requestentrytime, status
                        FROM public.tblpurchaserequest
                        WHERE requestno = @RequestNo AND ""TenantId"" = @TenantId";

                    detailSql = @"
                        SELECT c.category, i.itemname as ItemName, t.units as Unit, t.order_qty as OrderQty, t.received_qty as ReceivedQty
                        FROM public.tbltranspurchaserequest t
                        JOIN public.tblitems i ON t.itemid = i.itemid
                        JOIN public.tblcategory c ON t.categoryid = c.categoryid
                        WHERE t.requestid = @RequestNo AND t.""TenantId"" = @TenantId
                        ORDER BY c.category, i.itemname";
                }
                else if (type.Equals("Store", StringComparison.OrdinalIgnoreCase))
                {
                    headerSql = @"
                        SELECT requestno, branch as BranchName, requestdate, requestby, requestentrytime, status
                        FROM public.tblstockpurchaserequest
                        WHERE requestno = @RequestNo AND ""TenantId"" = @TenantId";

                    detailSql = @"
                        SELECT c.""IngreCategory"" as category, i.""IngredientName"" as ItemName, t.units as Unit, t.order_qty as OrderQty, t.received_qty as ReceivedQty
                        FROM public.tbltransstockpurchaserequest t
                        JOIN public.tblingridents i ON t.itemid = i.""IngridID""
                        LEFT JOIN public.tblingridentscategory c ON t.categoryid = c.""IngCatID""
                        WHERE t.requestid = @RequestNo AND t.""TenantId"" = @TenantId
                        ORDER BY c.""IngreCategory"", i.""IngredientName""";
                }
                else
                {
                    return Page();
                }

                // Load Header
                await using (var cmd = new NpgsqlCommand(headerSql, con))
                {
                    cmd.Parameters.AddWithValue("@RequestNo", reqNo);
                    cmd.Parameters.AddWithValue("@TenantId", tenantId);

                    await using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        if (await reader.ReadAsync())
                        {
                            Header.RequestNo = reader.IsDBNull(0) ? "" : reader.GetString(0);
                            Header.BranchName = reader.IsDBNull(1) ? "" : reader.GetString(1);
                            Header.RequestDate = reader.IsDBNull(2) ? DateTime.MinValue : reader.GetDateTime(2);
                            Header.RequestBy = reader.IsDBNull(3) ? "" : reader.GetString(3);
                            Header.EntryTime = reader.IsDBNull(4) ? "" : reader.GetString(4);
                            Header.Status = reader.IsDBNull(5) ? "" : reader.GetString(5);
                        }
                    }
                }

                // Load Details
                await using (var cmd = new NpgsqlCommand(detailSql, con))
                {
                    cmd.Parameters.AddWithValue("@RequestNo", reqNo);
                    cmd.Parameters.AddWithValue("@TenantId", tenantId);

                    await using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            Details.Add(new StockPrintDetail
                            {
                                Category = reader.IsDBNull(0) ? "" : reader.GetString(0),
                                ItemName = reader.IsDBNull(1) ? "" : reader.GetString(1),
                                Unit = reader.IsDBNull(2) ? "" : reader.GetString(2),
                                OrderQty = reader.IsDBNull(3) ? 0 : reader.GetDecimal(3),
                                ReceivedQty = reader.IsDBNull(4) ? 0 : reader.GetDecimal(4)
                            });
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading print data for request {ReqNo}", reqNo);
            }

            return Page();
        }
    }
}
