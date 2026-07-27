using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BigBakeryERP.Models;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class StoreMasterModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<StoreMasterModel> _logger;
        private readonly IPermissionService _permissionService;

        [BindProperty]
        public Store Store { get; set; } = new Store();

        public List<Store> StoreList { get; set; } = new List<Store>();

        public bool CanAdd { get; set; }
        public bool CanEdit { get; set; }
        public bool CanDelete { get; set; }

        public StoreMasterModel(
            IConfiguration configuration,
            ILogger<StoreMasterModel> logger,
            IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _permissionService = permissionService;
        }

        public async Task<IActionResult> OnGetAsync(Guid? id)
        {
            // Check VIEW permission
            if (!await _permissionService.CanViewAsync(User, "/Store_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            // Get permissions
            CanAdd = await _permissionService.CanAddAsync(User, "/Store_Master");
            CanEdit = await _permissionService.CanEditAsync(User, "/Store_Master");
            CanDelete = await _permissionService.CanDeleteAsync(User, "/Store_Master");

            // Load store list
            await LoadStores();

            // If id is provided, load store for editing
            if (id.HasValue && id.Value != Guid.Empty)
            {
                await LoadStore(id.Value);
            }

            return Page();
        }

        public async Task<IActionResult> OnPostSaveAsync()
        {
            // Check permission
            bool isEdit = Store.StoreId != Guid.Empty;
            if (isEdit && !await _permissionService.CanEditAsync(User, "/Store_Master"))
            {
                return Forbid();
            }
            if (!isEdit && !await _permissionService.CanAddAsync(User, "/Store_Master"))
            {
                return Forbid();
            }

            if (!ModelState.IsValid)
            {
                await LoadStores();
                return Page();
            }

            try
            {
                var companyId = GetCompanyId();
                if (companyId == Guid.Empty)
                {
                    ModelState.AddModelError(string.Empty, "Company ID not found.");
                    await LoadStores();
                    return Page();
                }

                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                if (Store.StoreId == Guid.Empty)
                {
                    // INSERT
                    string insertQuery = @"
                        INSERT INTO tblstore (companyid, storename, city, state)
                        VALUES (@CompanyId, @StoreName, @City, @State)";

                    using var cmd = new NpgsqlCommand(insertQuery, con);
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    cmd.Parameters.AddWithValue("@StoreName", Store.StoreName);
                    cmd.Parameters.AddWithValue("@City", Store.City);
                    cmd.Parameters.AddWithValue("@State", Store.State);

                    await cmd.ExecuteNonQueryAsync();
                    TempData["SuccessMessage"] = "Store created successfully!";
                }
                else
                {
                    // UPDATE
                    string updateQuery = @"
                        UPDATE tblstore 
                        SET storename = @StoreName,
                            city = @City,
                            state = @State
                        WHERE storeid = @StoreId AND companyid = @CompanyId";

                    using var cmd = new NpgsqlCommand(updateQuery, con);
                    cmd.Parameters.AddWithValue("@StoreId", Store.StoreId);
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    cmd.Parameters.AddWithValue("@StoreName", Store.StoreName);
                    cmd.Parameters.AddWithValue("@City", Store.City);
                    cmd.Parameters.AddWithValue("@State", Store.State);

                    await cmd.ExecuteNonQueryAsync();
                    TempData["SuccessMessage"] = "Store updated successfully!";
                }

                return RedirectToPage("/Store_Master");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving store");
                ModelState.AddModelError(string.Empty, "An error occurred while saving the store.");
                await LoadStores();
                return Page();
            }
        }

        public async Task<IActionResult> OnPostDeleteAsync(Guid id)
        {
            // Check DELETE permission
            if (!await _permissionService.CanDeleteAsync(User, "/Store_Master"))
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

                string deleteQuery = "DELETE FROM tblstore WHERE storeid = @StoreId AND companyid = @CompanyId";

                using var cmd = new NpgsqlCommand(deleteQuery, con);
                cmd.Parameters.AddWithValue("@StoreId", id);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                await cmd.ExecuteNonQueryAsync();
                TempData["SuccessMessage"] = "Store deleted successfully!";

                return RedirectToPage("/Store_Master");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting store");
                TempData["ErrorMessage"] = "An error occurred while deleting the store.";
                return RedirectToPage("/Store_Master");
            }
        }

        private async Task LoadStores()
        {
            StoreList = new List<Store>();

            try
            {
                var companyId = GetCompanyId();
                if (companyId == Guid.Empty) return;

                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string query = @"
                    SELECT storeid, companyid, storename, city, state
                    FROM tblstore
                    WHERE companyid = @CompanyId
                    ORDER BY storename";

                using var cmd = new NpgsqlCommand(query, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    StoreList.Add(new Store
                    {
                        StoreId = reader.GetGuid(0),
                        CompanyId = reader.GetGuid(1),
                        StoreName = reader.GetString(2),
                        City = reader.GetString(3),
                        State = reader.GetString(4)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading stores");
            }
        }

        private async Task LoadStore(Guid storeId)
        {
            try
            {
                var companyId = GetCompanyId();
                if (companyId == Guid.Empty) return;

                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string query = @"
                    SELECT storeid, companyid, storename, city, state
                    FROM tblstore
                    WHERE storeid = @StoreId AND companyid = @CompanyId";

                using var cmd = new NpgsqlCommand(query, con);
                cmd.Parameters.AddWithValue("@StoreId", storeId);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                using var reader = await cmd.ExecuteReaderAsync();
                if (await reader.ReadAsync())
                {
                    Store = new Store
                    {
                        StoreId = reader.GetGuid(0),
                        CompanyId = reader.GetGuid(1),
                        StoreName = reader.GetString(2),
                        City = reader.GetString(3),
                        State = reader.GetString(4)
                    };
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading store");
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
