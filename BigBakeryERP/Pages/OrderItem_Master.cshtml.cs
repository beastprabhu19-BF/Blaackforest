using BigBakeryERP.Models;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Npgsql;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using System.Data;
using ExcelDataReader;
using Microsoft.AspNetCore.Http;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System;
using NpgsqlTypes;

namespace BigBakeryERP.Pages
{
    public class FlavourDataItem
    {
        public string flavourid { get; set; }
        public string mrp { get; set; }
        public string rate { get; set; }
    }

    [Authorize] // Ensure user is logged in
    public class OrderItemMasterModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<OrderItemMasterModel> _logger;
        private readonly RedisCacheService _redisCache; // Injected service
        private readonly IPermissionService _permissionService; // Injected service

        public OrderItemMasterModel(IConfiguration configuration, ILogger<OrderItemMasterModel> logger, IPermissionService permissionService, RedisCacheService redisCache)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _permissionService = permissionService;
            _redisCache = redisCache;
        }

        [BindProperty]
        public OrderItemMaster Item { get; set; } = new OrderItemMaster();

        [BindProperty]
        public string FlavourData { get; set; }

        public List<SelectListItem> Categories { get; set; } = new();
        public List<SelectListItem> Taxes { get; set; } = new();
        public List<FlavourMaster> Flavours { get; set; }

        public string Message { get; set; } = "";
        
        [BindProperty]
        public IFormFile Upload { get; set; }
        public List<string> MappingLog { get; set; } = new();

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
                return companyId;
            return Guid.Empty;
        }

        public List<OrderItemViewModel> OrderItemList { get; set; } = new();

        public class OrderItemViewModel
        {
            public int OrderItemId { get; set; }
            public string Category { get; set; }
            public string FlavourName { get; set; }
            public decimal Mrp { get; set; }
            public decimal Rate { get; set; }
            public decimal TaxValue { get; set; }
        }

        public async Task<IActionResult> OnGetAsync()
        {
            // 1. Check Role-Based Access (View Permission)
            if (!await _permissionService.CanViewAsync(User, "/OrderItem_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            // Restrict tenant (User role)
            if (User.IsInRole("User"))
                return RedirectToPage("/Billing_Sales");

            Guid companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                Message = "CompanyId not found for user.";
                return Page();
            }

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Categories
                string catQuery = @"SELECT ""categoryid"", ""category"" 
                                    FROM public.tblcategory 
                                    WHERE ""CompanyId"" = @CompanyId";
                await using (var cmd = new NpgsqlCommand(catQuery, con))
                {
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        Categories.Add(new SelectListItem
                        {
                            Value = reader["Categoryid"].ToString(),
                            Text = reader["Category"].ToString()
                        });
                    }
                }

                // Taxes
                string taxQuery = @"SELECT taxid, tax FROM public.tbltax";
                await using (var cmd = new NpgsqlCommand(taxQuery, con))
                {
                    await using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        string taxValue = reader["tax"].ToString().Replace("%", "");
                        Taxes.Add(new SelectListItem
                        {
                            Value = taxValue,
                            Text = reader["tax"].ToString()
                        });
                    }
                }

                // Flavours
                Flavours = new List<FlavourMaster>();
                string flavourQuery = @"SELECT flavourid, flavourname FROM public.tblflavourmaster WHERE ""CompanyId"" = @CompanyId";
                await using (var cmd = new NpgsqlCommand(flavourQuery, con))
                {
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        Flavours.Add(new FlavourMaster
                        {
                            flavourid = reader.GetInt32(0),
                            flavourname = reader.GetString(1)
                        });
                    }
                }

                // Fetch Order Items List
                string listQuery = @"
                    SELECT 
                        o.orderitemid,
                        c.category,
                        f.flavourname,
                        o.mrp,
                        o.rate,
                        o.taxvalue
                    FROM public.tblorderitem o
                    LEFT JOIN public.tblcategory c ON o.categoryid = c.categoryid
                    LEFT JOIN public.tblflavourmaster f ON o.flavourid = f.flavourid
                    WHERE o.""CompanyId"" = @CompanyId
                    ORDER BY c.category, f.flavourname";

                await using (var cmd = new NpgsqlCommand(listQuery, con))
                {
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        OrderItemList.Add(new OrderItemViewModel
                        {
                            OrderItemId = reader.GetInt32(0),
                            Category = reader.IsDBNull(1) ? "" : reader.GetString(1),
                            FlavourName = reader.IsDBNull(2) ? "" : reader.GetString(2),
                            Mrp = reader.GetDecimal(3),
                            Rate = reader.GetDecimal(4),
                            TaxValue = reader.GetDecimal(5)
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching dropdown data");
                Message = "Error fetching data: " + ex.Message;
            }

            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            _logger.LogInformation("OnPost triggered for OrderItemMaster");

            // Check Add Permission
            if (!await _permissionService.CanAddAsync(User, "/OrderItem_Master"))
            {
                TempData["Message"] = "You do not have permission to add order items.";
                return RedirectToPage("/OrderItem_Master");
            }

            if (string.IsNullOrEmpty(FlavourData))
            {
                TempData["Message"] = "No flavour data submitted.";
                return Page();
            }

            try
            {
                var flavourItems = JsonSerializer.Deserialize<List<FlavourDataItem>>(FlavourData);

                if (flavourItems == null || !flavourItems.Any())
                {
                    TempData["Message"] = "No flavours selected.";
                    return Page();
                }

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                
                foreach (var flavour in flavourItems)
                {
                    await using var cmd = new NpgsqlCommand(@"
                        INSERT INTO public.tblorderitem
                        (""CompanyId"", categoryid, flavourid, rate, mrp, tax, taxvalue, isactive, createdat)
                        VALUES
                        (@CompanyId, @categoryid, @flavourid, @rate, @mrp, @tax, @taxvalue, true, NOW())
                    ", con);
                    
                    var rate = decimal.Parse(flavour.rate);
                    var mrp = decimal.Parse(flavour.mrp);

                    cmd.Parameters.AddWithValue("@CompanyId", GetCompanyId());
                    cmd.Parameters.AddWithValue("@categoryid", Item.CategoryId);
                    cmd.Parameters.AddWithValue("@flavourid", int.Parse(flavour.flavourid));
                    cmd.Parameters.AddWithValue("@rate", rate);
                    cmd.Parameters.AddWithValue("@mrp", mrp);
                    cmd.Parameters.AddWithValue("@tax", mrp - rate);
                    cmd.Parameters.AddWithValue("@taxvalue", Convert.ToDecimal(Item.TaxRate));

                    await cmd.ExecuteNonQueryAsync();
                }

                Guid companyId = GetCompanyId();
                await _redisCache.RemoveAsync($"Items_Full_{companyId}");
                await _redisCache.RemoveAsync($"Categories_List_{companyId}");

                TempData["Message"] = "Order items saved successfully!";
                return RedirectToPage("/OrderItem_Master");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving Order Item");
                TempData["Message"] = "Error: " + ex.Message;
                return Page();
            }
        }
        public async Task<IActionResult> OnPostBulkUploadAsync()
        {
            if (Upload == null || Upload.Length == 0)
            {
                TempData["Message"] = "Error: Please select an Excel file.";
                return RedirectToPage();
            }

            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            Guid companyId = GetCompanyId();
            if (companyId == Guid.Empty) return Unauthorized();

            try
            {
                using var stream = Upload.OpenReadStream();
                using var reader = ExcelReaderFactory.CreateReader(stream);
                var result = reader.AsDataSet(new ExcelDataSetConfiguration()
                {
                    ConfigureDataTable = (_) => new ExcelDataTableConfiguration() { UseHeaderRow = true }
                });

                if (result.Tables.Count == 0)
                {
                    TempData["Message"] = "Error: No data found in Excel.";
                    return RedirectToPage();
                }

                var dataTable = result.Tables[0];
                int successCount = 0;
                int errorCount = 0;

                MappingLog ??= new List<string>();
                var cols = dataTable.Columns.Cast<DataColumn>().Select(c => c.ColumnName).ToList();
                MappingLog.Add($"DEBUG: Excel Columns Detected: {string.Join(", ", cols)}");

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // 1. Load Categories and Flavours into dictionaries for fast lookup
                var categories = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                await using (var cmd = new NpgsqlCommand(@"SELECT categoryid, category FROM tblcategory WHERE ""CompanyId"" = @cid", con))
                {
                    cmd.Parameters.AddWithValue("@cid", companyId);
                    await using var dr = await cmd.ExecuteReaderAsync();
                    while (await dr.ReadAsync()) categories[dr.GetString(1)] = dr.GetInt32(0);
                }

                var flavours = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                await using (var cmd = new NpgsqlCommand(@"SELECT flavourid, flavourname FROM tblflavourmaster WHERE ""CompanyId"" = @cid", con))
                {
                    cmd.Parameters.AddWithValue("@cid", companyId);
                    await using var dr = await cmd.ExecuteReaderAsync();
                    while (await dr.ReadAsync()) flavours[dr.GetString(1)] = dr.GetInt32(0);
                }

                foreach (DataRow row in dataTable.Rows)
                {
                    try
                    {
                        if (row.ItemArray.All(x => x == null || x == DBNull.Value || string.IsNullOrWhiteSpace(x.ToString())))
                            continue;

                        string catName = GetExcelValue(row, "Category")?.Trim();
                        string flavName = GetExcelValue(row, "Item Name")?.Trim();
                        string mrpStr = GetExcelValue(row, "MRP");
                        string rateStr = GetExcelValue(row, "Rate");
                        string taxValStr = GetExcelValue(row, "Tax Value");

                        if (string.IsNullOrWhiteSpace(catName)) { MappingLog.Add("[ERROR] Row skipped: Category is empty."); errorCount++; continue; }
                        if (string.IsNullOrWhiteSpace(flavName)) { MappingLog.Add("[ERROR] Row skipped: Item Name is empty."); errorCount++; continue; }

                        // Resolve Category
                        if (!categories.TryGetValue(catName, out int categoryId))
                        {
                            MappingLog.Add($"[SKIP] Category '{catName}' not found in Category Master.");
                            errorCount++;
                            continue;
                        }

                        // Resolve or Create Flavor
                        if (!flavours.TryGetValue(flavName, out int flavourId))
                        {
                            await using (var cmd = new NpgsqlCommand("SELECT * FROM sp_manage_flavourmaster(p_mode := 'INSERT', p_flavourid := 0, p_flavourname := @name, p_isactive := true, p_companyid := @cid)", con))
                            {
                                cmd.Parameters.AddWithValue("@name", flavName);
                                cmd.Parameters.AddWithValue("@cid", companyId);
                                try { await cmd.ExecuteNonQueryAsync(); } catch { /* Ignore potential SP return errors if it still inserted */ }
                            }

                            // Fetch the ID manually after creation since SP might not return it properly
                            await using (var cmdFetch = new NpgsqlCommand(@"SELECT flavourid FROM tblflavourmaster WHERE flavourname = @name AND ""CompanyId"" = @cid LIMIT 1", con))
                            {
                                cmdFetch.Parameters.AddWithValue("@name", flavName);
                                cmdFetch.Parameters.AddWithValue("@cid", companyId);
                                var dbResult = await cmdFetch.ExecuteScalarAsync();
                                
                                if (dbResult != null && dbResult != DBNull.Value)
                                {
                                    flavourId = Convert.ToInt32(dbResult);
                                    flavours[flavName] = flavourId;
                                    MappingLog.Add($"[NEW] Flavor '{flavName}' created and added to master.");
                                }
                                else
                                {
                                    MappingLog.Add($"[ERROR] Database failed to create flavor '{flavName}'.");
                                    errorCount++;
                                    continue;
                                }
                            }
                        }

                        decimal mrp = ParseDecimal(mrpStr);
                        decimal rate = ParseDecimal(rateStr);
                        decimal taxValue = ParseDecimal(taxValStr);
                        decimal tax = mrp - rate;

                        // Upsert Logic (Manual check for existence to avoid ON CONFLICT errors)
                        bool exists = false;
                        int currentItemId = 0;
                        await using (var cmdCheck = new NpgsqlCommand(@"SELECT orderitemid FROM public.tblorderitem WHERE categoryid = @catid AND flavourid = @flavid AND ""CompanyId"" = @cid", con))
                        {
                            cmdCheck.Parameters.AddWithValue("@catid", categoryId);
                            cmdCheck.Parameters.AddWithValue("@flavid", flavourId);
                            cmdCheck.Parameters.AddWithValue("@cid", companyId);
                            var existId = await cmdCheck.ExecuteScalarAsync();
                            if (existId != null) { exists = true; currentItemId = (int)existId; }
                        }

                        if (exists)
                        {
                            await using (var cmdUpd = new NpgsqlCommand(@"UPDATE public.tblorderitem SET rate = @rate, mrp = @mrp, tax = @tax, taxvalue = @taxval WHERE orderitemid = @id", con))
                            {
                                cmdUpd.Parameters.AddWithValue("@rate", rate);
                                cmdUpd.Parameters.AddWithValue("@mrp", mrp);
                                cmdUpd.Parameters.AddWithValue("@tax", tax);
                                cmdUpd.Parameters.AddWithValue("@taxval", taxValue);
                                cmdUpd.Parameters.AddWithValue("@id", currentItemId);
                                await cmdUpd.ExecuteNonQueryAsync();
                                MappingLog.Add($"[UPDATE] {catName} - {flavName}: Price updated.");
                            }
                        }
                        else
                        {
                            await using (var cmdIns = new NpgsqlCommand(@"INSERT INTO public.tblorderitem (""CompanyId"", categoryid, flavourid, rate, mrp, tax, taxvalue, isactive, createdat) VALUES (@cid, @catid, @flavid, @rate, @mrp, @tax, @taxval, true, NOW())", con))
                            {
                                cmdIns.Parameters.AddWithValue("@cid", companyId);
                                cmdIns.Parameters.AddWithValue("@catid", categoryId);
                                cmdIns.Parameters.AddWithValue("@flavid", flavourId);
                                cmdIns.Parameters.AddWithValue("@rate", rate);
                                cmdIns.Parameters.AddWithValue("@mrp", mrp);
                                cmdIns.Parameters.AddWithValue("@tax", tax);
                                cmdIns.Parameters.AddWithValue("@taxval", taxValue);
                                await cmdIns.ExecuteNonQueryAsync();
                                MappingLog.Add($"[INSERT] {catName} - {flavName}: New item added.");
                            }
                        }

                        successCount++;
                    }
                    catch (Exception ex)
                    {
                        MappingLog.Add($"[ERROR] Row processing failed: {ex.Message}");
                        errorCount++;
                    }
                }

                await _redisCache.RemoveAsync($"Items_Full_{companyId}");
                await _redisCache.RemoveAsync($"Categories_List_{companyId}");

                TempData["Message"] = $"Bulk Upload Completed. Success: {successCount}, Errors: {errorCount}";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Bulk Upload Error");
                TempData["Message"] = "Error processing upload: " + ex.Message;
            }

            // To preserve MappingLog across redirect (if needed), but here we might just return Page() 
            // However, the pattern in this app seems to be RedirectToPage for success messages in TempData.
            // Let's use TempData for the log if it's not too large, or just return Page().
            return Page(); 
        }

        private string GetExcelValue(DataRow row, string colName)
        {
            var col = row.Table.Columns.Cast<DataColumn>().FirstOrDefault(c => c.ColumnName.Equals(colName, StringComparison.OrdinalIgnoreCase));
            return col != null ? row[col]?.ToString() : null;
        }

        private decimal ParseDecimal(string val)
        {
            if (string.IsNullOrEmpty(val) || val.Equals("nil", StringComparison.OrdinalIgnoreCase) || val.Contains("#VALUE!")) return 0;
            if (decimal.TryParse(val, out decimal d)) return d;
            return 0;
        }
    }
}
