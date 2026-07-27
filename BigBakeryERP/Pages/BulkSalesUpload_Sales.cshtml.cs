using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Npgsql;
using System.Data;
using ExcelDataReader;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System;
using Microsoft.Extensions.Logging;
using BigBakeryERP.Services;
using System.Linq;

namespace BigBakeryERP.Pages
{
    public class BulkSalesUpload_SalesModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<BulkSalesUpload_SalesModel> _logger;
        private readonly IPermissionService _permissionService;

        [BindProperty]
        public IFormFile Upload { get; set; }

        public string SuccessMessage { get; set; }
        public string ErrorMessage { get; set; }
        public List<string> MappingLog { get; set; } = new List<string>();

        [BindProperty]
        public SalesDataEntry ManualEntry { get; set; } = new();

        public class SalesDataEntry
        {
            public int? EntryYear { get; set; }
            public int? EntryMonth { get; set; }
            public int? SNo { get; set; }
            public string Month { get; set; }
            public int? Week { get; set; }
            public string VendorName { get; set; }
            public string PaymentSource { get; set; }
            public string StoreLocation { get; set; }
            public string StoreArea { get; set; }
            public string SenderName { get; set; }
            public string SenderNo { get; set; }
            public string ReceiverName { get; set; }
            public string ReceiverNo { get; set; }
            public DateTime? OrderDate { get; set; }
            public DateTime? DeliveryDate { get; set; }
            public string DeliveryDay { get; set; }
            public string OrderID { get; set; }
            public string Item { get; set; }
            public int? NoOfItem { get; set; }
            public decimal TotalOrderValue { get; set; }
            public decimal GST { get; set; }
            public decimal TotalValue { get; set; }
            public string OrderTime { get; set; } // Using string for manual entry bound from HTML time input
            public decimal CakeKg { get; set; }
            public decimal Discount { get; set; }
            public decimal DeliveryCharge { get; set; }
            public decimal ActualTotal { get; set; }
            public string EntryBy { get; set; }
            public string DeliveryStatus { get; set; }
        }

        public BulkSalesUpload_SalesModel(IConfiguration configuration, ILogger<BulkSalesUpload_SalesModel> logger, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _permissionService = permissionService;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/BulkSalesUpload_Sales"))
            {
                return RedirectToPage("/AccessDenied");
            }
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            if (Upload == null || Upload.Length == 0)
            {
                ErrorMessage = "Please select an Excel file to upload.";
                return Page();
            }

            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);

