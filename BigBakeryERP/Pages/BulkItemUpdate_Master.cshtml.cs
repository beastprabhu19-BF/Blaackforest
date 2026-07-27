using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Rendering;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using System.Linq;

namespace BigBakeryERP.Pages
{
    public class ItemUpdateDto
    {
        public int ItemId { get; set; }
        public string ItemName { get; set; } = "";
        public string PrintItemName { get; set; } = "";
        public string SerialNo { get; set; } = "";
        public decimal TaxRate { get; set; }
        public decimal Rate { get; set; }
        public decimal MRPPrice { get; set; }
        public string HSNCode { get; set; } = "";
        public string UOM { get; set; } = "";
        public bool IsActive { get; set; }
        public bool IsDisplayOnline { get; set; }
    }

    [IgnoreAntiforgeryToken]
    public class BulkItemUpdateModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<BulkItemUpdateModel> _logger;
        private readonly RedisCacheService _redisCache;
        private readonly IPermissionService _permissionService;

        public BulkItemUpdateModel(IConfiguration configuration, ILogger<BulkItemUpdateModel> logger, RedisCacheService redisCache, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _redisCache = redisCache;
            _permissionService = permissionService;
        }

        public List<SelectListItem> Categories { get; set; } = new List<SelectListItem>();
        public List<SelectListItem> Taxes { get; set; } = new List<SelectListItem>();
        public List<SelectListItem> UomList { get; set; } = new List<SelectListItem>();
        public bool CanEdit { get; set; }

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
            if (!await _permissionService.CanViewAsync(User, "/BulkItemUpdate_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanEdit = await _permissionService.CanEditAsync(User, "/BulkItemUpdate_Master");

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                TempData["ErrorMessage"] = "CompanyId not found for user.";
                return Page();
            }

            try
            {
                await using var conn = new NpgsqlConnection(_conn);
                await conn.OpenAsync();
                await using var ddlCmd = new NpgsqlCommand(@"ALTER TABLE tblitems ADD COLUMN IF NOT EXISTS isactive BOOLEAN DEFAULT true;", conn);
                await ddlCmd.ExecuteNonQueryAsync();
            }
            catch { }

            await LoadDropdownsAsync(companyId);
            return Page();
        }

        private async Task LoadDropdownsAsync(Guid companyId)
        {
            Categories = new List<SelectListItem> { new SelectListItem { Value = "", Text = "-- All Categories --" } };
            Taxes = new List<SelectListItem>();
            UomList = new List<SelectListItem>();

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            // Load Categories
            const string catSql = @"SELECT ""categoryid"", ""category"" FROM public.tblcategory WHERE ""CompanyId"" = @CompanyId ORDER BY ""category"";";
            await using (var cmd = new NpgsqlCommand(catSql, con))
            {
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    Categories.Add(new SelectListItem
                    {
                        Value = reader["categoryid"].ToString(),
                        Text = reader["category"].ToString()
                    });
                }
            }

