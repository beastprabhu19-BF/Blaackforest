using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Data;
using System.Threading.Tasks;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Http;

namespace BigBakeryERP.Pages
{
    public class SalesDataReport_SalesModel : PageModel
    {
        private readonly string _connectionString;
        private readonly IPermissionService _permissionService;

        public SalesDataReport_SalesModel(IConfiguration configuration, IPermissionService permissionService)
        {
            _connectionString = configuration.GetConnectionString("MainDb");
            _permissionService = permissionService;
        }

        [BindProperty(SupportsGet = true)]
        public DateTime? FromDate { get; set; }

        [BindProperty(SupportsGet = true)]
        public DateTime? ToDate { get; set; }

        [BindProperty(SupportsGet = true)]
        public string StoreLocation { get; set; }

        [BindProperty(SupportsGet = true)]
        public string StoreArea { get; set; }

        [BindProperty(SupportsGet = true)]
        public string VendorName { get; set; }

        [BindProperty(SupportsGet = true)]
        public string ItemSearch { get; set; }

        [BindProperty(SupportsGet = true)]
        public string DeliveryStatus { get; set; }

        [BindProperty(SupportsGet = true)]
        public int PageNumber { get; set; } = 1;

        public int PageSize { get; set; } = 100;
        public int TotalCount { get; set; }
        public int TotalPages { get; set; }

        public List<SalesDataRecord> SalesList { get; set; } = new List<SalesDataRecord>();
        public List<string> StoreLocations { get; set; } = new List<string>();
        public List<string> StoreAreas { get; set; } = new List<string>();
        public List<string> Vendors { get; set; } = new List<string>();
        public List<string> DeliveryStatuses { get; set; } = new List<string>();

        public decimal TotalQty { get; set; }
        public decimal TotalGST { get; set; }
        public decimal TotalActual { get; set; }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/SalesDataReport_Sales"))
            {
                return RedirectToPage("/AccessDenied");
            }

            // Set default dates if not provided (current month)
            if (FromDate == null) FromDate = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1);
            if (ToDate == null) ToDate = DateTime.Now.Date;

            await LoadFilters();
            await LoadData();

