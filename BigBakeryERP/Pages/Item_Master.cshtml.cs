using Microsoft.AspNetCore.Mvc;
using BigBakeryERP.Models;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Npgsql;
using System;
using System.IO;
using System.Collections.Generic;
using Microsoft.AspNetCore.Mvc.Rendering;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using ExcelDataReader;

namespace BigBakeryERP.Pages
{
    public class ItemMasterModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<ItemMasterModel> _logger;
        private readonly RedisCacheService _redisCache;
        private readonly IPermissionService _permissionService;

        public ItemMasterModel(IConfiguration configuration, ILogger<ItemMasterModel> logger, RedisCacheService redisCache, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _redisCache = redisCache;
            _permissionService = permissionService;
        }

        [BindProperty]
        public ItemData Item { get; set; } = new ItemData();

        [BindProperty]
        public IFormFile? UploadFile { get; set; }

        public string Message { get; set; } = "";

        public List<SelectListItem> Categories { get; set; }
        public List<SelectListItem> SubCategories { get; set; }
        public List<SelectListItem> Taxes { get; set; } = new List<SelectListItem>();

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
            {
                // _logger.LogInformation("GetCompanyId: Found CompanyId {CompanyId}", companyId); // Optional: verbose
                return companyId;
            }
            _logger.LogWarning("GetCompanyId: CompanyId claim not found or invalid.");
            return Guid.Empty;
        }

        public async Task<IActionResult> OnGetAsync(int? id)
        {
            _logger.LogInformation("OnGetAsync called. User: {User}, IsAdmin: {IsAdmin}, IsUser: {IsUser}, IsEmployee: {IsEmployee}, Id: {Id}",
                User.Identity?.Name, User.IsInRole("Admin"), User.IsInRole("User"), User.IsInRole("Employee"), id);

            try {
                using var conn = new NpgsqlConnection(_conn);
                await conn.OpenAsync();
                await new NpgsqlCommand(@"
                    ALTER TABLE tblitems ADD COLUMN IF NOT EXISTS prodminqty NUMERIC(18,2) DEFAULT 0; 
                    ALTER TABLE tblitems ADD COLUMN IF NOT EXISTS minqty NUMERIC(18,2) DEFAULT 0;
                    ALTER TABLE tblitems ADD COLUMN IF NOT EXISTS mrpprice2 NUMERIC(18,2) DEFAULT 0;
                    ALTER TABLE tblitems ADD COLUMN IF NOT EXISTS rate2 NUMERIC(18,2) DEFAULT 0;
                    ALTER TABLE tblitems ADD COLUMN IF NOT EXISTS isactive BOOLEAN DEFAULT true;
                ", conn).ExecuteNonQueryAsync();
            } catch { }

            // 1. Check Role-Based Access (View Permission)
            if (!await _permissionService.CanViewAsync(User, "/Item_Master"))
            {
                _logger.LogWarning("OnGetAsync: Access Denied for /Item_Master");
                return RedirectToPage("/AccessDenied");
            }

            // Check if user is tenant (User role) and deny access to master pages
            if (User.IsInRole("User"))
            {
                _logger.LogInformation("OnGetAsync: Redirecting User role to /Billing_Sales");
                return RedirectToPage("/Billing_Sales");
            }

            Categories = new List<SelectListItem>();
            SubCategories = new List<SelectListItem>();
            Taxes = new List<SelectListItem>();

            Guid companyId = GetCompanyId();
            if (companyId == Guid.Empty)
            {
                Message = "CompanyId not found for user.";
                _logger.LogError("OnGetAsync: CompanyId is Empty.");
                return Page();
            }

            // Load Item Data if editing
            if (id.HasValue && id.Value > 0)
            {
                await LoadItemData(id.Value);
            }
            
            // Auto-generate next SerialNo only for new items
            if (Item.ItemId == 0 || Item.ItemId == null)
            {
                GenerateSerialNo(companyId);
            }



            try
            {
                await LoadDropdowns(companyId);

                Console.WriteLine($"Categories fetched: {Categories.Count}");
                Console.WriteLine($"SubCategories fetched: {SubCategories.Count}");
                Console.WriteLine($"UOMs fetched: {UomList.Count}");
            }
            catch (Exception ex)
            {
                Message = "Error fetching data: " + ex.Message;
                Console.WriteLine($"Error in OnGet: {ex.Message}");
            }

            return Page();
        }

        private async Task LoadMasterData()
        {
            // Helper to load dropdowns, extracted from OnGetAsync logic
            // We'll reuse the logic from OnGetAsync here or refactor OnGetAsync to use this.
            // For now, let's just copy the logic or call OnGetAsync? 
            // Calling OnGetAsync might return a PageResult which we don't want.
            // Let's extract the logic.

            Guid companyId = GetCompanyId();
            if (companyId == Guid.Empty) return;

            Categories = new List<SelectListItem>();
            SubCategories = new List<SelectListItem>();
            Taxes = new List<SelectListItem>();

            // ... (Copying logic from OnGetAsync essentially, or better, refactoring OnGetAsync)
            // To avoid code duplication, let's refactor OnGetAsync to call LoadMasterData.
            // But for this tool call, I'll just implement LoadMasterData and LoadItemData.

            // ... (Implementation of LoadMasterData - see below)
            await LoadDropdowns(companyId);
        }

        public List<SelectListItem> UomList { get; set; } = new List<SelectListItem>();

        private async Task LoadDropdowns(Guid companyId)
        {
            string catCacheKey = $"Categories_List_{companyId}";
            var cachedCategories = await _redisCache.GetAsync<List<SelectListItem>>(catCacheKey);

            if (cachedCategories != null)
            {
                Categories = cachedCategories;
            }
            else
            {
                using (var con = new NpgsqlConnection(_conn))
                {
                    con.Open();
                    string catQuery = @"SELECT ""categoryid"", ""category"" FROM public.tblcategory WHERE ""CompanyId"" = @CompanyId";
                    using (var cmd = new NpgsqlCommand(catQuery, con))
                    {
                        cmd.Parameters.AddWithValue("@CompanyId", companyId);
                        using (var reader = cmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                Categories.Add(new SelectListItem
                                {
                                    Value = reader["Categoryid"].ToString(),
                                    Text = reader["Category"].ToString()
                                });
                            }
                        }
                    }
                }
                await _redisCache.SetAsync(catCacheKey, Categories, TimeSpan.FromHours(1));
            }

            string subCatKey = $"SubCategories_{companyId}";
            var cachedSubCats = await _redisCache.GetAsync<List<SelectListItem>>(subCatKey);
            if (cachedSubCats != null)
            {
                SubCategories = cachedSubCats;
            }
            else
            {
                using (var con = new NpgsqlConnection(_conn))
                {
                    con.Open();
                    string subCatQuery = @"SELECT ""SubCategoryId"", ""SubCategoryName"" FROM public.tblsubcategory WHERE ""CompanyId"" = @CompanyId";
                    using (var cmd = new NpgsqlCommand(subCatQuery, con))
                    {
                        cmd.Parameters.AddWithValue("@CompanyId", companyId);
                        using (var reader = cmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                SubCategories.Add(new SelectListItem
                                {
                                    Value = reader["SubCategoryId"].ToString(),
                                    Text = reader["SubCategoryName"].ToString()
                                });
                            }
                        }
                    }
                }
                await _redisCache.SetAsync(subCatKey, SubCategories, TimeSpan.FromHours(1));
            }

            string taxKey = "Taxes_Global";
            var cachedTaxes = await _redisCache.GetAsync<List<SelectListItem>>(taxKey);
            if (cachedTaxes != null && cachedTaxes.Any())
            {
                Taxes = cachedTaxes;
            }
            else
            {
                using (var con = new NpgsqlConnection(_conn))
                {
                    con.Open();
                    // Fetch ALL taxes globally
                    string taxQuery = @"SELECT taxid, tax FROM public.tbltax";
                    using (var cmd = new NpgsqlCommand(taxQuery, con))
                    {
                        // cmd.Parameters.AddWithValue("@CompanyId", companyId); // Removed
                        using (var reader = cmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                string taxValue = Convert.ToDecimal(reader["tax"].ToString().Replace("%", "")).ToString("F2");
                                Taxes.Add(new SelectListItem
                                {
                                    Value = taxValue,
                                    Text = reader["tax"].ToString()
                                });
                            }
                        }
                    }
                }
                _logger.LogInformation("Fetched {Count} Global Taxes from DB", Taxes.Count);
                await _redisCache.SetAsync(taxKey, Taxes, TimeSpan.FromHours(1));
            }
            
            // UOM List
            // string uomKey = "UOMs_Global"; // Unused
            // var cachedUoms = await _redisCache.GetAsync<List<SelectListItem>>(uomKey); // Uncomment if caching desired
            UomList = new List<SelectListItem>();
             using (var con = new NpgsqlConnection(_conn))
            {
                con.Open();
                // Fetch ALL UOMs globally
                string uomQuery = @"SELECT ""UnitId"", ""UomName"" FROM public.tbluom"; 
                using (var cmd = new NpgsqlCommand(uomQuery, con))
                {
                    // cmd.Parameters.AddWithValue("@CompanyId", companyId); // Removed
                    using (var reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            UomList.Add(new SelectListItem
                            {
                                Value = reader["UnitId"].ToString(), 
                                Text = reader["UomName"].ToString()
                            });
                        }
                    }
                }
            }
        }

        private async Task LoadItemData(int itemId)
        {
            try
            {
                using (var con = new NpgsqlConnection(_conn))
                {
                    await con.OpenAsync();
                    // Fetch all columns needed for the form
                    string query = @"SELECT * FROM public.tblitems WHERE itemid = @ItemId";
                    using (var cmd = new NpgsqlCommand(query, con))
                    {
                        cmd.Parameters.AddWithValue("@ItemId", itemId);
                        using (var reader = await cmd.ExecuteReaderAsync())
                        {
                            if (await reader.ReadAsync())
                            {
                                

                                Item = new ItemData
                                {
                                    ItemId = itemId,
                                    ItemName = reader["itemname"]?.ToString(),
                                    CategoryId = reader["categoryid"] == DBNull.Value ? 0 : Convert.ToInt32(reader["categoryid"]),
                                    SubCategoryId = reader["subcategoryid"] == DBNull.Value ? null : Convert.ToInt32(reader["subcategoryid"]),
                                    PrintItemName = reader["printitemname"]?.ToString(),
                                    SerialNo = reader["serialno"]?.ToString(),
                                    HSNCode = reader["hsncode"]?.ToString(),
                                    UOM = reader["uom"]?.ToString(),
                                    FoodType = reader["foodtype"]?.ToString(),
                                    BarCode = reader["barcode"]?.ToString(),
                                    Description = reader["description"]?.ToString(),
                                    ProductionUOM = reader["productionuom"]?.ToString(),
                                    MinimumQty = reader["minimumqty"] == DBNull.Value ? 0 : Convert.ToDecimal(reader["minimumqty"]),
                                    BufferQty = reader["bufferqty"] == DBNull.Value ? 0 : Convert.ToDecimal(reader["bufferqty"]),
                                    ProdMinQty = reader["prodminqty"] == DBNull.Value ? 0 : Convert.ToDecimal(reader["prodminqty"]),
                                    MinQty = reader["minqty"] == DBNull.Value ? 0 : Convert.ToDecimal(reader["minqty"]),
                                    ItemCreatedBy = reader["itemcreatedby"]?.ToString(),
                                    RateType = reader["ratetype"]?.ToString(),
                                    TaxRate = reader["taxrate"] == DBNull.Value ? null : Convert.ToDecimal(reader["taxrate"]),
                                    MRPPrice = reader["mrpprice"] == DBNull.Value ? 0 : Convert.ToDecimal(reader["mrpprice"]),
                                    Rate = reader["rate"] == DBNull.Value ? 0 : Convert.ToDecimal(reader["rate"]),
                                    MRPPrice2 = reader.GetColumnSchema().Any(c => c.ColumnName == "mrpprice2") && reader["mrpprice2"] != DBNull.Value ? Convert.ToDecimal(reader["mrpprice2"]) : 0,
                                    Rate2 = reader.GetColumnSchema().Any(c => c.ColumnName == "rate2") && reader["rate2"] != DBNull.Value ? Convert.ToDecimal(reader["rate2"]) : 0,
                                    IsDisplayOnline = reader["isdisplayonline"] != DBNull.Value && Convert.ToBoolean(reader["isdisplayonline"]),
                                    IsOpenRateRequired = reader["isopenraterequired"] != DBNull.Value && Convert.ToBoolean(reader["isopenraterequired"]),
                                    QtyType = reader["qtytype"]?.ToString(),
                                    IsAddon = reader["isaddon"] != DBNull.Value && Convert.ToBoolean(reader["isaddon"]),
                                    MaintenanceStock = reader["maintenancestock"] != DBNull.Value && Convert.ToBoolean(reader["maintenancestock"]),
                                    IsNegativeStockAllowed = reader["isnegativestockallowed"] != DBNull.Value && Convert.ToBoolean(reader["isnegativestockallowed"]),
                                    IsKOTRequired = reader["iskotrequired"] != DBNull.Value && Convert.ToBoolean(reader["iskotrequired"]),
                                    IsCookingInstructionRequired = reader["iscookinginstructionrequired"] != DBNull.Value && Convert.ToBoolean(reader["iscookinginstructionrequired"]),
                                    IsBarcodeRequired = reader["isbarcoderequired"] != DBNull.Value && Convert.ToBoolean(reader["isbarcoderequired"]),
                                    IsActive = reader.GetColumnSchema().Any(c => c.ColumnName == "isactive") && reader["isactive"] != DBNull.Value ? Convert.ToBoolean(reader["isactive"]) : true,
                                    ImagePath = reader["imagepath"]?.ToString()
                                };
                                
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading item data for edit");
                Message = "Error loading item: " + ex.Message;
            }
        }

        private void GenerateSerialNo(Guid companyId)
        {
            try
            {
                using (var con = new NpgsqlConnection(_conn))
                {
                    con.Open();
                    string serialNoQuery = @"SELECT COALESCE(MAX(CAST(serialno AS INTEGER)), 0) + 1 FROM public.tblitems WHERE ""CompanyId"" = @CompanyId AND serialno ~ '^[0-9]+$'";
                    using (var cmd = new NpgsqlCommand(serialNoQuery, con))
                    {
                        cmd.Parameters.AddWithValue("@CompanyId", companyId);
                        var result = cmd.ExecuteScalar();
                        if (result != null && result != DBNull.Value)
                        {
                            Item.SerialNo = result.ToString();
                            _logger.LogInformation("Generated SerialNo: {SerialNo}", Item.SerialNo);
                        }
                        else
                        {
                            Item.SerialNo = "1";
                            _logger.LogInformation("No existing SerialNo found, defaulting to 1");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating SerialNo");
                Item.SerialNo = "1"; // Default to 1 if error
            }
        }



        public async Task<IActionResult> OnPostAsync(int? editItemId)
        {
            _logger.LogInformation("OnPostAsync called. EditItemId: {EditItemId}", editItemId);
            // This handler is called when posting from ItemList for editing
            if (editItemId.HasValue && editItemId.Value > 0)
            {
                await LoadMasterData(); // Ensure dropdowns are loaded
                await LoadItemData(editItemId.Value);
            }
            else
            {
                // If no ID, just load master data for a new item
                await LoadMasterData();
                GenerateSerialNo(GetCompanyId());
            }
            return Page();
        }

        public async Task<IActionResult> OnPostSaveAsync()
        {
            _logger.LogInformation("OnPostSaveAsync called by user: {User}", User.Identity?.Name);

            if (!ModelState.IsValid)
            {
                _logger.LogWarning("ModelState is invalid. Errors:");
                foreach (var modelState in ModelState.Values)
                {
                    foreach (var error in modelState.Errors)
                    {
                        _logger.LogWarning("- {ErrorMessage}", error.ErrorMessage);
                    }
                }
                await LoadMasterData();
                return Page();
            }

            // Check Permissions
            bool isInsert = (Item.ItemId == null || Item.ItemId == 0);
            _logger.LogInformation("Operation type: {Type} (ItemId: {ItemId})", isInsert ? "Insert" : "Update", Item.ItemId);

            if (isInsert)
            {
                if (!await _permissionService.CanAddAsync(User, "/Item_Master"))
                {
                    _logger.LogWarning("User {User} denied ADD permission for /Item_Master", User.Identity?.Name);
                    TempData["Message"] = "You do not have permission to ADD items.";
                    return RedirectToPage("/ItemList_Master");
                }
                _logger.LogInformation("User {User} granted ADD permission", User.Identity?.Name);
            }
            else
            {
                if (!await _permissionService.CanEditAsync(User, "/Item_Master"))
                {
                    _logger.LogWarning("User {User} denied EDIT permission for /Item_Master", User.Identity?.Name);
                    TempData["Message"] = "You do not have permission to EDIT items.";
                    return RedirectToPage("/ItemList_Master");
                }
                _logger.LogInformation("User {User} granted EDIT permission", User.Identity?.Name);
            }

            if (Item.RateType == "Inclusive")
            {
                decimal tax = Item.TaxRate ?? 0;
                Item.Rate = Item.MRPPrice / (1 + tax / 100);
                Item.Rate2 = Item.MRPPrice2 / (1 + tax / 100);
            }
            else // Exclusive
            {
                Item.Rate = Item.MRPPrice;
                Item.Rate2 = Item.MRPPrice2;
            }

            // Handle file upload
            if (UploadFile != null)
            {
                string uploadsFolder = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "uploads");
                if (!Directory.Exists(uploadsFolder))
                {
                    Directory.CreateDirectory(uploadsFolder);
                }

                string uniqueFileName = Guid.NewGuid().ToString() + "_" + UploadFile.FileName;
                string filePath = Path.Combine(uploadsFolder, uniqueFileName);

                using (var fileStream = new FileStream(filePath, FileMode.Create))
                {
                    UploadFile.CopyTo(fileStream);
                }
                Item.ImagePath = "/uploads/" + uniqueFileName;
            }



            try
            {
                using (var con = new NpgsqlConnection(_conn))
                {
                    con.Open();

                    string sql;
                    // isInsert is already declared at the top of the method

                    if (isInsert)
                    {
                        sql = @"INSERT INTO public.tblitems (
                                    ""CompanyId"", itemtype, itemname, categoryid, subcategoryid, printitemname, 
                                    serialno, hsncode, uom, foodtype, barcode, description, productionuom, minimumqty, bufferqty, prodminqty, minqty, 
                                    itemcreatedate, itemcreatedby, ratetype, taxrate, mrpprice, rate, 
                                    isdisplayonline, isopenraterequired, qtytype, isaddon, 
                                    maintenancestock, isnegativestockallowed, iskotrequired, 
                                    iscookinginstructionrequired, isbarcoderequired, imagepath, mrpprice2, rate2, isactive
                                ) VALUES (
                                    @p_companyid, @p_itemtype, @p_itemname, @p_categoryid, @p_subcategoryid, @p_printitemname, 
                                    @p_serialno, @p_hsncode, @p_uom, @p_foodtype, @p_barcode, @p_description, @p_productionuom, @p_minimumqty, @p_bufferqty, @p_prodminqty, @p_minqty, 
                                    @p_itemcreatedate, @p_itemcreatedby, @p_ratetype, @p_taxrate, @p_mrpprice, @p_rate, 
                                    @p_isdisplayonline, @p_isopenraterequired, @p_qtytype, @p_isaddon, 
                                    @p_maintenancestock, @p_isnegativestockallowed, @p_iskotrequired, 
                                    @p_iscookinginstructionrequired, @p_isbarcoderequired, @p_imagepath, @p_mrpprice2, @p_rate2, @p_isactive
                                ) RETURNING itemid;";
                    }
                    else
                    {
                        sql = @"UPDATE public.tblitems SET
                                    ""CompanyId"" = @p_companyid,
                                    itemtype = @p_itemtype,
                                    itemname = @p_itemname,
                                    categoryid = @p_categoryid,
                                    subcategoryid = @p_subcategoryid,
                                    printitemname = @p_printitemname,
                                    serialno = @p_serialno,
                                    hsncode = @p_hsncode,
                                    uom = @p_uom,
                                    foodtype = @p_foodtype,
                                    barcode = @p_barcode,
                                    description = @p_description,
                                    productionuom = @p_productionuom,
                                    minimumqty = @p_minimumqty,
                                    bufferqty = @p_bufferqty,
                                    prodminqty = @p_prodminqty,
                                    minqty = @p_minqty,
                                    ratetype = @p_ratetype,
                                    taxrate = @p_taxrate,
                                    mrpprice = @p_mrpprice,
                                    rate = @p_rate,
                                    mrpprice2 = @p_mrpprice2,
                                    rate2 = @p_rate2,
                                    isdisplayonline = @p_isdisplayonline,
                                    isopenraterequired = @p_isopenraterequired,
                                    qtytype = @p_qtytype,
                                    isaddon = @p_isaddon,
                                    maintenancestock = @p_maintenancestock,
                                    isnegativestockallowed = @p_isnegativestockallowed,
                                    iskotrequired = @p_iskotrequired,
                                    iscookinginstructionrequired = @p_iscookinginstructionrequired,
                                    isbarcoderequired = @p_isbarcoderequired,
                                    imagepath = @p_imagepath,
                                    isactive = @p_isactive
                                WHERE itemid = @p_itemid RETURNING itemid;";
                    }

                    using (var cmd = new NpgsqlCommand(sql, con))
                    {
                        cmd.Parameters.AddWithValue("@p_itemid", Item.ItemId ?? 0);
                        cmd.Parameters.AddWithValue("@p_companyid", GetCompanyId());
                        cmd.Parameters.AddWithValue("@p_itemtype", Item.ItemType ?? "");
                        cmd.Parameters.AddWithValue("@p_itemname", Item.ItemName ?? "");
                        cmd.Parameters.AddWithValue("@p_categoryid", Item.CategoryId);
                        cmd.Parameters.AddWithValue("@p_subcategoryid", Item.SubCategoryId ?? (object)DBNull.Value);
                        cmd.Parameters.AddWithValue("@p_printitemname", Item.PrintItemName ?? "");
                        cmd.Parameters.AddWithValue("@p_serialno", Item.SerialNo ?? "");
                        cmd.Parameters.AddWithValue("@p_hsncode", Item.HSNCode ?? "");
                        cmd.Parameters.AddWithValue("@p_uom", Item.UOM ?? "");
                        cmd.Parameters.AddWithValue("@p_foodtype", Item.FoodType ?? "");
                        cmd.Parameters.AddWithValue("@p_barcode", Item.BarCode ?? "");
                        cmd.Parameters.AddWithValue("@p_description", Item.Description ?? "");
                        cmd.Parameters.AddWithValue("@p_productionuom", Item.ProductionUOM ?? "");
                        cmd.Parameters.AddWithValue("@p_minimumqty", Item.MinimumQty);
                        cmd.Parameters.AddWithValue("@p_bufferqty", Item.BufferQty);
                        cmd.Parameters.AddWithValue("@p_prodminqty", Item.ProdMinQty);
                        cmd.Parameters.AddWithValue("@p_minqty", Item.MinQty);
                        cmd.Parameters.AddWithValue("@p_itemcreatedate", DateTime.Now);
                        cmd.Parameters.AddWithValue("@p_itemcreatedby", User?.FindFirst("UserName")?.Value ?? User?.Identity?.Name ?? "Admin");
                        cmd.Parameters.AddWithValue("@p_ratetype", Item.RateType ?? "");
                        cmd.Parameters.AddWithValue("@p_taxrate", Item.TaxRate ?? (object)DBNull.Value);
                        cmd.Parameters.AddWithValue("@p_mrpprice", Item.MRPPrice);
                        cmd.Parameters.AddWithValue("@p_rate", Item.Rate);
                        cmd.Parameters.AddWithValue("@p_mrpprice2", Item.MRPPrice2);
                        cmd.Parameters.AddWithValue("@p_rate2", Item.Rate2);
                        cmd.Parameters.AddWithValue("@p_isdisplayonline", Item.IsDisplayOnline);
                        cmd.Parameters.AddWithValue("@p_isopenraterequired", Item.IsOpenRateRequired);
                        cmd.Parameters.AddWithValue("@p_qtytype", Item.QtyType ?? "");
                        cmd.Parameters.AddWithValue("@p_isaddon", Item.IsAddon);
                        cmd.Parameters.AddWithValue("@p_maintenancestock", Item.MaintenanceStock);
                        cmd.Parameters.AddWithValue("@p_isnegativestockallowed", Item.IsNegativeStockAllowed);
                        cmd.Parameters.AddWithValue("@p_iskotrequired", Item.IsKOTRequired);
                        cmd.Parameters.AddWithValue("@p_iscookinginstructionrequired", Item.IsCookingInstructionRequired);
                        cmd.Parameters.AddWithValue("@p_isbarcoderequired", Item.IsBarcodeRequired);
                        cmd.Parameters.AddWithValue("@p_imagepath", Item.ImagePath ?? (object)DBNull.Value);
                        cmd.Parameters.AddWithValue("@p_isactive", Item.IsActive);

                        _logger.LogInformation("Executing SQL for {Operation}. ItemName: {ItemName}, CompanyId: {CompanyId}",
                            isInsert ? "Insert" : "Update", Item.ItemName, GetCompanyId());

                        // Execute the command and get the itemid
                        var result = cmd.ExecuteScalar();
                        int newItemId = Convert.ToInt32(result);

                        _logger.LogInformation("Item saved successfully with ID: {NewItemId}", newItemId);
                    }

                    await _redisCache.RemoveAsync($"Items_Full_{GetCompanyId()}");

                    TempData["Message"] = "Item saved successfully!";
                    return RedirectToPage("/ItemList_Master");
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error inserting/updating item. Message: {Message}", ex.Message);
                TempData["Message"] = "Error: " + ex.Message;
                return Page();
            }
        }

        [BindProperty]
        public IFormFile? ImportFile { get; set; }

        public async Task<IActionResult> OnPostImportAsync()
        {
            if (ImportFile == null || ImportFile.Length == 0)
            {
                TempData["Message"] = "Please select a file to import.";
                return Page();
            }

            var extension = Path.GetExtension(ImportFile.FileName).ToLower();
            if (extension != ".xlsx")
            {
                TempData["Message"] = "Only Excel files (.xlsx) are allowed.";
                return Page();
            }

            int successCount = 0;
            int errorCount = 0;
            var errorMessages = new List<string>();

            try
            {
                var companyId = GetCompanyId();
                if (companyId == Guid.Empty) return Unauthorized();

                System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
                using (var stream = ImportFile.OpenReadStream())
                {
                    using (var reader = ExcelDataReader.ExcelReaderFactory.CreateReader(stream))
                    {
                        var result = reader.AsDataSet(new ExcelDataReader.ExcelDataSetConfiguration()
                        {
                            ConfigureDataTable = (_) => new ExcelDataReader.ExcelDataTableConfiguration()
                            {
                                UseHeaderRow = true
                            }
                        });


                        var dataTable = result.Tables[0];
                        
                        // Robust Column Detection (Trim + Case Insensitive)
                        string GetCol(string name) => dataTable.Columns.Cast<System.Data.DataColumn>()
                                                        .FirstOrDefault(c => c.ColumnName.Trim().Equals(name, StringComparison.OrdinalIgnoreCase))?.ColumnName;

                        string colType = GetCol("Item Type") ?? GetCol("ItemType");
                        string colCategoryId = GetCol("CategoryId") ?? GetCol("Category Id") ?? GetCol("Categoryid");
                        string colGroup = GetCol("Group") ?? GetCol("Category");
                        string colItem = GetCol("Item") ?? GetCol("ItemName");
                        string colMRP = GetCol("MRP") ?? GetCol("Total");
                        string colMRP2 = GetCol("MRP2") ?? GetCol("MRP 2") ?? GetCol("MRPPrice2");
                        string colRate = GetCol("Rate");
                        string colTaxRate = GetCol("Tax %") ?? GetCol("TaxRate") ?? GetCol("Tax");
                        string colSerial = GetCol("Serial No") ?? GetCol("SerialNo");
                        string colPrint = GetCol("Print Item Name") ?? GetCol("PrintItemName");
                        string colUom = GetCol("Uom") ?? GetCol("UOM");
                        string colFoodType = GetCol("FoodType") ?? GetCol("Food Type");
                        string colIsAddon = GetCol("IsAddon") ?? GetCol("Is Addon");

                        // Basic validation that required columns exist
                        if ((colGroup == null && colCategoryId == null) || colItem == null)
                        {
                            TempData["Message"] = $"Invalid Template. Missing required columns: {(colGroup == null && colCategoryId == null ? "Category/CategoryId " : "")}{(colItem == null ? "Item/ItemName " : "")}. Found: {string.Join(", ", dataTable.Columns.Cast<System.Data.DataColumn>().Select(c => c.ColumnName).Take(5))}";
                            return Page();
                        }

                        using (var con = new NpgsqlConnection(_conn))
                        {
                            await con.OpenAsync();

                            foreach (System.Data.DataRow row in dataTable.Rows)
                            {
                                try
                                {
                                    var itemName = row[colItem]?.ToString()?.Trim();
                                    if (string.IsNullOrWhiteSpace(itemName)) continue;

                                    int catId = 0;
                                    bool hasCategoryId = false;

                                    if (colCategoryId != null && int.TryParse(row[colCategoryId]?.ToString(), out int parsedCatId))
                                    {
                                        using (var cmdVerify = new NpgsqlCommand(@"SELECT ""categoryid"" FROM tblcategory WHERE ""categoryid"" = @catid AND ""CompanyId"" = @companyid", con))
                                        {
                                            cmdVerify.Parameters.AddWithValue("catid", parsedCatId);
                                            cmdVerify.Parameters.AddWithValue("companyid", companyId);
                                            var val = await cmdVerify.ExecuteScalarAsync();
                                            if (val != null)
                                            {
                                                catId = Convert.ToInt32(val);
                                                hasCategoryId = true;
                                            }
                                        }
                                        if (!hasCategoryId)
                                        {
                                            throw new Exception($"CategoryId {parsedCatId} not found in database for this company.");
                                        }
                                    }

                                    if (!hasCategoryId)
                                    {
                                        var categoryName = colGroup != null ? row[colGroup]?.ToString()?.Trim() : null;
                                        if (string.IsNullOrEmpty(categoryName)) throw new Exception("Category/Group Name or CategoryId is required.");

                                        // Fallback check if categoryName string itself is a numeric ID and exists in database
                                        if (int.TryParse(categoryName, out int parsedCatIdByName))
                                        {
                                            using (var cmdVerify = new NpgsqlCommand(@"SELECT ""categoryid"" FROM tblcategory WHERE ""categoryid"" = @catid AND ""CompanyId"" = @companyid", con))
                                            {
                                                cmdVerify.Parameters.AddWithValue("catid", parsedCatIdByName);
                                                cmdVerify.Parameters.AddWithValue("companyid", companyId);
                                                var val = await cmdVerify.ExecuteScalarAsync();
                                                if (val != null)
                                                {
                                                    catId = Convert.ToInt32(val);
                                                    hasCategoryId = true;
                                                }
                                            }
                                        }

                                        if (!hasCategoryId)
                                        {
                                            catId = await GetOrCreateCategory(categoryName, companyId, con);
                                        }
                                    }

                                    var itemType = colType != null ? row[colType]?.ToString()?.Trim() ?? "Product" : "Product";
                                    var serialNo = colSerial != null ? row[colSerial]?.ToString()?.Trim() ?? "0" : "0";
                                    var printName = colPrint != null ? row[colPrint]?.ToString()?.Trim() ?? itemName : itemName;

                                    decimal mrp = 0;
                                    if (colMRP != null && decimal.TryParse(row[colMRP]?.ToString(), out decimal parsedMRP)) mrp = parsedMRP;

                                    decimal mrp2 = 0;
                                    if (colMRP2 != null && decimal.TryParse(row[colMRP2]?.ToString(), out decimal parsedMRP2)) mrp2 = parsedMRP2;

                                    decimal taxRate = 0;
                                    if (colTaxRate != null && decimal.TryParse(row[colTaxRate]?.ToString(), out decimal parsedTax)) taxRate = parsedTax;

                                    decimal rate = 0;
                                    if (colRate != null && decimal.TryParse(row[colRate]?.ToString(), out decimal parsedRate)) rate = parsedRate;

                                    var uom = colUom != null ? row[colUom]?.ToString()?.Trim() ?? "NOS" : "NOS";
                                    var foodType = colFoodType != null ? row[colFoodType]?.ToString()?.Trim() ?? "VEG" : "VEG";

                                    bool isAddon = false;
                                    if (colIsAddon != null) {
                                        var val = row[colIsAddon]?.ToString()?.Trim()?.ToUpper();
                                        if (val == "Y" || val == "TRUE" || val == "YES") isAddon = true;
                                    }

                                    int uomId = await GetOrCreateGlobalUOMAndGetId(uom, companyId, con);
                                    string uomValToInsert = uomId > 0 ? uomId.ToString() : uom;

                                    if (itemType.Equals("OrderItem", StringComparison.OrdinalIgnoreCase))
                                    {
                                        // 1. Get or Create Flavour
                                        int flavourId = 0;
                                        using (var cmdFlavour = new NpgsqlCommand(@"SELECT flavourid FROM public.tblflavourmaster WHERE LOWER(flavourname) = LOWER(@name) AND ""CompanyId"" = @companyid", con))
                                        {
                                            cmdFlavour.Parameters.AddWithValue("name", itemName);
                                            cmdFlavour.Parameters.AddWithValue("companyid", companyId);
                                            var fRes = await cmdFlavour.ExecuteScalarAsync();
                                            if (fRes != null) flavourId = Convert.ToInt32(fRes);
                                            else
                                            {
                                                using (var cmdInsF = new NpgsqlCommand(@"INSERT INTO public.tblflavourmaster (flavourname, ""CompanyId"", isactive) VALUES (@name, @companyid, true) RETURNING flavourid", con))
                                                {
                                                    cmdInsF.Parameters.AddWithValue("name", itemName);
                                                    cmdInsF.Parameters.AddWithValue("companyid", companyId);
                                                    flavourId = Convert.ToInt32(await cmdInsF.ExecuteScalarAsync());
                                                }
                                            }
                                        }

                                        // 2. Insert into tblorderitem
                                        string sqlOrder = @"INSERT INTO public.tblorderitem (""CompanyId"", categoryid, flavourid, rate, mrp, tax, taxvalue, isactive, createdat)
                                                           VALUES (@CompanyId, @CategoryId, @FlavourId, @Rate, @MRP, @Tax, @TaxRate, true, NOW())";
                                        using (var cmdOrder = new NpgsqlCommand(sqlOrder, con))
                                        {
                                            cmdOrder.Parameters.AddWithValue("CompanyId", companyId);
                                            cmdOrder.Parameters.AddWithValue("CategoryId", catId);
                                            cmdOrder.Parameters.AddWithValue("FlavourId", flavourId);
                                            cmdOrder.Parameters.AddWithValue("Rate", rate > 0 ? rate : (mrp / (1 + (taxRate / 100))));
                                            cmdOrder.Parameters.AddWithValue("MRP", mrp);
                                            cmdOrder.Parameters.AddWithValue("Tax", mrp - (rate > 0 ? rate : (mrp / (1 + (taxRate / 100)))));
                                            cmdOrder.Parameters.AddWithValue("TaxRate", taxRate);
                                            await cmdOrder.ExecuteNonQueryAsync();
                                        }
                                    }
                                    else
                                    {
                                         // Check if item exists in public.tblitems
                                         int existingItemId = 0;
                                         using (var cmdCheck = new NpgsqlCommand(@"SELECT itemid FROM public.tblitems WHERE LOWER(itemname) = LOWER(@ItemName) AND ""CompanyId"" = @CompanyId", con))
                                         {
                                             cmdCheck.Parameters.AddWithValue("@ItemName", itemName);
                                             cmdCheck.Parameters.AddWithValue("@CompanyId", companyId);
                                             var existingVal = await cmdCheck.ExecuteScalarAsync();
                                             if (existingVal != null) existingItemId = Convert.ToInt32(existingVal);
                                         }

                                         if (existingItemId > 0)
                                         {
                                             // Update existing item's mrpprice2 and rate2
                                             string sqlUpdate = @"UPDATE public.tblitems SET 
                                                                 mrpprice2 = @MRPPrice2, 
                                                                 rate2 = @Rate2,
                                                                 mrpprice = @MRPPrice,
                                                                 rate = @Rate,
                                                                 taxrate = @TaxRate
                                                                 WHERE itemid = @ItemId";
                                             using (var cmdUp = new NpgsqlCommand(sqlUpdate, con))
                                             {
                                                 cmdUp.Parameters.AddWithValue("@ItemId", existingItemId);
                                                 cmdUp.Parameters.AddWithValue("@MRPPrice", mrp);
                                                 cmdUp.Parameters.AddWithValue("@Rate", rate > 0 ? rate : (mrp / (1 + (taxRate / 100))));
                                                 cmdUp.Parameters.AddWithValue("@TaxRate", taxRate);
                                                 cmdUp.Parameters.AddWithValue("@MRPPrice2", mrp2);
                                                 cmdUp.Parameters.AddWithValue("@Rate2", mrp2 / (1 + (taxRate / 100)));
                                                 await cmdUp.ExecuteNonQueryAsync();
                                             }
                                         }
                                         else
                                         {
                                             // Normal Item Insertion
                                             string sql = @"INSERT INTO public.tblitems (
                                                 ""CompanyId"", itemname, categoryid, printitemname, 
                                                 itemtype, mrpprice, rate, taxrate, serialno,
                                                 isdisplayonline, isopenraterequired, qtytype, isaddon, maintenancestock, 
                                                 isnegativestockallowed, iskotrequired, iscookinginstructionrequired, isbarcoderequired,
                                                 itemcreatedate, itemcreatedby, uom, foodtype, mrpprice2, rate2
                                             ) VALUES (
                                                 @CompanyId, @ItemName, @CategoryId, @PrintItemName,
                                                 @ItemType, @MRPPrice, @Rate, @TaxRate, @SerialNo,
                                                 true, false, 'Integer', @IsAddon, true, false, true, false, false,
                                                 NOW(), @CreatedBy, @Uom, @FoodType, @MRPPrice2, @Rate2
                                             )";

                                             using (var cmd = new NpgsqlCommand(sql, con))
                                             {
                                                 cmd.Parameters.AddWithValue("@CompanyId", companyId);
                                                 cmd.Parameters.AddWithValue("@ItemName", itemName);
                                                 cmd.Parameters.AddWithValue("@CategoryId", catId);
                                                 cmd.Parameters.AddWithValue("@PrintItemName", printName);
                                                 cmd.Parameters.AddWithValue("@ItemType", itemType);
                                                 cmd.Parameters.AddWithValue("@MRPPrice", mrp);
                                                 cmd.Parameters.AddWithValue("@Rate", rate > 0 ? rate : (mrp / (1 + (taxRate / 100))));
                                                 cmd.Parameters.AddWithValue("@TaxRate", taxRate);
                                                 cmd.Parameters.AddWithValue("@SerialNo", serialNo);
                                                 cmd.Parameters.AddWithValue("@CreatedBy", User?.Identity?.Name ?? "BulkImport");
                                                 cmd.Parameters.AddWithValue("@Uom", uomValToInsert);
                                                 cmd.Parameters.AddWithValue("@FoodType", foodType);
                                                 cmd.Parameters.AddWithValue("@IsAddon", isAddon);
                                                 cmd.Parameters.AddWithValue("@MRPPrice2", mrp2);
                                                 cmd.Parameters.AddWithValue("@Rate2", mrp2 / (1 + (taxRate / 100)));
                                                 await cmd.ExecuteNonQueryAsync();
                                             }
                                         }
                                    }
                                    successCount++;
                                }
                                catch (Exception ex)
                                {
                                    errorCount++;
                                    errorMessages.Add($"Row {dataTable.Rows.IndexOf(row) + 2}: {ex.Message}");
                                }
                            }
                        }
                    }
                }

                await _redisCache.RemoveAsync($"Items_Full_{GetCompanyId()}"); // Invalidate Item Cache
                await _redisCache.RemoveAsync($"Categories_Full_{GetCompanyId()}"); // Invalidate Full Cat Cache
                await _redisCache.RemoveAsync($"Categories_List_{GetCompanyId()}"); // Invalidate Cat List Cache
                await _redisCache.RemoveAsync($"SubCategories_{GetCompanyId()}"); // Invalidate SubCat Cache
                await _redisCache.RemoveAsync($"Taxes_Global"); // Invalidate Global Tax Cache
                await _redisCache.RemoveAsync($"UOMs_Global"); // Invalidate Global UOM Cache

                string msg = $"Smart Import Completed. Success: {successCount}, Failed: {errorCount}.";
                if (errorMessages.Any())
                {
                    msg += " Errors: " + string.Join("; ", errorMessages.Take(5));
                    if (errorMessages.Count > 5) msg += "...";
                }
                TempData["Message"] = msg;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Import Failed");
                TempData["Message"] = "Import Error: " + ex.Message;
            }

            return RedirectToPage("/ItemList_Master");
        }

        private bool GetBool(System.Data.DataRow row, string colName, bool defaultVal = false)
        {
            if (!row.Table.Columns.Contains(colName)) return defaultVal;
            var val = row[colName]?.ToString();
            if (string.IsNullOrWhiteSpace(val)) return defaultVal;
            val = val.Trim().ToLower();
            return val == "true" || val == "1" || val == "yes";
        }

        // Helper Methods for Smart Bulk Upload
        private async Task<int> GetOrCreateCategory(string categoryName, Guid companyId, NpgsqlConnection con)
        {
            // Case-insensitive check
            using (var cmdCheck = new NpgsqlCommand(@"SELECT ""categoryid"" FROM tblcategory WHERE LOWER(""category"") = LOWER(@name) AND ""CompanyId"" = @companyid", con))
            {
                cmdCheck.Parameters.AddWithValue("name", categoryName.Trim());
                cmdCheck.Parameters.AddWithValue("companyid", companyId);
                var result = await cmdCheck.ExecuteScalarAsync();
                if (result != null) return Convert.ToInt32(result);
            }

            // Create if missing
            using (var cmdInsert = new NpgsqlCommand(@"INSERT INTO tblcategory (""CompanyId"", ""category"", ""PrintCategory"", ""CatType"", ""IsActive"") 
                                                       VALUES (@companyid, @name, @name, 'N', true) RETURNING ""categoryid""", con))
            {
                cmdInsert.Parameters.AddWithValue("companyid", companyId);
                cmdInsert.Parameters.AddWithValue("name", categoryName.Trim());
                return Convert.ToInt32(await cmdInsert.ExecuteScalarAsync());
            }
        }

        private async Task<int?> GetOrCreateSubCategory(string subCategoryName, int categoryId, Guid companyId, NpgsqlConnection con)
        {
            if (string.IsNullOrWhiteSpace(subCategoryName)) return null;

            using (var cmdCheck = new NpgsqlCommand(@"SELECT ""SubCategoryId"" FROM tblsubcategory WHERE LOWER(""SubCategoryName"") = LOWER(@name) AND ""CategoryId"" = @catid AND ""CompanyId"" = @companyid", con))
            {
                cmdCheck.Parameters.AddWithValue("name", subCategoryName.Trim());
                cmdCheck.Parameters.AddWithValue("catid", categoryId);
                cmdCheck.Parameters.AddWithValue("companyid", companyId);
                var result = await cmdCheck.ExecuteScalarAsync();
                if (result != null) return Convert.ToInt32(result);
            }

            // Create if missing
            using (var cmdInsert = new NpgsqlCommand(@"INSERT INTO tblsubcategory (""CompanyId"", ""CategoryId"", ""SubCategoryName"", ""IsActive"") 
                                                       VALUES (@companyid, @catid, @name, true) RETURNING ""SubCategoryId""", con))
            {
                cmdInsert.Parameters.AddWithValue("companyid", companyId);
                cmdInsert.Parameters.AddWithValue("catid", categoryId);
                cmdInsert.Parameters.AddWithValue("name", subCategoryName.Trim());
                return Convert.ToInt32(await cmdInsert.ExecuteScalarAsync());
            }
        }

        private async Task<int> GetOrCreateGlobalUOMAndGetId(string uomName, Guid companyId, NpgsqlConnection con)
        {
            if (string.IsNullOrWhiteSpace(uomName)) return 0;

            // Global Check
            using (var cmdCheck = new NpgsqlCommand(@"SELECT ""UnitId"" FROM tbluom WHERE LOWER(""UomName"") = LOWER(@name)", con))
            {
                cmdCheck.Parameters.AddWithValue("name", uomName.Trim());
                var result = await cmdCheck.ExecuteScalarAsync();
                if (result != null) return Convert.ToInt32(result); // Exists globally
            }

            // Create if missing globally (Owner = current company)
            using (var cmdInsert = new NpgsqlCommand(@"INSERT INTO tbluom (""CompanyId"", ""UomName"", ""IsActive"") 
                                                       VALUES (@companyid, @name, true) RETURNING ""UnitId""", con))
            {
                cmdInsert.Parameters.AddWithValue("companyid", companyId);
                cmdInsert.Parameters.AddWithValue("name", uomName.Trim());
                var newId = await cmdInsert.ExecuteScalarAsync();
                return newId != null ? Convert.ToInt32(newId) : 0;
            }
        }

        private async Task GetOrCreateGlobalTax(decimal taxRate, Guid companyId, NpgsqlConnection con)
        {
            string taxName = $"{taxRate}%";

            // Global Check
            using (var cmdCheck = new NpgsqlCommand(@"SELECT taxid FROM tbltax WHERE LOWER(tax) = LOWER(@name)", con))
            {
                cmdCheck.Parameters.AddWithValue("name", taxName);
                var result = await cmdCheck.ExecuteScalarAsync();
                if (result != null) return; // Exists globally
            }

            // Create if missing globally (Owner = current company)
            using (var cmdInsert = new NpgsqlCommand(@"INSERT INTO tbltax (""CompanyId"", tax, ""IsActive"") 
                                                       VALUES (@companyid, @name, true)", con))
            {
                cmdInsert.Parameters.AddWithValue("companyid", companyId);
                cmdInsert.Parameters.AddWithValue("name", taxName);
                await cmdInsert.ExecuteNonQueryAsync();
            }
        }

        public IActionResult OnGetDownloadSample()
        {
            // Generate Excel File
            using (var workbook = new ClosedXML.Excel.XLWorkbook())
            {
                var worksheet = workbook.Worksheets.Add("ItemMaster");

                var headers = new[] { "Category", "ItemName", "Rate", "Tax %", "MRP", "Uom", "FoodType", "IsAddon" };

                for (int i = 0; i < headers.Length; i++)
                {
                    worksheet.Cell(1, i + 1).Value = headers[i];
                    worksheet.Cell(1, i + 1).Style.Font.Bold = true;
                    worksheet.Cell(1, i + 1).Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.LightGray;
                }

                // --- Sample Data ---
                int row = 2;
                worksheet.Cell(row, 1).Value = "ARABIAN SWEETS"; // Category
                worksheet.Cell(row, 2).Value = "AS Baklava (250 g - Box)"; // ItemName
                worksheet.Cell(row, 3).Value = 333.33; // Rate
                worksheet.Cell(row, 4).Value = 5; // Tax %
                worksheet.Cell(row, 5).Value = 350; // MRP
                worksheet.Cell(row, 6).Value = "NOS"; // Uom
                worksheet.Cell(row, 7).Value = "VEG"; // FoodType
                worksheet.Cell(row, 8).Value = "N"; // IsAddon

                row++;
                worksheet.Cell(row, 1).Value = "Beverages"; // Category
                worksheet.Cell(row, 2).Value = "BE Grape Juice"; // ItemName
                worksheet.Cell(row, 3).Value = 61.9; // Rate
                worksheet.Cell(row, 4).Value = 5; // Tax %
                worksheet.Cell(row, 5).Value = 65; // MRP
                worksheet.Cell(row, 6).Value = "NOS"; // Uom
                worksheet.Cell(row, 7).Value = "VEG"; // FoodType
                worksheet.Cell(row, 8).Value = "N"; // IsAddon

                worksheet.Columns().AdjustToContents();

                using (var stream = new MemoryStream())
                {
                    workbook.SaveAs(stream);
                    var content = stream.ToArray();
                    return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "ItemMaster_Sample.xlsx");
                }
            }


        }

        public async Task<IActionResult> OnGetDownloadAvailableItemsAsync()
        {
            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return Unauthorized();

            using (var workbook = new ClosedXML.Excel.XLWorkbook())
            {
                var worksheet = workbook.Worksheets.Add("Available Items");
                var headers = new[] { "CategoryId", "Category", "ItemName", "Rate", "Tax", "MRP", "MRP2" };

                for (int i = 0; i < headers.Length; i++)
                {
                    worksheet.Cell(1, i + 1).Value = headers[i];
                    worksheet.Cell(1, i + 1).Style.Font.Bold = true;
                    worksheet.Cell(1, i + 1).Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.LightGray;
                }

                int row = 2;
                using (var conn = new NpgsqlConnection(_conn))
                {
                    await conn.OpenAsync();
                    string query = @"SELECT COALESCE(i.categoryid, 0) as categoryid,
                                            COALESCE(c.category, '') as category, 
                                            i.itemname, 
                                            COALESCE(i.rate, 0) as rate, 
                                            COALESCE(i.taxrate, 0) as taxrate, 
                                            COALESCE(i.mrpprice, 0) as mrpprice, 
                                            COALESCE(i.mrpprice2, 0) as mrpprice2
                                     FROM public.tblitems i
                                     LEFT JOIN public.tblcategory c ON i.categoryid = c.categoryid AND i.""CompanyId"" = c.""CompanyId""
                                     WHERE i.""CompanyId"" = @CompanyId
                                     ORDER BY i.itemname";
                    using (var cmd = new NpgsqlCommand(query, conn))
                    {
                        cmd.Parameters.AddWithValue("@CompanyId", companyId);
                        using (var reader = await cmd.ExecuteReaderAsync())
                        {
                            while (await reader.ReadAsync())
                            {
                                worksheet.Cell(row, 1).Value = reader.GetInt32(0);
                                worksheet.Cell(row, 2).Value = reader.GetString(1);
                                worksheet.Cell(row, 3).Value = reader.GetString(2);
                                worksheet.Cell(row, 4).Value = reader.GetDecimal(3);
                                worksheet.Cell(row, 5).Value = reader.GetDecimal(4);
                                worksheet.Cell(row, 6).Value = reader.GetDecimal(5);
                                worksheet.Cell(row, 7).Value = reader.GetDecimal(6);
                                row++;
                            }
                        }
                    }
                }

                worksheet.Columns().AdjustToContents();

                using (var stream = new MemoryStream())
                {
                    workbook.SaveAs(stream);
                    var content = stream.ToArray();
                    return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "AvailableItems_MRP2_Template.xlsx");
                }
            }
        }


    }
}