            // Load Taxes Safely
            const string taxSql = @"SELECT taxid, tax FROM public.tbltax ORDER BY taxid;";
            await using (var cmd = new NpgsqlCommand(taxSql, con))
            {
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    string rawTax = reader["tax"]?.ToString() ?? "0";
                    string cleanedTax = rawTax.Replace("%", "").Trim();
                    if (decimal.TryParse(cleanedTax, out decimal taxVal))
                    {
                        Taxes.Add(new SelectListItem
                        {
                            Value = taxVal.ToString("G29"),
                            Text = rawTax.Contains("%") ? rawTax : $"{rawTax}%"
                        });
                    }
                }
            }

            // Load UOMs (Value = UnitId, Text = UomName)
            const string uomSql = @"SELECT ""UnitId"", ""UomName"" FROM public.tbluom ORDER BY ""UomName"";";
            await using (var cmd = new NpgsqlCommand(uomSql, con))
            {
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    UomList.Add(new SelectListItem
                    {
                        Value = reader["UnitId"].ToString(),
                        Text = reader["UomName"].ToString()
                    });
                }
            }
        }

        public async Task<IActionResult> OnGetFilteredItemsAsync(int? categoryId, string status, string search)
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return new JsonResult(new { success = false, message = "Invalid session." });

            var items = new List<object>();
            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            var sql = @"
                SELECT 
                    i.itemid,
                    COALESCE(i.itemname, '') AS itemname,
                    COALESCE(i.printitemname, '') AS printitemname,
                    COALESCE(i.serialno, '') AS serialno,
                    COALESCE(i.taxrate, 0) AS taxrate,
                    COALESCE(i.rate, 0) AS rate,
                    COALESCE(i.mrpprice, 0) AS mrpprice,
                    COALESCE(i.hsncode, '') AS hsncode,
                    COALESCE(i.uom, '') AS uomraw,
                    COALESCE(u.""UomName"", i.uom, '') AS uomname,
                    COALESCE(CAST(u.""UnitId"" AS VARCHAR), i.uom, '') AS uomid,
                    COALESCE(i.isactive, true) AS isactive,
                    COALESCE(i.isdisplayonline, false) AS isdisplayonline
                FROM public.tblitems i
                LEFT JOIN public.tbluom u 
                  ON (CAST(i.uom AS VARCHAR) = CAST(u.""UnitId"" AS VARCHAR) OR LOWER(i.uom) = LOWER(u.""UomName""))
                WHERE i.""CompanyId"" = @CompanyId
            ";

            if (categoryId.HasValue && categoryId.Value > 0)
            {
                sql += " AND i.categoryid = @CategoryId";
            }

            if (!string.IsNullOrEmpty(status) && status.Equals("Active", StringComparison.OrdinalIgnoreCase))
            {
                sql += " AND COALESCE(i.isactive, true) = true";
            }
            else if (!string.IsNullOrEmpty(status) && status.Equals("Inactive", StringComparison.OrdinalIgnoreCase))
            {
                sql += " AND COALESCE(i.isactive, true) = false";
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                sql += " AND (LOWER(i.itemname) LIKE LOWER(@Search) OR LOWER(i.printitemname) LIKE LOWER(@Search))";
            }

            sql += " ORDER BY i.itemname;";

            await using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@CompanyId", companyId);
            if (categoryId.HasValue && categoryId.Value > 0) cmd.Parameters.AddWithValue("@CategoryId", categoryId.Value);
            if (!string.IsNullOrWhiteSpace(search)) cmd.Parameters.AddWithValue("@Search", $"%{search.Trim()}%");

            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                items.Add(new
                {
                    itemId = Convert.ToInt32(reader["itemid"]),
                    itemName = reader["itemname"].ToString(),
                    printItemName = reader["printitemname"].ToString(),
                    serialNo = reader["serialno"].ToString(),
                    taxRate = Convert.ToDecimal(reader["taxrate"]),
                    rate = Convert.ToDecimal(reader["rate"]),
                    mrpPrice = Convert.ToDecimal(reader["mrpprice"]),
                    hsnCode = reader["hsncode"].ToString(),
                    uomName = reader["uomname"].ToString(),
                    uomId = reader["uomid"].ToString(),
                    isActive = Convert.ToBoolean(reader["isactive"]),
                    isDisplayOnline = Convert.ToBoolean(reader["isdisplayonline"])
                });
            }

            return new JsonResult(new { success = true, items });
        }

        public async Task<IActionResult> OnPostUpdateItemAsync([FromBody] ItemUpdateDto dto)
        {
            if (!await _permissionService.CanEditAsync(User, "/BulkItemUpdate_Master"))
            {
                return new JsonResult(new { success = false, message = "Access Denied." });
            }

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return new JsonResult(new { success = false, message = "Invalid session." });
            if (dto == null || dto.ItemId <= 0) return new JsonResult(new { success = false, message = "Invalid item data." });

            try
            {
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    UPDATE public.tblitems SET
                        itemname = @ItemName,
                        printitemname = @PrintItemName,
                        serialno = @SerialNo,
                        taxrate = @TaxRate,
                        rate = @Rate,
                        mrpprice = @MRPPrice,
                        hsncode = @HSNCode,
                        uom = @Uom,
                        isactive = @IsActive,
                        isdisplayonline = @IsDisplayOnline
                    WHERE itemid = @ItemId AND ""CompanyId"" = @CompanyId;
                ";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@ItemId", dto.ItemId);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.AddWithValue("@ItemName", dto.ItemName ?? "");
                cmd.Parameters.AddWithValue("@PrintItemName", dto.PrintItemName ?? "");
                cmd.Parameters.AddWithValue("@SerialNo", dto.SerialNo ?? "");
                cmd.Parameters.AddWithValue("@TaxRate", dto.TaxRate);
                cmd.Parameters.AddWithValue("@Rate", dto.Rate);
                cmd.Parameters.AddWithValue("@MRPPrice", dto.MRPPrice);
                cmd.Parameters.AddWithValue("@HSNCode", dto.HSNCode ?? "");
                cmd.Parameters.AddWithValue("@Uom", dto.UOM ?? "");
                cmd.Parameters.AddWithValue("@IsActive", dto.IsActive);
                cmd.Parameters.AddWithValue("@IsDisplayOnline", dto.IsDisplayOnline);

                int rowsAffected = await cmd.ExecuteNonQueryAsync();
                if (rowsAffected > 0)
                {
                    await _redisCache.RemoveAsync($"Items_Full_{companyId}");
                    return new JsonResult(new { success = true, message = "Item updated successfully!" });
                }

                return new JsonResult(new { success = false, message = "Item not found or no changes made." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating item {ItemId} in BulkItemUpdate", dto.ItemId);
                return new JsonResult(new { success = false, message = "Database error: " + ex.Message });
            }
        }
    }
}
