using Microsoft.AspNetCore.Http;
using System.IO;
using System.Data;
using ExcelDataReader;
using System.Threading.Tasks;
using System.Text;
using System.Linq;
using System;
using System.Collections.Generic;
using BigBakeryERP.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Npgsql;
using NpgsqlTypes;
using Microsoft.Extensions.Logging;
using BigBakeryERP.Services; // Added namespace
using Microsoft.AspNetCore.Authorization; // Added namespace

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class IngridientsMasterModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<IngridientsMasterModel> _logger;
        private readonly IPermissionService _permissionService; // Injected service

        public IngridientsMasterModel(IConfiguration configuration, ILogger<IngridientsMasterModel> logger, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _permissionService = permissionService;
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }

        public List<IngredientMaster> IngredientList { get; set; } = new();
        public List<RackFormModel> RackList { get; set; } = new();
        public List<Uom> UomList { get; set; } = new();
        public List<PrimaryUom> PrimaryUomList { get; set; } = new();
        public List<IngredientCategory> CategoryList { get; set; } = new();

        [BindProperty]
        public IngredientMaster Form { get; set; } = new();

        [BindProperty]
        public IFormFile ExcelUploadFile { get; set; }

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
                return companyId;
            return Guid.Empty;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            // 1. Check Role-Based Access (View Permission)
            if (!await _permissionService.CanViewAsync(User, "/Ingridients_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            try {
                using var conn = new Npgsql.NpgsqlConnection(_conn);
                conn.Open();
                using var cmd = new Npgsql.NpgsqlCommand("ALTER TABLE tblingridents ADD COLUMN IF NOT EXISTS \"StoreMinQty\" double precision NOT NULL DEFAULT 0; ALTER TABLE tblingridents ADD COLUMN IF NOT EXISTS \"StoreBufferQty\" double precision NOT NULL DEFAULT 0;", conn);
                cmd.ExecuteNonQuery();
            } catch {}


            if (User.IsInRole("User"))
            {
                return RedirectToPage("/Billing_Sales");
            }

            Form = new IngredientMaster();
            LoadRacks();
            LoadUoms();
            LoadPrimaryUoms();
            LoadIngredientCategories();
            LoadIngredients();
            return Page();
        }

        public async Task<IActionResult> OnPostSaveAsync()
        {
            // Check Permissions
            if (Form.IngridID > 0)
            {
                if (!await _permissionService.CanEditAsync(User, "/Ingridients_Master"))
                {
                    TempData["Error"] = "You do not have permission to edit ingredients.";
                    return RedirectToPage("/Ingridients_Master");
                }
            }
            else
            {
                if (!await _permissionService.CanAddAsync(User, "/Ingridients_Master"))
                {
                    TempData["Error"] = "You do not have permission to add ingredients.";
                    return RedirectToPage("/Ingridients_Master");
                }
            }

            if (string.IsNullOrWhiteSpace(Form.IngredientName))
            {
                ModelState.AddModelError("Form.IngredientName", "Ingredient Name is required");
                LoadRacks();
                LoadUoms();
                LoadPrimaryUoms();
                LoadIngredientCategories();
                LoadIngredients();
                return Page();
            }

            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                if (Form.PrimaryUOMId > 0)
                {
                    using var lookupCmd = new NpgsqlCommand(@"SELECT ""UomName"" FROM tbluom WHERE ""UnitId"" = @id", con);
                    lookupCmd.Parameters.AddWithValue("id", Form.PrimaryUOMId);
                    var uomName = await lookupCmd.ExecuteScalarAsync();
                    if (uomName != null)
                    {
                        Form.Units = uomName.ToString();
                    }
                }

                if (Form.IngridID > 0)
                {
                    // UPDATE
                    string sql = @"UPDATE ""tblingridents"" SET
                        ""IngCatID"" = @p_ingcatid,
                        ""IngredientName"" = INITCAP(@p_ingredientname),
                        ""IngredientCode"" = INITCAP(@p_ingredientcode),
                        ""Units"" = INITCAP(@p_units),
                        ""HsnCode"" = @p_hsncode,
                        ""BufferQty"" = @p_bufferqty,
                        ""StoreMinQty"" = @p_storeminqty,
                        ""StoreBufferQty"" = @p_storebufferqty,
                        ""TaxValue"" = @p_taxvalue,
                        ""IsActive"" = @p_isactive,
                        ""SupplierId"" = @p_supplierid,
                        ""CostPerKg"" = (@p_costperkg::numeric)::money,
                        ""Quantity"" = @p_quantity,
                        ""IsAllow"" = @p_isallow,
                        ""TaxId"" = @p_taxid,
                        ""IsExpiry"" = @p_isexpiry,
                        ""LastPurRate"" = (@p_lastpurrate::numeric)::money,
                        ""PrimaryUOMId"" = @p_primaryuomid,
                        ""Qty"" = (@p_qty::numeric)::money,
                        ""DefaultPrimaryUOMId"" = @p_defaultprimaryuomid,
                        ""RackId"" = @p_rackid,
                        ""MaintainStock"" = @p_maintainstock,
                        ""SelfLifeDay"" = @p_selflifeday,
                        ""ModifiedOn"" = NOW()
                    WHERE ""IngridID"" = @p_ingridid AND ""CompanyId"" = @p_companyid";

                    using var cmd = new NpgsqlCommand(sql, con);
                    AddIngredientParameters(cmd, Form);
                    await cmd.ExecuteNonQueryAsync();
                    TempData["Success"] = "Ingredient updated successfully!";
                }
                else
                {
                    // INSERT
                    string sql = @"INSERT INTO ""tblingridents""
                    (
                        ""IngCatID"", ""IngredientName"", ""IngredientCode"", ""Units"", ""HsnCode"",
                        ""BufferQty"", ""StoreMinQty"", ""StoreBufferQty"", ""TaxValue"", ""IsActive"", ""CompanyId"", ""SupplierId"",
                        ""CostPerKg"", ""Quantity"", ""IsAllow"", ""TaxId"", ""IsExpiry"",
                        ""LastPurRate"", ""PrimaryUOMId"", ""Qty"", ""DefaultPrimaryUOMId"",
                        ""RackId"", ""MaintainStock"", ""SelfLifeDay"", ""CreatedOn""
                    )
                    VALUES
                    (
                        @p_ingcatid, INITCAP(@p_ingredientname), INITCAP(@p_ingredientcode), INITCAP(@p_units),
                        @p_hsncode, @p_bufferqty, @p_storeminqty, @p_storebufferqty, @p_taxvalue, @p_isactive, @p_companyid, @p_supplierid,
                        (@p_costperkg::numeric)::money, @p_quantity, @p_isallow, @p_taxid, @p_isexpiry,
                        (@p_lastpurrate::numeric)::money, @p_primaryuomid, (@p_qty::numeric)::money, @p_defaultprimaryuomid,
                        @p_rackid, @p_maintainstock, @p_selflifeday, NOW()
                    )";

                    using var cmd = new NpgsqlCommand(sql, con);
                    AddIngredientParameters(cmd, Form);
                    await cmd.ExecuteNonQueryAsync();
                    TempData["Success"] = "Ingredient saved successfully!";
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving ingredient");
                TempData["Error"] = "Error saving ingredient: " + ex.Message;
            }

            return RedirectToPage();
        }

        private void AddIngredientParameters(NpgsqlCommand cmd, IngredientMaster data)
        {
            cmd.Parameters.AddWithValue("@p_ingridid", data.IngridID);
            cmd.Parameters.AddWithValue("@p_ingcatid", data.IngCatID);
            cmd.Parameters.AddWithValue("@p_ingredientname", (object?)data.IngredientName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@p_ingredientcode", (object?)data.IngredientCode ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@p_units", (object?)data.Units ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@p_hsncode", (object?)data.HsnCode ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@p_bufferqty", data.BufferQty);
            cmd.Parameters.AddWithValue("@p_storeminqty", data.StoreMinQty);
            cmd.Parameters.AddWithValue("@p_storebufferqty", data.StoreBufferQty);
            cmd.Parameters.AddWithValue("@p_taxvalue", data.TaxValue);
            cmd.Parameters.AddWithValue("@p_isactive", (object?)data.IsActive ?? "Y");
            cmd.Parameters.AddWithValue("@p_companyid", GetCompanyId());
            cmd.Parameters.AddWithValue("@p_supplierid", data.SupplierId);
            cmd.Parameters.AddWithValue("@p_costperkg", data.CostPerKg);
            cmd.Parameters.AddWithValue("@p_quantity", data.Quantity);
            cmd.Parameters.AddWithValue("@p_isallow", (object?)data.IsAllow ?? "Y");
            cmd.Parameters.AddWithValue("@p_taxid", data.TaxId);
            cmd.Parameters.AddWithValue("@p_isexpiry", (object?)data.IsExpiry ?? "N");
            cmd.Parameters.AddWithValue("@p_lastpurrate", data.LastPurRate);
            cmd.Parameters.AddWithValue("@p_primaryuomid", data.PrimaryUOMId);
            cmd.Parameters.AddWithValue("@p_qty", data.Qty);
            cmd.Parameters.AddWithValue("@p_defaultprimaryuomid", data.DefaultPrimaryUOMId);
            cmd.Parameters.AddWithValue("@p_rackid", data.LocationId);
            cmd.Parameters.AddWithValue("@p_maintainstock", (object?)data.MaintainStock ?? "Y");
            cmd.Parameters.AddWithValue("@p_selflifeday", data.SelfLifeDay);
        }

        public async Task<IActionResult> OnPostDeleteAsync(int id)
        {
            // Check Delete Permission
            if (!await _permissionService.CanDeleteAsync(User, "/Ingridients_Master"))
            {
                TempData["Error"] = "You do not have permission to delete ingredients.";
                return RedirectToPage("/Ingridients_Master");
            }

            try
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                string sql = @"DELETE FROM ""tblingridents"" WHERE ""IngridID"" = @id AND ""CompanyId"" = @cid";
                using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@id", id);
                cmd.Parameters.AddWithValue("@cid", GetCompanyId());
                await cmd.ExecuteNonQueryAsync();
                TempData["Success"] = "Ingredient deleted successfully!";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting ingredient");
                TempData["Error"] = "Error deleting ingredient: " + ex.Message;
            }

            return RedirectToPage();
        }

        public async Task<IActionResult> OnGetEditAsync(int id)
        {
            // Check Edit Permission
            if (!await _permissionService.CanEditAsync(User, "/Ingridients_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            LoadRacks();
            LoadUoms();
            LoadPrimaryUoms();
            LoadIngredientCategories();
            LoadIngredients();
            Form = IngredientList.Find(x => x.IngridID == id) ?? new IngredientMaster();
            return Page();
        }

        private void LoadRacks()
        {
            RackList.Clear();
            using var con = new NpgsqlConnection(_conn);
            con.Open();
            string query = @"SELECT r.""RackId"", r.""RackName"", f.""FloorName"", r.""FloorId"", r.""CompanyId""
                             FROM tblrack r
                             LEFT JOIN tblfloor f ON r.""FloorId"" = f.""FloorId""
                             WHERE r.""CompanyId"" = @CompanyId
                             ORDER BY r.""RackId"" DESC";
            using var cmd = new NpgsqlCommand(query, con);
            cmd.Parameters.AddWithValue("@CompanyId", GetCompanyId());
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                RackList.Add(new RackFormModel
                {
                    RackId = reader.GetInt32(reader.GetOrdinal("RackId")),
                    RackName = reader.GetString(reader.GetOrdinal("RackName")),
                    FloorId = reader.GetInt32(reader.GetOrdinal("FloorId")),
                    CompanyId = reader.GetGuid(reader.GetOrdinal("CompanyId"))
                });
            }
        }

        private void LoadIngredients()
        {
            IngredientList.Clear();
            using var con = new NpgsqlConnection(_conn);
            con.Open();
            string query = @"SELECT 
                                i.""IngridID"", i.""IngCatID"", c.""IngreCategory"",
                                i.""IngredientCode"", i.""IngredientName"", i.""Units"",
                                i.""HsnCode"", i.""BufferQty"", i.""StoreMinQty"", i.""StoreBufferQty"", i.""TaxValue"", i.""IsActive"",
                                i.""SupplierId"", i.""CostPerKg""::numeric, i.""Quantity"", i.""IsAllow"",
                                i.""TaxId"", i.""IsExpiry"", i.""LastPurRate""::numeric, i.""PrimaryUOMId"",
                                i.""Qty""::numeric, i.""DefaultPrimaryUOMId"", i.""RackId"", i.""MaintainStock"", i.""SelfLifeDay""
                             FROM tblingridents i
                             LEFT JOIN tblingridentscategory c 
                                ON i.""IngCatID"" = c.""IngCatID""
                             WHERE i.""CompanyId"" = @CompanyId
                             ORDER BY i.""IngridID"" DESC;";
            using var cmd = new NpgsqlCommand(query, con);
            cmd.Parameters.AddWithValue("@CompanyId", NpgsqlTypes.NpgsqlDbType.Uuid, GetCompanyId());
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                IngredientList.Add(new IngredientMaster
                {
                    IngridID = reader.GetInt32(reader.GetOrdinal("IngridID")),
                    IngCatID = reader.IsDBNull(reader.GetOrdinal("IngCatID"))
                        ? 0 : reader.GetInt32(reader.GetOrdinal("IngCatID")),
                    IngreCategory = reader.IsDBNull(reader.GetOrdinal("IngreCategory"))
                        ? string.Empty : reader.GetString(reader.GetOrdinal("IngreCategory")),
                    IngredientCode = reader.IsDBNull(reader.GetOrdinal("IngredientCode"))
                        ? string.Empty : reader.GetString(reader.GetOrdinal("IngredientCode")),
                    IngredientName = reader.IsDBNull(reader.GetOrdinal("IngredientName"))
                        ? string.Empty : reader.GetString(reader.GetOrdinal("IngredientName")),
                    Units = reader.IsDBNull(reader.GetOrdinal("Units"))
                        ? string.Empty : reader.GetString(reader.GetOrdinal("Units")),
                    HsnCode = reader.IsDBNull(reader.GetOrdinal("HsnCode"))
                        ? string.Empty : reader.GetString(reader.GetOrdinal("HsnCode")),
                    BufferQty = reader.IsDBNull(reader.GetOrdinal("BufferQty"))
                        ? 0 : reader.GetDouble(reader.GetOrdinal("BufferQty")),
                    StoreMinQty = reader.IsDBNull(reader.GetOrdinal("StoreMinQty"))
                        ? 0 : reader.GetDouble(reader.GetOrdinal("StoreMinQty")),
                    StoreBufferQty = reader.IsDBNull(reader.GetOrdinal("StoreBufferQty"))
                        ? 0 : reader.GetDouble(reader.GetOrdinal("StoreBufferQty")),
                    TaxValue = reader.IsDBNull(reader.GetOrdinal("TaxValue"))
                        ? 0 : reader.GetDouble(reader.GetOrdinal("TaxValue")),
                    IsActive = reader.IsDBNull(reader.GetOrdinal("IsActive"))
                        ? "Y" : reader.GetString(reader.GetOrdinal("IsActive")),

                    SupplierId = reader.IsDBNull(reader.GetOrdinal("SupplierId")) ? 0 : reader.GetInt32(reader.GetOrdinal("SupplierId")),
                    CostPerKg = reader.IsDBNull(reader.GetOrdinal("CostPerKg")) ? 0 : Convert.ToDouble(reader.GetDecimal(reader.GetOrdinal("CostPerKg"))),
                    Quantity = reader.IsDBNull(reader.GetOrdinal("Quantity")) ? 0 : reader.GetDouble(reader.GetOrdinal("Quantity")),
                    IsAllow = reader.IsDBNull(reader.GetOrdinal("IsAllow")) ? "Y" : reader.GetString(reader.GetOrdinal("IsAllow")),
                    TaxId = reader.IsDBNull(reader.GetOrdinal("TaxId")) ? 0 : reader.GetInt32(reader.GetOrdinal("TaxId")),
                    IsExpiry = reader.IsDBNull(reader.GetOrdinal("IsExpiry")) ? "N" : reader.GetString(reader.GetOrdinal("IsExpiry")),
                    LastPurRate = reader.IsDBNull(reader.GetOrdinal("LastPurRate")) ? 0 : Convert.ToDouble(reader.GetDecimal(reader.GetOrdinal("LastPurRate"))),
                    PrimaryUOMId = reader.IsDBNull(reader.GetOrdinal("PrimaryUOMId")) ? 0 : reader.GetInt32(reader.GetOrdinal("PrimaryUOMId")),
                    Qty = reader.IsDBNull(reader.GetOrdinal("Qty")) ? 0 : Convert.ToDouble(reader.GetDecimal(reader.GetOrdinal("Qty"))),
                    DefaultPrimaryUOMId = reader.IsDBNull(reader.GetOrdinal("DefaultPrimaryUOMId")) ? 0 : reader.GetInt32(reader.GetOrdinal("DefaultPrimaryUOMId")),
                    LocationId = reader.IsDBNull(reader.GetOrdinal("RackId")) ? 0 : reader.GetInt32(reader.GetOrdinal("RackId")),
                    MaintainStock = reader.IsDBNull(reader.GetOrdinal("MaintainStock")) ? "Y" : reader.GetString(reader.GetOrdinal("MaintainStock")),
                    SelfLifeDay = reader.IsDBNull(reader.GetOrdinal("SelfLifeDay")) ? 0 : reader.GetInt32(reader.GetOrdinal("SelfLifeDay"))
                });
            }
        }

        private void LoadPrimaryUoms()
        {
            PrimaryUomList.Clear();
            Guid companyId = GetCompanyId();
            if (companyId == Guid.Empty)
                return;
            using var con = new NpgsqlConnection(_conn);
            con.Open();
            string query = @"SELECT ""PrimaryUOMId"", ""PrimaryName"" 
                             FROM tblprimaryuom 
                             WHERE ""CompanyId"" = @CompanyId
                             ORDER BY ""PrimaryName"";";
            using var cmd = new NpgsqlCommand(query, con);
            cmd.Parameters.AddWithValue("@CompanyId", NpgsqlTypes.NpgsqlDbType.Uuid, companyId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                PrimaryUomList.Add(new PrimaryUom
                {
                    PrimaryUomid = reader.GetInt32(reader.GetOrdinal("PrimaryUOMId")),
                    PrimaryName = reader.GetString(reader.GetOrdinal("PrimaryName"))
                });
            }
        }

        private void LoadIngredientCategories()
        {
            CategoryList.Clear();
            using var con = new NpgsqlConnection(_conn);
            con.Open();
            string query = @"SELECT ""IngCatID"", ""IngreCategory"", ""IsActive""
                             FROM ""tblingridentscategory""
                             WHERE ""IsActive"" = 'Yes' AND ""CompanyId"" = @CompanyId
                             ORDER BY ""IngreCategory"" ASC;";
            using var cmd = new NpgsqlCommand(query, con);
            cmd.Parameters.AddWithValue("@CompanyId", GetCompanyId());
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                CategoryList.Add(new IngredientCategory
                {
                    IngCatID = reader.GetInt32(reader.GetOrdinal("IngCatID")),
                    IngreCategory = reader.GetString(reader.GetOrdinal("IngreCategory")),
                    IsActive = reader.GetString(reader.GetOrdinal("IsActive"))
                });
            }
        }

        private void LoadUoms()
        {
            UomList.Clear();
            using var con = new NpgsqlConnection(_conn);
            con.Open();
            string query = @"SELECT ""UnitId"", ""UomName"", ""IsActive"" 
                             FROM tbluom 
                             WHERE ""CompanyId"" = @CompanyId 
                             ORDER BY ""UnitId"" DESC;";
            using var cmd = new NpgsqlCommand(query, con);
            cmd.Parameters.AddWithValue("@CompanyId", NpgsqlTypes.NpgsqlDbType.Uuid, GetCompanyId());
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                UomList.Add(new Uom
                {
                    UnitId = reader.GetInt32(0),
                    UomName = reader.GetString(1),
                    IsActive = reader.GetString(2)
                });
            }
        }



        private int SafeParseInt(string value)
        {
            if (string.IsNullOrEmpty(value) || value.ToUpper() == "NULL")
            {
                return 0;
            }
            if (int.TryParse(value, out int result))
            {
                return result;
            }
            throw new FormatException($"The value '{value}' is not a valid integer.");
        }

        private double SafeParseDouble(string value)
        {
            if (string.IsNullOrEmpty(value) || value.ToUpper() == "NULL")
            {
                return 0.0;
            }
            if (double.TryParse(value, out double result))
            {
                return result;
            }
            throw new FormatException($"The value '{value}' is not a valid number.");
        }

        public async Task<IActionResult> OnPostUploadExcelAsync()
        {
            _logger.LogInformation("OnPostUploadExcelAsync started.");

            if (ExcelUploadFile == null || ExcelUploadFile.Length == 0)
            {
                _logger.LogWarning("ExcelUploadFile is null or empty.");
                TempData["Error"] = "Please select a file to upload.";
                return RedirectToPage();
            }

            var ingredientsToInsert = new List<IngredientMaster>();
            var rowErrors = new List<string>();
            int rowIndex = 2; // Data starts at row 2

            try
            {
                using (var stream = ExcelUploadFile.OpenReadStream())
                {
                    using (var reader = ExcelReaderFactory.CreateReader(stream))
                    {
                        var result = reader.AsDataSet(new ExcelDataSetConfiguration()
                        {
                            ConfigureDataTable = (_) => new ExcelDataTableConfiguration() { UseHeaderRow = true }
                        });

                        var dataTable = result.Tables[0];
                        if (dataTable == null || dataTable.Rows.Count == 0)
                        {
                            _logger.LogWarning("Excel file dataTable is null or empty.");
                            TempData["Error"] = "The Excel file is empty or invalid.";
                            return RedirectToPage();
                        }

                        _logger.LogInformation("Excel file opened. Found {RowCount} rows.", dataTable.Rows.Count);

                        // Fetch existing dictionaries for lookups
                        var existingNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        var categoriesDict = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                        var primaryUomsDict = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                        var uomsDict = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                        var locationsDict = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                        var taxesDict = new Dictionary<double, int>();

                        using (var con = new NpgsqlConnection(_conn))
                        {
                            await con.OpenAsync();
                            using (var cmd = new NpgsqlCommand(@"SELECT ""IngredientName"" FROM ""tblingridents"" WHERE ""CompanyId"" = @CompanyId", con))
                            {
                                cmd.Parameters.AddWithValue("CompanyId", GetCompanyId());
                                using (var dbReader = await cmd.ExecuteReaderAsync())
                                    while (await dbReader.ReadAsync()) existingNames.Add(dbReader.GetString(0).Trim());
                            }
                            using (var cmd = new NpgsqlCommand(@"SELECT ""IngreCategory"", ""IngCatID"" FROM ""tblingridentscategory"" WHERE ""CompanyId"" = @CompanyId AND ""IsActive""='Yes'", con))
                            {
                                cmd.Parameters.AddWithValue("CompanyId", GetCompanyId());
                                using (var dbReader = await cmd.ExecuteReaderAsync())
                                    while (await dbReader.ReadAsync()) categoriesDict[dbReader.GetString(0).Trim()] = dbReader.GetInt32(1);
                            }
                            using (var cmd = new NpgsqlCommand(@"SELECT ""PrimaryName"", ""PrimaryUOMId"" FROM ""tblprimaryuom"" WHERE ""CompanyId"" = @CompanyId", con))
                            {
                                cmd.Parameters.AddWithValue("CompanyId", GetCompanyId());
                                using (var dbReader = await cmd.ExecuteReaderAsync())
                                    while (await dbReader.ReadAsync()) primaryUomsDict[dbReader.GetString(0).Trim()] = dbReader.GetInt32(1);
                            }
                            using (var cmd = new NpgsqlCommand(@"SELECT ""UomName"", ""UnitId"" FROM tbluom WHERE ""CompanyId"" = @CompanyId", con))
                            {
                                cmd.Parameters.AddWithValue("CompanyId", GetCompanyId());
                                using (var dbReader = await cmd.ExecuteReaderAsync())
                                    while (await dbReader.ReadAsync()) uomsDict[dbReader.GetString(0).Trim()] = dbReader.GetInt32(1);
                            }
                            using (var cmd = new NpgsqlCommand(@"SELECT ""RackName"", ""RackId"" FROM ""tblrack"" WHERE ""CompanyId"" = @CompanyId", con))
                            {
                                cmd.Parameters.AddWithValue("CompanyId", GetCompanyId());
                                using (var dbReader = await cmd.ExecuteReaderAsync())
                                    while (await dbReader.ReadAsync()) locationsDict[dbReader.GetString(0).Trim()] = dbReader.GetInt32(1);
                            }
                            using (var cmd = new NpgsqlCommand(@"SELECT tax, taxid FROM tbltax WHERE ""CompanyId"" = @CompanyId", con))
                            {
                                cmd.Parameters.AddWithValue("CompanyId", GetCompanyId());
                                using (var dbReader = await cmd.ExecuteReaderAsync())
                                {
                                    while (await dbReader.ReadAsync()) 
                                    {
                                        if (!dbReader.IsDBNull(0)) {
                                            string tstr = dbReader.GetString(0).Replace("%", "").Trim();
                                            if (double.TryParse(tstr, out double tval))
                                                taxesDict[tval] = dbReader.GetInt32(1);
                                        }
                                    }
                                }
                            }
                        }

                        int LookupId(string val, Dictionary<string, int> dict, string entityName) {
                            if (string.IsNullOrWhiteSpace(val)) return 0;
                            val = val.Trim();
                            if (dict.TryGetValue(val, out int id)) return id;
                            if (int.TryParse(val, out id) && dict.Values.Contains(id)) return id;
                            throw new Exception($"{entityName} '{val}' not found.");
                        }

                        int LookupTaxId(double val, Dictionary<double, int> dict) {
                            if (dict.TryGetValue(val, out int id)) return id;
                            if (dict.Values.Contains((int)val)) return (int)val;
                            return 0;
                        }

                        foreach (DataRow row in dataTable.Rows)
                        {
                            try
                            {
                                // Helper function to get value from multiple possible header names
                                string GetVal(params string[] columnNames) {
                                    foreach (var name in columnNames) {
                                        if (dataTable.Columns.Contains(name)) 
                                            return row[name]?.ToString()?.Trim() ?? "";
                                    }
                                    return "";
                                }

                                string ingredientName = GetVal("Ingredients", "IngredientName", "Ingredient Name");
                                
                                if (string.IsNullOrWhiteSpace(ingredientName)) {
                                    rowErrors.Add($"Row {rowIndex}: Ingredient Name is empty.");
                                    rowIndex++;
                                    continue;
                                }

                                if (existingNames.Contains(ingredientName)) {
                                    rowErrors.Add($"Row {rowIndex}: Ingredient '{ingredientName}' already exists.");
                                    rowIndex++;
                                    continue;
                                }

                                string unitsStr = GetVal("Units", "UOM", "Unit");

                                var ingredient = new IngredientMaster
                                {
                                    IngredientName = ingredientName,
                                    IngredientCode = GetVal("Ingredient", "IngredientCode", "Ingredient Code"),
                                    SupplierId = SafeParseInt(GetVal("SupplierNo", "SupplierId", "UserID", "SupplierNo.")),
                                    CostPerKg = SafeParseDouble(GetVal("Costperkg", "CostPerKg", "Cost Per Kg")),
                                    Quantity = SafeParseDouble(GetVal("Quantity")),
                                    Units = unitsStr,
                                    IngCatID = LookupId(GetVal("Ingredient Category", "IngCatID", "IngredientCategoryId", "Category"), categoriesDict, "Ingredient Category"),
                                    IsActive = GetVal("IsActive", "Active") == "No" ? "N" : "Y",
                                    IsAllow = GetVal("IsAllow", "Allow") == "No" ? "N" : "Y",
                                    TaxValue = SafeParseDouble(GetVal("TaxValue", "Tax Value")),
                                    TaxId = LookupTaxId(SafeParseDouble(GetVal("TaxValue", "Tax Value")), taxesDict),
                                    HsnCode = GetVal("HsnCode", "HSN", "Hsn_Code"),
                                    BufferQty = SafeParseDouble(GetVal("Bufferqty", "BufferQty", "Buffer Qty")),
                                    IsExpiry = GetVal("Isexpiry", "IsExpiry") == "Yes" ? "Y" : "N",
                                    LastPurRate = SafeParseDouble(GetVal("LastPurRat", "LastPurRate", "Last Purchase Rate")),
                                    PrimaryUOMId = LookupId(unitsStr, uomsDict, "Units"),
                                    Qty = SafeParseDouble(GetVal("Qty")),
                                    DefaultPrimaryUOMId = LookupId(GetVal("Primary UOM", "PrimaryUO", "PrimaryUOMId"), primaryUomsDict, "Primary UOM"),
                                    LocationId = LookupId(GetVal("Location", "Locationid", "LocationId", "RackId"), locationsDict, "Location"),
                                    MaintainStock = GetVal("MaintainSt", "MaintainStock") == "No" ? "N" : "Y",
                                    SelfLifeDay = SafeParseInt(GetVal("selllifeday", "SelfLifeDay", "Shelf Life")),
                                    CompanyId = GetCompanyId()
                                };

                                ingredientsToInsert.Add(ingredient);
                                existingNames.Add(ingredientName); // Avoid duplicates within the same file
                                rowIndex++;
                            }
                            catch (Exception ex)
                            {
                                _logger.LogError(ex, "Failed to parse Excel row {RowIndex}. Error: {ErrorMessage}", rowIndex, ex.Message);
                                rowErrors.Add($"Row {rowIndex}: {ex.Message}");
                                rowIndex++;
                            }
                        }
                    }
                }

                _logger.LogInformation("Successfully parsed {InsertCount} rows from Excel.", ingredientsToInsert.Count);

                if (rowErrors.Any())
                {
                    _logger.LogWarning("File processed with some issues. {ErrorCount} errors found.", rowErrors.Count);
                    TempData["Error"] = "File processed with some issues. <br/>" + string.Join("<br/>", rowErrors);
                    if (!ingredientsToInsert.Any()) return RedirectToPage();
                }

                if (!ingredientsToInsert.Any())
                {
                    _logger.LogWarning("No new ingredients to import after parsing and duplicate checks.");
                    if (TempData["Error"] == null) TempData["Error"] = "No new ingredients to import.";
                    return RedirectToPage();
                }

                int successCount = 0;
                using (var con = new NpgsqlConnection(_conn))
                {
                    await con.OpenAsync();
                    using (var trans = con.BeginTransaction())
                    {
                        try
                        {
                            foreach (var ingredient in ingredientsToInsert)
                            {
                                using (var cmd = new NpgsqlCommand(@"
                                    INSERT INTO ""tblingridents"" (
                                        ""IngCatID"", ""IngredientName"", ""IngredientCode"", ""Units"", ""HsnCode"",
                                        ""BufferQty"", ""StoreMinQty"", ""StoreBufferQty"", ""TaxValue"", ""IsActive"", ""CompanyId"", ""SupplierId"",
                                        ""CostPerKg"", ""Quantity"", ""IsAllow"", ""TaxId"", ""IsExpiry"",
                                        ""LastPurRate"", ""PrimaryUOMId"", ""Qty"", ""DefaultPrimaryUOMId"",
                                        ""RackId"", ""MaintainStock"", ""SelfLifeDay"", ""CreatedOn""
                                    ) VALUES (
                                        @p_ingcatid, INITCAP(@p_ingredientname), INITCAP(@p_ingredientcode), INITCAP(@p_units), @p_hsncode,
                                        @p_bufferqty, @p_storeminqty, @p_storebufferqty, @p_taxvalue, @p_isactive, @p_companyid, @p_supplierid,
                                        (@p_costperkg::numeric)::money, @p_quantity, @p_isallow, @p_taxid, @p_isexpiry,
                                        (@p_lastpurrate::numeric)::money, @p_primaryuomid, (@p_qty::numeric)::money, @p_defaultprimaryuomid,
                                        @p_rackid, @p_maintainstock, @p_selflifeday, NOW()
                                    )", con, trans))
                                {
                                    AddIngredientParameters(cmd, ingredient);
                                    await cmd.ExecuteNonQueryAsync();
                                    successCount++;
                                }
                            }
                            await trans.CommitAsync();
                        }
                        catch (Exception dbEx)
                        {
                            _logger.LogError(dbEx, "Database error during bulk insert. Transaction rolled back.");
                            await trans.RollbackAsync();
                            TempData["Error"] = $"Database error: {dbEx.Message}. No ingredients were imported.";
                            return RedirectToPage();
                        }
                    }
                }

                _logger.LogInformation("Successfully imported {SuccessCount} new ingredients.", successCount);
                TempData["Success"] = $"{successCount} new ingredients imported successfully!";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "An unexpected error occurred in OnPostUploadExcelAsync.");
                TempData["Error"] = $"An error occurred: {ex.Message}";
            }

            return RedirectToPage();
        }

        public IActionResult OnGetDownloadTemplate()
        {
            using var workbook = new ClosedXML.Excel.XLWorkbook();
            var worksheet = workbook.Worksheets.Add("Ingredients");

            var headers = new[] {
                "Ingredient Name", "Ingredient Code", "CostPerKg", "Quantity",
                "Units", "Ingredient Category", "IsActive", "IsAllow",
                "TaxValue", "HsnCode", "BufferQty", "IsExpiry", "LastPurRate",
                "Primary UOM", "Qty", "Location", "MaintainStock",
                "Shelf Life"
            };

            for (int i = 0; i < headers.Length; i++)
            {
                worksheet.Cell(1, i + 1).Value = headers[i];
                worksheet.Cell(1, i + 1).Style.Font.Bold = true;
                worksheet.Cell(1, i + 1).Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.LightGray;
            }

            // Optional: Add a sample row to guide users
            worksheet.Cell(2, 1).Value = "Sample Ingredient";
            worksheet.Cell(2, 2).Value = "ING001";
            worksheet.Cell(2, 3).Value = 100.00; // CostPerKg
            worksheet.Cell(2, 4).Value = 10; // Quantity
            worksheet.Cell(2, 5).Value = "KG"; // Units
            worksheet.Cell(2, 6).Value = "Sample Category"; // Ingredient Category
            worksheet.Cell(2, 7).Value = "Yes"; // IsActive
            worksheet.Cell(2, 8).Value = "Yes"; // IsAllow
            worksheet.Cell(2, 9).Value = 5.0; // TaxValue
            worksheet.Cell(2, 10).Value = "123456"; // HsnCode
            worksheet.Cell(2, 11).Value = 5; // BufferQty
            worksheet.Cell(2, 12).Value = "No"; // IsExpiry
            worksheet.Cell(2, 13).Value = 90.00; // LastPurRate
            worksheet.Cell(2, 14).Value = "KG"; // Primary UOM
            worksheet.Cell(2, 15).Value = 10; // Qty
            worksheet.Cell(2, 16).Value = "Rack A"; // Location
            worksheet.Cell(2, 17).Value = "Yes"; // MaintainStock
            worksheet.Cell(2, 18).Value = 30; // Shelf Life

            worksheet.Columns().AdjustToContents();

            using var stream = new MemoryStream();
            workbook.SaveAs(stream);
            var content = stream.ToArray();

            return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "Ingredients_Sample.xlsx");
        }

    }
}