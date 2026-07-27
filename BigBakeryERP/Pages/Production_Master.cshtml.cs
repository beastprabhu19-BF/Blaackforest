using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BigBakeryERP.Models;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class ProductionMasterModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<ProductionMasterModel> _logger;
        private readonly IPermissionService _permissionService;

        [BindProperty]
        public Production Production { get; set; } = new Production();

        public List<Production> ProductionList { get; set; } = new List<Production>();
        public List<SelectListItem> StoreList { get; set; } = new List<SelectListItem>();

        public bool CanAdd { get; set; }
        public bool CanEdit { get; set; }
        public bool CanDelete { get; set; }

        public ProductionMasterModel(
            IConfiguration configuration,
            ILogger<ProductionMasterModel> logger,
            IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _permissionService = permissionService;
        }

        public async Task<IActionResult> OnGetAsync(Guid? id)
        {
            if (!await _permissionService.CanViewAsync(User, "/Production_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/Production_Master");
            CanEdit = await _permissionService.CanEditAsync(User, "/Production_Master");
            CanDelete = await _permissionService.CanDeleteAsync(User, "/Production_Master");

            await LoadStores();
            await LoadProductions();

            if (id.HasValue && id.Value != Guid.Empty)
            {
                await LoadProduction(id.Value);
            }

            return Page();
        }

        public async Task<IActionResult> OnPostSaveAsync()
        {
            bool isEdit = Production.ProductionId != Guid.Empty;
            if (isEdit && !await _permissionService.CanEditAsync(User, "/Production_Master"))
            {
                return Forbid();
            }
            if (!isEdit && !await _permissionService.CanAddAsync(User, "/Production_Master"))
            {
                return Forbid();
            }

            if (!ModelState.IsValid)
            {
                await LoadStores();
                await LoadProductions();
                return Page();
            }

            try
            {
                var companyId = GetCompanyId();
                if (companyId == Guid.Empty)
                {
                    ModelState.AddModelError(string.Empty, "Company ID not found.");
                    await LoadStores();
                    await LoadProductions();
                    return Page();
                }

                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                if (Production.ProductionId == Guid.Empty)
                {
                    string insertQuery = @"
                        INSERT INTO tblproduction (productionname, storeid, companyid, city, state)
                        VALUES (@ProductionName, @StoreId, @CompanyId, @City, @State)";

                    using var cmd = new NpgsqlCommand(insertQuery, con);
                    cmd.Parameters.AddWithValue("@ProductionName", Production.ProductionName);
                    cmd.Parameters.AddWithValue("@StoreId", Production.StoreId);
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    cmd.Parameters.AddWithValue("@City", Production.City);
                    cmd.Parameters.AddWithValue("@State", Production.State);

                    await cmd.ExecuteNonQueryAsync();
                    TempData["SuccessMessage"] = "Production created successfully!";
                }
                else
                {
                    string updateQuery = @"
                        UPDATE tblproduction 
                        SET productionname = @ProductionName,
                            storeid = @StoreId,
                            city = @City,
                            state = @State
                        WHERE productionid = @ProductionId AND companyid = @CompanyId";

                    using var cmd = new NpgsqlCommand(updateQuery, con);
                    cmd.Parameters.AddWithValue("@ProductionId", Production.ProductionId);
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    cmd.Parameters.AddWithValue("@ProductionName", Production.ProductionName);
                    cmd.Parameters.AddWithValue("@StoreId", Production.StoreId);
                    cmd.Parameters.AddWithValue("@City", Production.City);
                    cmd.Parameters.AddWithValue("@State", Production.State);

                    await cmd.ExecuteNonQueryAsync();
                    TempData["SuccessMessage"] = "Production updated successfully!";
                }

                return RedirectToPage("/Production_Master");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving production");
                ModelState.AddModelError(string.Empty, "An error occurred while saving the production.");
                await LoadStores();
                await LoadProductions();
                return Page();
            }
        }

        public async Task<IActionResult> OnPostDeleteAsync(Guid id)
        {
            if (!await _permissionService.CanDeleteAsync(User, "/Production_Master"))
            {
                return Forbid();
            }

            try
            {
                var companyId = GetCompanyId();
                if (companyId == Guid.Empty)
                {
                    return BadRequest("Company ID not found.");
                }

                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string deleteQuery = "DELETE FROM tblproduction WHERE productionid = @ProductionId AND companyid = @CompanyId";

                using var cmd = new NpgsqlCommand(deleteQuery, con);
                cmd.Parameters.AddWithValue("@ProductionId", id);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                await cmd.ExecuteNonQueryAsync();
                TempData["SuccessMessage"] = "Production deleted successfully!";

                return RedirectToPage("/Production_Master");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting production");
                TempData["ErrorMessage"] = "An error occurred while deleting the production.";
                return RedirectToPage("/Production_Master");
            }
        }

        private async Task LoadStores()
        {
            StoreList = new List<SelectListItem>();

            try
            {
                var companyId = GetCompanyId();
                if (companyId == Guid.Empty) return;

                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string query = "SELECT storeid, storename FROM tblstore WHERE companyid = @CompanyId ORDER BY storename";

                using var cmd = new NpgsqlCommand(query, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    StoreList.Add(new SelectListItem
                    {
                        Value = reader.GetGuid(0).ToString(),
                        Text = reader.GetString(1)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading stores");
            }
        }

        private async Task LoadProductions()
        {
            ProductionList = new List<Production>();

            try
            {
                var companyId = GetCompanyId();
                if (companyId == Guid.Empty) return;

                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string query = @"
                    SELECT p.productionid, p.productionname, p.storeid, p.companyid, p.city, p.state, s.storename
                    FROM tblproduction p
                    LEFT JOIN tblstore s ON p.storeid = s.storeid
                    WHERE p.companyid = @CompanyId
                    ORDER BY p.productionname";

                using var cmd = new NpgsqlCommand(query, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    ProductionList.Add(new Production
                    {
                        ProductionId = reader.GetGuid(0),
                        ProductionName = reader.GetString(1),
                        StoreId = reader.GetGuid(2),
                        CompanyId = reader.GetGuid(3),
                        City = reader.GetString(4),
                        State = reader.GetString(5),
                        StoreName = reader.IsDBNull(6) ? null : reader.GetString(6)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading productions");
            }
        }

        private async Task LoadProduction(Guid productionId)
        {
            try
            {
                var companyId = GetCompanyId();
                if (companyId == Guid.Empty) return;

                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string query = @"
                    SELECT productionid, productionname, storeid, companyid, city, state
                    FROM tblproduction
                    WHERE productionid = @ProductionId AND companyid = @CompanyId";

                using var cmd = new NpgsqlCommand(query, con);
                cmd.Parameters.AddWithValue("@ProductionId", productionId);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                using var reader = await cmd.ExecuteReaderAsync();
                if (await reader.ReadAsync())
                {
                    Production = new Production
                    {
                        ProductionId = reader.GetGuid(0),
                        ProductionName = reader.GetString(1),
                        StoreId = reader.GetGuid(2),
                        CompanyId = reader.GetGuid(3),
                        City = reader.GetString(4),
                        State = reader.GetString(5)
                    };
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading production");
            }
        }

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId")?.Value;
            if (Guid.TryParse(companyIdClaim, out Guid companyId))
            {
                return companyId;
            }
            return Guid.Empty;
        }
    }
}