            try
            {
                using var stream = Upload.OpenReadStream();
                using var reader = ExcelReaderFactory.CreateReader(stream);

                // Use a dictionary for fast column lookup
                var columnMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                string[] targetFields = { 
                    "EntryYear", "EntryMonth", "SNo", "Month", "Week", "VendorName", "PaymentSource", "StoreLocation", "StoreArea",
                    "SenderName", "SenderNo", "ReceiverName", "ReceiverNo", "OrderDate", "DeliveryDate", "DeliveryDay", "OrderID",
                    "Item", "NoOfItem", "TotalOrderValue", "GST", "TotalValue", "OrderTime", "CakeKg", "Discount", "DeliveryCharge",
                    "ActualTotal", "EntryBy", "DeliveryStatus" 
                };

                // Read Header Row
                if (!reader.Read())
                {
                    ErrorMessage = "Excel file is empty.";
                    return Page();
                }

                MappingLog.Clear();
                int fieldCount = reader.FieldCount;
                var headers = new List<string>();
                for (int i = 0; i < fieldCount; i++)
                {
                    headers.Add(reader.GetValue(i)?.ToString() ?? "");
                }

                _logger.LogInformation("Headers detected: {Headers}", string.Join(", ", headers));

                foreach (var field in targetFields)
                {
                    int idx = FindColumnIndexInHeaders(headers, field);
                    if (idx != -1) columnMap[field] = idx;
                }

                _logger.LogInformation("Column mapping complete. Mapped {Count} of {Total} fields.", columnMap.Count, targetFields.Length);
                foreach (var field in targetFields)
                {
                    if (!columnMap.ContainsKey(field))
                        _logger.LogWarning("Field NOT mapped: {Field}", field);
                }

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                _logger.LogInformation("Database connection opened.");

                await using var transaction = await con.BeginTransactionAsync();
                _logger.LogInformation("Transaction started.");

                int count = 0;
                try
                {
                    using (var writer = await con.BeginBinaryImportAsync(
                        "COPY public.tblsalesdata (EntryYear, EntryMonth, SNo, Month, Week, VendorName, PaymentSource, StoreLocation, StoreArea, SenderName, SenderNo, ReceiverName, ReceiverNo, OrderDate, DeliveryDate, DeliveryDay, OrderID, Item, NoOfItem, TotalOrderValue, GST, TotalValue, OrderTime, CakeKg, Discount, DeliveryCharge, ActualTotal, EntryBy, DeliveryStatus) FROM STDIN (FORMAT BINARY)"))
                    {
                        // Process Data Rows
                        while (reader.Read())
                        {
                            // Skip empty rows
                            bool isEmpty = true;
                            for (int i = 0; i < fieldCount; i++)
                            {
                                if (reader.GetValue(i) != null && !string.IsNullOrWhiteSpace(reader.GetValue(i).ToString()))
                                {
                                    isEmpty = false;
                                    break;
                                }
                            }
                            if (isEmpty) continue;

                            await writer.StartRowAsync();
                            await writer.WriteAsync(GetStreamValue<int?>(reader, "EntryYear", columnMap), NpgsqlTypes.NpgsqlDbType.Integer);
                            await writer.WriteAsync(GetStreamValue<int?>(reader, "EntryMonth", columnMap), NpgsqlTypes.NpgsqlDbType.Integer);
                            await writer.WriteAsync(GetStreamValue<int?>(reader, "SNo", columnMap), NpgsqlTypes.NpgsqlDbType.Integer);
                            await writer.WriteAsync(SafeStreamString(reader, "Month", 50, columnMap), NpgsqlTypes.NpgsqlDbType.Varchar);
                            await writer.WriteAsync(GetStreamValue<int?>(reader, "Week", columnMap), NpgsqlTypes.NpgsqlDbType.Integer);
                            await writer.WriteAsync(SafeStreamString(reader, "VendorName", 200, columnMap), NpgsqlTypes.NpgsqlDbType.Varchar);
                            await writer.WriteAsync(SafeStreamString(reader, "PaymentSource", 100, columnMap), NpgsqlTypes.NpgsqlDbType.Varchar);
                            await writer.WriteAsync(SafeStreamString(reader, "StoreLocation", 200, columnMap), NpgsqlTypes.NpgsqlDbType.Varchar);
                            await writer.WriteAsync(SafeStreamString(reader, "StoreArea", 150, columnMap), NpgsqlTypes.NpgsqlDbType.Varchar);
                            
                            await writer.WriteAsync(SafeStreamString(reader, "SenderName", 200, columnMap), NpgsqlTypes.NpgsqlDbType.Varchar);
                            await writer.WriteAsync(SafeStreamString(reader, "SenderNo", 50, columnMap), NpgsqlTypes.NpgsqlDbType.Varchar);
                            await writer.WriteAsync(SafeStreamString(reader, "ReceiverName", 200, columnMap), NpgsqlTypes.NpgsqlDbType.Varchar);
                            await writer.WriteAsync(SafeStreamString(reader, "ReceiverNo", 50, columnMap), NpgsqlTypes.NpgsqlDbType.Varchar);

                            await writer.WriteAsync(GetStreamValue<DateTime?>(reader, "OrderDate", columnMap), NpgsqlTypes.NpgsqlDbType.Date);
                            await writer.WriteAsync(GetStreamValue<DateTime?>(reader, "DeliveryDate", columnMap), NpgsqlTypes.NpgsqlDbType.Date);
                            await writer.WriteAsync(SafeStreamString(reader, "DeliveryDay", 50, columnMap), NpgsqlTypes.NpgsqlDbType.Varchar);
                            await writer.WriteAsync(SafeStreamString(reader, "OrderID", 100, columnMap), NpgsqlTypes.NpgsqlDbType.Varchar);
                            await writer.WriteAsync(SafeStreamString(reader, "Item", 500, columnMap), NpgsqlTypes.NpgsqlDbType.Varchar);
                            await writer.WriteAsync(GetStreamValue<int?>(reader, "NoOfItem", columnMap), NpgsqlTypes.NpgsqlDbType.Integer);
                            await writer.WriteAsync(GetStreamValue<decimal?>(reader, "TotalOrderValue", columnMap) ?? 0m, NpgsqlTypes.NpgsqlDbType.Numeric);
                            await writer.WriteAsync(GetStreamValue<decimal?>(reader, "GST", columnMap) ?? 0m, NpgsqlTypes.NpgsqlDbType.Numeric);
                            await writer.WriteAsync(GetStreamValue<decimal?>(reader, "TotalValue", columnMap) ?? 0m, NpgsqlTypes.NpgsqlDbType.Numeric);
                            await writer.WriteAsync(GetStreamValue<TimeSpan?>(reader, "OrderTime", columnMap), NpgsqlTypes.NpgsqlDbType.Time);
                            await writer.WriteAsync(GetStreamValue<decimal?>(reader, "CakeKg", columnMap) ?? 0m, NpgsqlTypes.NpgsqlDbType.Numeric);
                            await writer.WriteAsync(GetStreamValue<decimal?>(reader, "Discount", columnMap) ?? 0m, NpgsqlTypes.NpgsqlDbType.Numeric);
                            await writer.WriteAsync(GetStreamValue<decimal?>(reader, "DeliveryCharge", columnMap) ?? 0m, NpgsqlTypes.NpgsqlDbType.Numeric);
                            await writer.WriteAsync(GetStreamValue<decimal?>(reader, "ActualTotal", columnMap) ?? 0m, NpgsqlTypes.NpgsqlDbType.Numeric);
                            
                            await writer.WriteAsync(SafeStreamString(reader, "EntryBy", 150, columnMap), NpgsqlTypes.NpgsqlDbType.Varchar);
                            await writer.WriteAsync(SafeStreamString(reader, "DeliveryStatus", 150, columnMap), NpgsqlTypes.NpgsqlDbType.Varchar);

                            count++;
                            if (count % 5000 == 0) _logger.LogInformation("Processed {Count} rows...", count);
                        }
                        await writer.CompleteAsync();
                    }
                    await transaction.CommitAsync();
                    _logger.LogInformation("Binary import complete and transaction committed. Total records: {Count}", count);
                    SuccessMessage = $"Successfully uploaded {count} records.";
                }
                catch (Exception ex)
                {
                    await transaction.RollbackAsync();
                    throw;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error uploading bulk sales data");
                ErrorMessage = "Error: " + ex.Message;
            }

            return Page();
        }

