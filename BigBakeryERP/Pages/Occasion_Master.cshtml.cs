using BigBakeryERP.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Npgsql;
using NpgsqlTypes;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BigBakeryERP.Services; // Added namespace
using Microsoft.AspNetCore.Authorization; // Added namespace

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class OccasionMasterModel : PageModel
    {
        private readonly string _conn;
        private readonly IPermissionService _permissionService; // Injected service

        public OccasionMasterModel(IConfiguration configuration, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _permissionService = permissionService;
        }

        public List<OccasionMaster> OccasionList { get; set; } = new List<OccasionMaster>();

        [BindProperty]
        public OccasionMaster form { get; set; } = new OccasionMaster();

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
            if (!await _permissionService.CanViewAsync(User, "/Occasion_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            if (User.IsInRole("User"))
            {
                return RedirectToPage("/Billing_Sales");
            }

            await LoadOccasions();
            return Page();
        }

        // ? LOAD DATA
        private async Task LoadOccasions()
        {
            OccasionList.Clear();
            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            await using var cmd = new NpgsqlCommand(
                @"SELECT * FROM public.tbloccasion
                  WHERE ""CompanyId"" = @p_companyid 
                  ORDER BY ""OccasionName""", con);
            cmd.Parameters.AddWithValue("p_companyid", NpgsqlDbType.Uuid, GetCompanyId());

            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                OccasionList.Add(new OccasionMaster
                {
                    OccasionId = reader.GetInt32(reader.GetOrdinal("OccasionId")),
                    OccasionName = reader.GetString(reader.GetOrdinal("OccasionName")),
                    IsActive = reader.GetBoolean(reader.GetOrdinal("IsActive"))
                });
            }
        }

        // ? INSERT OR UPDATE
        public async Task<IActionResult> OnPostSaveAsync()
        {
            // Check Permissions
            if (form.OccasionId > 0)
            {
                if (!await _permissionService.CanEditAsync(User, "/Occasion_Master"))
                {
                    TempData["ErrorMessage"] = "You do not have permission to edit occasions.";
                    return RedirectToPage("/Occasion_Master");
                }
            }
            else
            {
                if (!await _permissionService.CanAddAsync(User, "/Occasion_Master"))
                {
                    TempData["ErrorMessage"] = "You do not have permission to add occasions.";
                    return RedirectToPage("/Occasion_Master");
                }
            }

            if (string.IsNullOrWhiteSpace(form.OccasionName))
            {
                ModelState.AddModelError("form.OccasionName", "Occasion name is required.");
                await LoadOccasions();
                return Page();
            }

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return Unauthorized();

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            string sql;
            if (form.OccasionId > 0)
            {
                // Update
                sql = @"UPDATE public.tbloccasion
                        SET ""OccasionName"" = @p_occasionname, 
                            ""IsActive"" = @p_isactive 
                        WHERE ""OccasionId"" = @p_occasionid AND ""CompanyId"" = @p_companyid";
            }
            else
            {
                // Insert
                sql = @"INSERT INTO public.tbloccasion (""CompanyId"", ""OccasionName"", ""IsActive"") 
                        VALUES (@p_companyid, @p_occasionname, @p_isactive)";
            }

            await using var cmd = new NpgsqlCommand(sql, con);

            cmd.Parameters.AddWithValue("p_companyid", NpgsqlDbType.Uuid, companyId);
            cmd.Parameters.AddWithValue("p_occasionname", NpgsqlDbType.Varchar, form.OccasionName);
            cmd.Parameters.AddWithValue("p_isactive", NpgsqlDbType.Boolean, form.IsActive);

            if (form.OccasionId > 0)
            {
                cmd.Parameters.AddWithValue("p_occasionid", NpgsqlDbType.Integer, form.OccasionId);
            }

            try
            {
                await cmd.ExecuteNonQueryAsync();
                TempData["SuccessMessage"] = (form.OccasionId > 0 ? "Occasion updated successfully." : "Occasion added successfully.");
            }
            catch (Exception ex)
            {
                 ModelState.AddModelError("", $"Error saving occasion: {ex.Message}");
                 await LoadOccasions();
                 return Page();
            }

            return RedirectToPage();
        }

        // ? DELETE
        public async Task<IActionResult> OnPostDeleteAsync(int id)
        {
            // Check Delete Permission
            if (!await _permissionService.CanDeleteAsync(User, "/Occasion_Master"))
            {
                TempData["ErrorMessage"] = "You do not have permission to delete occasions.";
                return RedirectToPage("/Occasion_Master");
            }

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return Unauthorized();

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            
            await using var cmd = new NpgsqlCommand(
                @"DELETE FROM public.tbloccasion
                  WHERE ""OccasionId"" = @p_occasionid AND ""CompanyId"" = @p_companyid", con);

            cmd.Parameters.AddWithValue("p_occasionid", NpgsqlDbType.Integer, id);
            cmd.Parameters.AddWithValue("p_companyid", NpgsqlDbType.Uuid, companyId);

            await cmd.ExecuteNonQueryAsync();

            return RedirectToPage();
        }

        // ? EDIT
        public async Task<IActionResult> OnPostEditAsync(int id)
        {
            // Check Edit Permission
            if (!await _permissionService.CanEditAsync(User, "/Occasion_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return Unauthorized();

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            await using var cmd = new NpgsqlCommand(
                @"SELECT * FROM public.tbloccasion
                  WHERE ""OccasionId"" = @p_occasionid AND ""CompanyId"" = @p_companyid", con);

            cmd.Parameters.AddWithValue("p_occasionid", NpgsqlDbType.Integer, id);
            cmd.Parameters.AddWithValue("p_companyid", NpgsqlDbType.Uuid, companyId);

            await using var reader = await cmd.ExecuteReaderAsync();

            if (await reader.ReadAsync())
            {
                form = new OccasionMaster
                {
                    OccasionId = reader.GetInt32(reader.GetOrdinal("OccasionId")),
                    OccasionName = reader.GetString(reader.GetOrdinal("OccasionName")),
                    IsActive = reader.GetBoolean(reader.GetOrdinal("IsActive"))
                };
            }

            // ? Load the table *after* form is filled
            await LoadOccasions();

            ModelState.Clear(); // Ensure form populates with new values
            return Page();
        }
    }
}
