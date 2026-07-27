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
    public class IcingMasterModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<IcingMasterModel> _logger;
        private readonly IPermissionService _permissionService;

        [BindProperty]
        public Icing Icing { get; set; } = new Icing();

        public List<Icing> IcingList { get; set; } = new List<Icing>();
        public List<SelectListItem> StoreList { get; set; } = new List<SelectListItem>();

        public bool CanAdd { get; set; }
        public bool CanEdit { get; set; }
        public bool CanDelete { get; set; }

        public IcingMasterModel(
            IConfiguration configuration,
            ILogger<IcingMasterModel> logger,
            IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _permissionService = permissionService;
        }

        public async Task<IActionResult> OnGetAsync(Guid? id)
        {
            if (!await _permissionService.CanViewAsync(User, "/Icing_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/Icing_Master");
            CanEdit = await _permissionService.CanEditAsync(User, "/Icing_Master");
            CanDelete = await _permissionService.CanDeleteAsync(User, "/Icing_Master");

            await LoadStores();
            await LoadIcings();

            if (id.HasValue && id.Value != Guid.Empty)
            {
                await LoadIcing(id.Value);
            }

            return Page();
        }

        public async Task<IActionResult> OnPostSaveAsync()
        {
            bool isEdit = Icing.IcingId != Guid.Empty;
            if (isEdit && !await _permissionService.CanEditAsync(User, "/Icing_Master"))
            {
                return Forbid();
            }
            if (!isEdit && !await _permissionService.CanAddAsync(User, "/Icing_Master"))
            {
                return Forbid();
            }

            if (!ModelState.IsValid)
            {
                await LoadStores();
                await LoadIcings();
                return Page();
            }

            try
            {
                var companyId = GetCompanyId();
                if (companyId == Guid.Empty)
                {
                    ModelState.AddModelError(string.Empty, "Company ID not found.");
                    await LoadStores();
                    await LoadIcings();
                    return Page();
                }

                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                if (Icing.IcingId == Guid.Empty)
                {
                    string insertQuery = @"
                        INSERT INTO tblicing (icingname, storeid, companyid, city, state)
                        VALUES (@IcingName, @StoreId, @CompanyId, @City, @State)";

                    using var cmd = new NpgsqlCommand(insertQuery, con);
                    cmd.Parameters.AddWithValue("@IcingName", Icing.IcingName);
                    cmd.Parameters.AddWithValue("@StoreId", Icing.StoreId);
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    cmd.Parameters.AddWithValue("@City", Icing.City);
                    cmd.Parameters.AddWithValue("@State", Icing.State);

                    await cmd.ExecuteNonQueryAsync();
                    TempData["SuccessMessage"] = "Icing Unit created successfully!";
                }
                else
                {
                    string updateQuery = @"
                        UPDATE tblicing 
                        SET icingname = @IcingName,
                            storeid = @StoreId,
                            city = @City,
                            state = @State
                        WHERE icingid = @IcingId AND companyid = @CompanyId";

                    using var cmd = new NpgsqlCommand(updateQuery, con);
                    cmd.Parameters.AddWithValue("@IcingId", Icing.IcingId);
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    cmd.Parameters.AddWithValue("@IcingName", Icing.IcingName);
                    cmd.Parameters.AddWithValue("@StoreId", Icing.StoreId);
                    cmd.Parameters.AddWithValue("@City", Icing.City);
                    cmd.Parameters.AddWithValue("@State", Icing.State);

                    await cmd.ExecuteNonQueryAsync();
                    TempData["SuccessMessage"] = "Icing Unit updated successfully!";
                }

                return RedirectToPage("/Icing_Master");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving icing unit");
                ModelState.AddModelError(string.Empty, "An error occurred while saving the icing unit.");
                await LoadStores();
                await LoadIcings();
                return Page();
            }
        }

        public async Task<IActionResult> OnPostDeleteAsync(Guid id)
        {
            if (!await _permissionService.CanDeleteAsync(User, "/Icing_Master"))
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

                string deleteQuery = "DELETE FROM tblicing WHERE icingid = @IcingId AND companyid = @CompanyId";

                using var cmd = new NpgsqlCommand(deleteQuery, con);
                cmd.Parameters.AddWithValue("@IcingId", id);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                await cmd.ExecuteNonQueryAsync();
                TempData["SuccessMessage"] = "Icing Unit deleted successfully!";

                return RedirectToPage("/Icing_Master");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting icing unit");
                TempData["ErrorMessage"] = "An error occurred while deleting the icing unit.";
                return RedirectToPage("/Icing_Master");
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

        private async Task LoadIcings()
        {
            IcingList = new List<Icing>();

            try
            {
                var companyId = GetCompanyId();
                if (companyId == Guid.Empty) return;

                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string query = @"
                    SELECT p.icingid, p.icingname, p.storeid, p.companyid, p.city, p.state, s.storename
                    FROM tblicing p
                    LEFT JOIN tblstore s ON p.storeid = s.storeid
                    WHERE p.companyid = @CompanyId
                    ORDER BY p.icingname";

                using var cmd = new NpgsqlCommand(query, con);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    IcingList.Add(new Icing
                    {
                        IcingId = reader.GetGuid(0),
                        IcingName = reader.GetString(1),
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
                _logger.LogError(ex, "Error loading icing units");
            }
        }

        private async Task LoadIcing(Guid icingId)
        {
            try
            {
                var companyId = GetCompanyId();
                if (companyId == Guid.Empty) return;

                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                string query = @"
                    SELECT icingid, icingname, storeid, companyid, city, state
                    FROM tblicing
                    WHERE icingid = @IcingId AND companyid = @CompanyId";

                using var cmd = new NpgsqlCommand(query, con);
                cmd.Parameters.AddWithValue("@IcingId", icingId);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);

                using var reader = await cmd.ExecuteReaderAsync();
                if (await reader.ReadAsync())
                {
                    Icing = new Icing
                    {
                        IcingId = reader.GetGuid(0),
                        IcingName = reader.GetString(1),
                        StoreId = reader.GetGuid(2),
                        CompanyId = reader.GetGuid(3),
                        City = reader.GetString(4),
                        State = reader.GetString(5)
                    };
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading icing unit");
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