            return Page();
        }

        private async Task LoadFilters()
        {
            using (var con = new NpgsqlConnection(_connectionString))
            {
                await con.OpenAsync();
                
                // Get unique Store Locations
                using (var cmd = new NpgsqlCommand("SELECT DISTINCT StoreLocation FROM public.tblsalesdata WHERE StoreLocation IS NOT NULL ORDER BY StoreLocation", con))
                using (var reader = await cmd.ExecuteReaderAsync())
                {
                    while (await reader.ReadAsync())
                    {
                        StoreLocations.Add(reader.GetString(0));
                    }
                }

                // Get unique Store Areas
                using (var cmd = new NpgsqlCommand("SELECT DISTINCT StoreArea FROM public.tblsalesdata WHERE StoreArea IS NOT NULL ORDER BY StoreArea", con))
                using (var reader = await cmd.ExecuteReaderAsync())
                {
                    while (await reader.ReadAsync())
                    {
                        StoreAreas.Add(reader.GetString(0));
                    }
                }

                // Get unique Vendors
                using (var cmd = new NpgsqlCommand("SELECT DISTINCT VendorName FROM public.tblsalesdata WHERE VendorName IS NOT NULL ORDER BY VendorName", con))
                using (var reader = await cmd.ExecuteReaderAsync())
                {
                    while (await reader.ReadAsync())
                    {
                        Vendors.Add(reader.GetString(0));
                    }
                }

                // Get unique Delivery Statuses
                using (var cmd = new NpgsqlCommand("SELECT DISTINCT DeliveryStatus FROM public.tblsalesdata WHERE DeliveryStatus IS NOT NULL AND DeliveryStatus != '' ORDER BY DeliveryStatus", con))
                using (var reader = await cmd.ExecuteReaderAsync())
                {
                    while (await reader.ReadAsync())
                    {
                        DeliveryStatuses.Add(reader.GetString(0));
                    }
                }
            }
        }

        private async Task LoadData()
        {
            SalesList.Clear();
            TotalQty = 0;
            TotalGST = 0;
            TotalActual = 0;

            using (var con = new NpgsqlConnection(_connectionString))
            {
                await con.OpenAsync();

                string sql = @"
                    SELECT OrderDate, OrderID, StoreLocation, VendorName, Item, NoOfItem, TotalValue, GST, ActualTotal, 
                           SenderName, SenderNo, ReceiverName, ReceiverNo, DeliveryStatus, CakeKg, Discount, DeliveryCharge, EntryBy, StoreArea
                    FROM public.tblsalesdata 
                    WHERE 1=1";

                var parameters = new List<NpgsqlParameter>();

                if (FromDate.HasValue)
                {
                    sql += " AND OrderDate::date >= @from::date";
                    parameters.Add(new NpgsqlParameter("from", FromDate.Value.Date));
                }

                if (ToDate.HasValue)
                {
                    sql += " AND OrderDate::date <= @to::date";
                    parameters.Add(new NpgsqlParameter("to", ToDate.Value.Date));
                }

                if (!string.IsNullOrEmpty(StoreLocation))
                {
                    sql += " AND StoreLocation = @store";
                    parameters.Add(new NpgsqlParameter("store", StoreLocation));
                }

                if (!string.IsNullOrEmpty(StoreArea))
                {
                    sql += " AND StoreArea = @area";
                    parameters.Add(new NpgsqlParameter("area", StoreArea));
                }

                if (!string.IsNullOrEmpty(VendorName))
                {
                    sql += " AND VendorName = @vendor";
                    parameters.Add(new NpgsqlParameter("vendor", VendorName));
                }

                if (!string.IsNullOrEmpty(ItemSearch))
                {
                    sql += " AND Item ILIKE @item";
                    parameters.Add(new NpgsqlParameter("item", $"%{ItemSearch}%"));
                }

                if (!string.IsNullOrEmpty(DeliveryStatus))
                {
                    sql += " AND DeliveryStatus = @status";
                    parameters.Add(new NpgsqlParameter("status", DeliveryStatus));
                }

                // 1. Get Total Count and Totals (Sums) for the filtered dataset
                // Using explicit CAST to NUMERIC to ensure precision and avoid bigint/decimal mismatch
                string countSql = $@"SELECT COUNT(*), 
                                           CAST(SUM(COALESCE(NoOfItem, 0)) AS NUMERIC), 
                                           CAST(SUM(COALESCE(GST, 0)) AS NUMERIC), 
                                           CAST(SUM(COALESCE(ActualTotal, 0)) AS NUMERIC) 
                                    FROM ({sql}) AS filtered";
                
                using (var cmd = new NpgsqlCommand(countSql, con))
                {
                    cmd.Parameters.AddRange(parameters.ToArray());
                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        if (await reader.ReadAsync())
                        {
                            TotalCount = reader.GetInt32(0);
                            TotalQty = reader.IsDBNull(1) ? 0 : reader.GetDecimal(1);
                            TotalGST = reader.IsDBNull(2) ? 0 : reader.GetDecimal(2);
                            TotalActual = reader.IsDBNull(3) ? 0 : reader.GetDecimal(3);
                        }
                    }
                }

                // Temporary Diagnostic Log for the user's specific concern about missing records
                try 
                {
                    using (var cmd2 = new NpgsqlCommand("SELECT COUNT(*), SUM(ActualTotal) FROM public.tblsalesdata WHERE EXTRACT(YEAR FROM OrderDate) = 2025", con))
                    {
                        using (var reader2 = await cmd2.ExecuteReaderAsync())
                        {
                            if (await reader2.ReadAsync())
                            {
                                long db2025Count = reader2.GetInt64(0);
                                decimal db2025Sum = reader2.IsDBNull(1) ? 0 : reader2.GetDecimal(1);
                                System.Diagnostics.Debug.WriteLine($"DIAG-2025: Total Records: {db2025Count}, Total Amount: {db2025Sum}");
                            }
                        }
                    }
                } catch { } // Don't fail the page load if diagnostic fails

                TotalPages = (int)Math.Ceiling((double)TotalCount / PageSize);
                if (PageNumber < 1) PageNumber = 1;
                if (PageNumber > TotalPages && TotalPages > 0) PageNumber = TotalPages;

                // 2. Get Paginated Data
                sql += " ORDER BY OrderDate DESC, OrderID DESC";
                sql += " LIMIT @limit OFFSET @offset";
                
                int offset = (PageNumber - 1) * PageSize;
                parameters.Add(new NpgsqlParameter("limit", PageSize));
                parameters.Add(new NpgsqlParameter("offset", offset));

                using (var cmd = new NpgsqlCommand(sql, con))
                {
                    // Clone parameters because they've already been added to the count command
                    foreach (var p in parameters)
                    {
                        cmd.Parameters.Add(((ICloneable)p).Clone());
                    }

                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            var record = new SalesDataRecord
                            {
                                OrderDate = reader.IsDBNull(0) ? (DateTime?)null : reader.GetDateTime(0),
                                OrderID = reader.IsDBNull(1) ? "" : reader.GetString(1),
                                StoreLocation = reader.IsDBNull(2) ? "" : reader.GetString(2),
                                VendorName = reader.IsDBNull(3) ? "" : reader.GetString(3),
                                Item = reader.IsDBNull(4) ? "" : reader.GetString(4),
                                NoOfItem = reader.IsDBNull(5) ? (int?)null : reader.GetInt32(5),
                                TotalValue = reader.IsDBNull(6) ? 0 : reader.GetDecimal(6),
                                GST = reader.IsDBNull(7) ? 0 : reader.GetDecimal(7),
                                ActualTotal = reader.IsDBNull(8) ? 0 : reader.GetDecimal(8),
                                SenderName = reader.IsDBNull(9) ? "" : reader.GetString(9),
                                SenderNo = reader.IsDBNull(10) ? "" : reader.GetString(10),
                                ReceiverName = reader.IsDBNull(11) ? "" : reader.GetString(11),
                                ReceiverNo = reader.IsDBNull(12) ? "" : reader.GetString(12),
                                DeliveryStatusValue = reader.IsDBNull(13) ? "" : reader.GetString(13),
                                CakeKg = reader.IsDBNull(14) ? 0 : reader.GetDecimal(14),
                                Discount = reader.IsDBNull(15) ? 0 : reader.GetDecimal(15),
                                DeliveryCharge = reader.IsDBNull(16) ? 0 : reader.GetDecimal(16),
                                EntryBy = reader.IsDBNull(17) ? "" : reader.GetString(17),
                                StoreArea = reader.IsDBNull(18) ? "" : reader.GetString(18)
                            };

                            SalesList.Add(record);
                            TotalQty += record.NoOfItem ?? 0;
                            TotalGST += record.GST;
                            TotalActual += record.ActualTotal;
                        }
                    }
                }
            }
        }
    }

    public class SalesDataRecord
    {
        public DateTime? OrderDate { get; set; }
        public string OrderID { get; set; }
        public string StoreLocation { get; set; }
        public string VendorName { get; set; }
        public string Item { get; set; }
        public int? NoOfItem { get; set; }
        public decimal TotalValue { get; set; }
        public decimal GST { get; set; }
        public decimal ActualTotal { get; set; }
        public string SenderName { get; set; }
        public string SenderNo { get; set; }
        public string ReceiverName { get; set; }
        public string ReceiverNo { get; set; }
        public string DeliveryStatusValue { get; set; }
        public decimal CakeKg { get; set; }
        public decimal Discount { get; set; }
        public decimal DeliveryCharge { get; set; }
        public string EntryBy { get; set; }
        public string StoreArea { get; set; }
    }
}
