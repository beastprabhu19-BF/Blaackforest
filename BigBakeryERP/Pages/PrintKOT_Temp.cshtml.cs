using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Npgsql;
using BigBakeryERP.Api.Services;

namespace BigBakeryERP.Pages
{
    public class PrintKOT_TempModel : PageModel
    {
        private readonly string _conn;
        private readonly ITenantAccessor _tenantAccessor;

        public PrintKOT_TempModel(IConfiguration configuration, ITenantAccessor tenantAccessor)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _tenantAccessor = tenantAccessor;
        }

        public KotPrintData KotData { get; set; }

        public async Task OnGetAsync(int? salesId)
        {
            if (salesId.HasValue)
            {
                await LoadSalesData(salesId.Value);
            }
        }

        private async Task LoadSalesData(int salesId)
        {
            var tenantId = _tenantAccessor.Current?.Id;
            if (tenantId == null) return;

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // 1. Fetch Sales Header
                const string sql = @"SELECT ""billno"", ""billdate"", ""ordertakenby"", ""orderno"" FROM tblsales WHERE ""salesid"" = @SalesId AND ""TenantId"" = @TenantId";
                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@SalesId", salesId);
                cmd.Parameters.AddWithValue("@TenantId", tenantId);

                await using var reader = await cmd.ExecuteReaderAsync();
                if (await reader.ReadAsync())
                {
                    KotData = new KotPrintData
                    {
                        date = reader.GetDateTime(1).ToString("dd/MM/yyyy hh:mm tt"),
                        orderMode = "Store Order",
                        attender = reader.IsDBNull(2) ? "" : reader.GetString(2),
                        orderNo = reader.IsDBNull(3) ? "" : reader.GetString(3),
                        items = new List<KotItem>()
                    };
                }
                await reader.CloseAsync();

                if (KotData != null)
                {
                    // 2. Fetch Sales Items
                    const string itemsSql = @"SELECT i.""itemname"", ts.""quantity"" FROM ""tbltranssales"" ts 
                                             JOIN ""tblitems"" i ON ts.""itemid"" = i.""itemid"" 
                                             WHERE ts.""salesid"" = @SalesId";
                    await using var itemsCmd = new NpgsqlCommand(itemsSql, con);
                    itemsCmd.Parameters.AddWithValue("@SalesId", salesId);

                    await using var itemsReader = await itemsCmd.ExecuteReaderAsync();
                    while (await itemsReader.ReadAsync())
                    {
                        KotData.items.Add(new KotItem
                        {
                            itemName = itemsReader.GetString(0),
                            qty = itemsReader.GetDecimal(1).ToString("F0")
                        });
                    }
                }
            }
            catch (Exception)
            {
                // Fallback to empty
            }
        }
    }

    public class KotPrintData
    {
        public string date { get; set; }
        public string orderMode { get; set; }
        public string tableNo { get; set; }
        public string attender { get; set; }
        public string orderNo { get; set; }
        public List<KotItem> items { get; set; } = new();
    }

    public class KotItem
    {
        public string itemName { get; set; }
        public string qty { get; set; }
    }
}