        private string SafeStreamString(IExcelDataReader reader, string columnName, int maxLength, Dictionary<string, int> columnMap)
        {
            var val = GetStreamValue<string>(reader, columnName, columnMap);
            if (string.IsNullOrEmpty(val)) return null;
            return val.Length > maxLength ? val.Substring(0, maxLength) : val;
        }

        private int FindColumnIndexInHeaders(List<string> headers, string targetColumn)
        {
            string targetBase = CleanName(targetColumn);
            string[] aliases = targetColumn switch {
                "NoOfItem" => new[] { "noofitem", "qty", "quantity", "noitem", "noofitems", "pcs", "pieces", "units", "nos", "qnty" },
                "Item" => new[] { "item", "product", "description", "itemdescription", "perticulars" },
                "OrderID" => new[] { "orderid", "orderno", "billno", "invoiceno", "order#" },
                "EntryYear" => new[] { "entryyear", "year" },
                "EntryMonth" => new[] { "entrymonth", "monthno" },
                "SNo" => new[] { "sno", "sn", "id", "slno" },
                "TotalOrderValue" => new[] { "totalordervalue", "ordervalue", "grossvalue", "grossamount" },
                "TotalValue" => new[] { "totalvalue", "grandtotal", "totalamount", "total" },
                "DeliveryCharge" => new[] { "deliverycharge", "dlychg", "shipping", "delivery" },
                "ActualTotal" => new[] { "actualtotal", "nettotal", "netamount", "finaltotal" },
                "SenderName" => new[] { "sendername", "sender" },
                "SenderNo" => new[] { "senderno", "sendernumber" },
                "ReceiverName" => new[] { "receivername", "receiver" },
                "ReceiverNo" => new[] { "receiverno", "receivernumber" },
                "EntryBy" => new[] { "entryby", "addedby" },
                "DeliveryStatus" => new[] { "deliverystatus", "status" },
                _ => new[] { targetBase }
            };

            // 1. Exact/Alias match
            for (int i = 0; i < headers.Count; i++)
            {
                if (aliases.Contains(CleanName(headers[i])))
                {
                    MappingLog.Add($"[FOUND] {targetColumn} → {headers[i]}");
                    return i;
                }
            }

            // 2. Fuzzy match
            for (int i = 0; i < headers.Count; i++)
            {
                string cleaned = CleanName(headers[i]);
                if (aliases.Any(a => cleaned.Contains(a) || a.Contains(cleaned)))
                {
                    MappingLog.Add($"[FOUND-FUZZY] {targetColumn} → {headers[i]}");
                    return i;
                }
            }

            MappingLog.Add($"[NOT FOUND] {targetColumn}");
            return -1;
        }

        private T GetStreamValue<T>(IExcelDataReader reader, string columnName, Dictionary<string, int> columnMap)
        {
            if (!columnMap.TryGetValue(columnName, out int colIdx) || colIdx == -1) return default;

            var value = reader.GetValue(colIdx);
            if (value == null || value == DBNull.Value) return default;

            try
            {
                string sValue = value.ToString().Trim();

                if (typeof(T) == typeof(TimeSpan?) || typeof(T) == typeof(TimeSpan))
                {
                    if (value is DateTime dt) return (T)(object)dt.TimeOfDay;
                    if (value is TimeSpan ts) return (T)(object)ts;
                    if (DateTime.TryParse(sValue, out var dtParsed)) return (T)(object)dtParsed.TimeOfDay;
                    if (TimeSpan.TryParse(sValue, out var parsedTs)) return (T)(object)parsedTs;
                }

                if (typeof(T) == typeof(DateTime?) || typeof(T) == typeof(DateTime))
                {
                    if (value is DateTime dt) return (T)(object)dt;
                    if (DateTime.TryParse(sValue, out var parsedDt)) return (T)(object)parsedDt;
                }

                if (typeof(T) == typeof(int) || typeof(T) == typeof(int?))
                {
                    if (columnName.Equals("Week", StringComparison.OrdinalIgnoreCase))
                    {
                        var digits = new string(sValue.Where(char.IsDigit).ToArray());
                        if (int.TryParse(digits, out var wInt)) return (T)(object)wInt;
                    }

                    if (decimal.TryParse(sValue, out var parsedDec)) 
                        return (T)(object)(int)Math.Round(parsedDec);
                    
                    if (columnName.Equals("EntryMonth", StringComparison.OrdinalIgnoreCase))
                    {
                        var months = new[] { "jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec" };
                        int mIdx = Array.FindIndex(months, m => sValue.ToLower().StartsWith(m)) + 1;
                        if (mIdx > 0) return (T)(object)mIdx;
                    }
                }

                if (typeof(T) == typeof(decimal) || typeof(T) == typeof(decimal?))
                {
                    if (decimal.TryParse(sValue, out var parsedDec)) return (T)(object)parsedDec;
                }

                return (T)Convert.ChangeType(value, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T));
            }
            catch
            {
                return default;
            }
        }

        private string CleanName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            // Remove spaces, hyphens, and convert to lowercase
            return new string(name.ToLower().Where(c => char.IsLetterOrDigit(c)).ToArray());
        }

        public async Task<IActionResult> OnPostManualSaveAsync()
        {
            if (ManualEntry == null)
            {
                ErrorMessage = "No manual entry to save.";
                return Page();
            }

            // Basic validation: skip if empty
            if (string.IsNullOrWhiteSpace(ManualEntry.Item) && string.IsNullOrWhiteSpace(ManualEntry.OrderID))
            {
                ErrorMessage = "Item or Order ID is required.";
                return Page();
            }

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                
                const string sql = @"
                    INSERT INTO public.tblsalesdata (
                        EntryYear, EntryMonth, SNo, Month, Week, VendorName, PaymentSource, StoreLocation, StoreArea, 
                        SenderName, SenderNo, ReceiverName, ReceiverNo,
                        OrderDate, DeliveryDate, DeliveryDay, OrderID, Item, NoOfItem, TotalOrderValue, GST, TotalValue, 
                        OrderTime, CakeKg, Discount, DeliveryCharge, ActualTotal, EntryBy, DeliveryStatus
                    ) VALUES (
                        @EntryYear, @EntryMonth, @SNo, @Month, @Week, @VendorName, @PaymentSource, @StoreLocation, @StoreArea, 
                        @SenderName, @SenderNo, @ReceiverName, @ReceiverNo,
                        @OrderDate, @DeliveryDate, @DeliveryDay, @OrderID, @Item, @NoOfItem, @TotalOrderValue, @GST, @TotalValue, 
                        @OrderTime, @CakeKg, @Discount, @DeliveryCharge, @ActualTotal, @EntryBy, @DeliveryStatus
                    )";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@EntryYear", (object?)ManualEntry.EntryYear ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@EntryMonth", (object?)ManualEntry.EntryMonth ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@SNo", (object?)ManualEntry.SNo ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@Month", (object?)ManualEntry.Month ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@Week", (object?)ManualEntry.Week ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@VendorName", (object?)ManualEntry.VendorName ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@PaymentSource", (object?)ManualEntry.PaymentSource ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@StoreLocation", (object?)ManualEntry.StoreLocation ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@StoreArea", (object?)ManualEntry.StoreArea ?? DBNull.Value);
                
                cmd.Parameters.AddWithValue("@SenderName", (object?)ManualEntry.SenderName ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@SenderNo", (object?)ManualEntry.SenderNo ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@ReceiverName", (object?)ManualEntry.ReceiverName ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@ReceiverNo", (object?)ManualEntry.ReceiverNo ?? DBNull.Value);

                cmd.Parameters.AddWithValue("@OrderDate", (object?)ManualEntry.OrderDate ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@DeliveryDate", (object?)ManualEntry.DeliveryDate ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@DeliveryDay", (object?)ManualEntry.DeliveryDay ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@OrderID", (object?)ManualEntry.OrderID ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@Item", (object?)ManualEntry.Item ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@NoOfItem", (object?)ManualEntry.NoOfItem ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@TotalOrderValue", ManualEntry.TotalOrderValue);
                cmd.Parameters.AddWithValue("@GST", ManualEntry.GST);
                cmd.Parameters.AddWithValue("@TotalValue", ManualEntry.TotalValue);
                
                TimeSpan? parsedTime = null;
                if (!string.IsNullOrEmpty(ManualEntry.OrderTime) && TimeSpan.TryParse(ManualEntry.OrderTime, out var ts))
                {
                    parsedTime = ts;
                }
                cmd.Parameters.AddWithValue("@OrderTime", (object?)parsedTime ?? DBNull.Value);
                
                cmd.Parameters.AddWithValue("@CakeKg", ManualEntry.CakeKg);
                cmd.Parameters.AddWithValue("@Discount", ManualEntry.Discount);
                cmd.Parameters.AddWithValue("@DeliveryCharge", ManualEntry.DeliveryCharge);
                cmd.Parameters.AddWithValue("@ActualTotal", ManualEntry.ActualTotal);
                
                cmd.Parameters.AddWithValue("@EntryBy", (object?)ManualEntry.EntryBy ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@DeliveryStatus", (object?)ManualEntry.DeliveryStatus ?? DBNull.Value);

                await cmd.ExecuteNonQueryAsync();

                SuccessMessage = "Successfully saved manual record.";
                ManualEntry = new SalesDataEntry(); // Clear for next entry
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving manual sales data");
                ErrorMessage = "Error: " + ex.Message;
            }

            return Page();
        }
    }
}
