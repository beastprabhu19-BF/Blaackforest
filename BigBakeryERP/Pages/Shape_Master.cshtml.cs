using BigBakeryERP.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Npgsql;
using NpgsqlTypes;
using System;
using System.Collections.Generic;
using System.Threading.Tasks; // Added namespace
using BigBakeryERP.Services; // Added namespace
using Microsoft.AspNetCore.Authorization; // Added namespace

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class ShapeMasterModel : PageModel
    {
        private readonly string _conn;
        private readonly IPermissionService _permissionService; // Injected service

        public ShapeMasterModel(IConfiguration configuration, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _permissionService = permissionService;
        }

        public List<ShapeMaster> shapes { get; set; } = new List<ShapeMaster>();

        [BindProperty]
        public ShapeMaster form { get; set; } = new ShapeMaster();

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
            if (!await _permissionService.CanViewAsync(User, "/Shape_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            // Check if user is tenant (User role) and deny access to master pages
            if (User.IsInRole("User"))
            {
                return RedirectToPage("/Billing_Sales");
            }
            
            await LoadShapes();
            return Page();
        }

        private async Task LoadShapes()
        {
            shapes.Clear();
            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            await using var cmd = new NpgsqlCommand(
                @"SELECT * FROM public.tblshapemaster 
                  WHERE ""CompanyId"" = @p_companyid 
                  ORDER BY shapename", con);
            cmd.Parameters.AddWithValue("p_companyid", NpgsqlDbType.Uuid, GetCompanyId());

            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                shapes.Add(new ShapeMaster
                {
                    shapeid = reader.GetInt32(reader.GetOrdinal("shapeid")),
                    shapename = reader.GetString(reader.GetOrdinal("shapename")),
                    isactive = reader.GetBoolean(reader.GetOrdinal("isactive")),
                    perkgvalue = reader.GetDecimal(reader.GetOrdinal("perkgvalue"))
                });
            }
        }

        public async Task<IActionResult> OnPostSaveAsync()
        {
            // Check Permissions
            if (form.shapeid > 0)
            {
                if (!await _permissionService.CanEditAsync(User, "/Shape_Master"))
                {
                    TempData["ErrorMessage"] = "You do not have permission to edit shapes.";
                    return RedirectToPage("/Shape_Master");
                }
            }
            else
            {
                if (!await _permissionService.CanAddAsync(User, "/Shape_Master"))
                {
                    TempData["ErrorMessage"] = "You do not have permission to add shapes.";
                    return RedirectToPage("/Shape_Master");
                }
            }

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return Unauthorized();

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            string sql;
            if (form.shapeid > 0)
            {
                // Update
                sql = @"UPDATE public.tblshapemaster 
                        SET shapename = @p_shapename, 
                            isactive = @p_isactive,
                            perkgvalue = @p_perkgvalue
                        WHERE shapeid = @p_shapeid AND ""CompanyId"" = @p_companyid";
            }
            else
            {
                // Insert
                sql = @"INSERT INTO public.tblshapemaster (""CompanyId"", shapename, isactive, perkgvalue) 
                        VALUES (@p_companyid, @p_shapename, @p_isactive, @p_perkgvalue)";
            }

            await using var cmd = new NpgsqlCommand(sql, con);
            cmd.Parameters.AddWithValue("p_companyid", NpgsqlDbType.Uuid, companyId);
            cmd.Parameters.AddWithValue("p_shapename", NpgsqlDbType.Varchar, form.shapename);
            cmd.Parameters.AddWithValue("p_isactive", NpgsqlDbType.Boolean, form.isactive);
            cmd.Parameters.AddWithValue("p_perkgvalue", NpgsqlDbType.Numeric, form.perkgvalue);

            if (form.shapeid > 0)
            {
                cmd.Parameters.AddWithValue("p_shapeid", NpgsqlDbType.Integer, form.shapeid);
            }

            try
            {
                await cmd.ExecuteNonQueryAsync();
                TempData["SuccessMessage"] = (form.shapeid > 0 ? "Shape updated successfully." : "Shape added successfully.");
            }
            catch (Exception ex)
            {
                 ModelState.AddModelError("", $"Error saving shape: {ex.Message}");
                 await LoadShapes();
                 return Page();
            }

            return RedirectToPage();
        }

        public async Task<IActionResult> OnPostDeleteAsync(int id)
        {
            // Check Delete Permission
            if (!await _permissionService.CanDeleteAsync(User, "/Shape_Master"))
            {
                TempData["ErrorMessage"] = "You do not have permission to delete shapes.";
                return RedirectToPage("/Shape_Master");
            }

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return Unauthorized();

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            
            await using var cmd = new NpgsqlCommand(
                @"DELETE FROM public.tblshapemaster 
                  WHERE shapeid = @p_shapeid AND ""CompanyId"" = @p_companyid", con);

            cmd.Parameters.AddWithValue("p_shapeid", NpgsqlDbType.Integer, id);
            cmd.Parameters.AddWithValue("p_companyid", NpgsqlDbType.Uuid, companyId);

            await cmd.ExecuteNonQueryAsync();

            return RedirectToPage();
        }

        public async Task<IActionResult> OnPostEditAsync(int id)
        {
            // Check Edit Permission
            if (!await _permissionService.CanEditAsync(User, "/Shape_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            var companyId = GetCompanyId();
            if (companyId == Guid.Empty) return Unauthorized();

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            await using var cmd = new NpgsqlCommand(
                @"SELECT * FROM public.tblshapemaster 
                  WHERE shapeid = @p_shapeid AND ""CompanyId"" = @p_companyid", con);

            cmd.Parameters.AddWithValue("p_shapeid", NpgsqlDbType.Integer, id);
            cmd.Parameters.AddWithValue("p_companyid", NpgsqlDbType.Uuid, companyId);

            await using var reader = await cmd.ExecuteReaderAsync();

            if (await reader.ReadAsync())
            {
                form = new ShapeMaster
                {
                    shapeid = reader.GetInt32(reader.GetOrdinal("shapeid")),
                    shapename = reader.GetString(reader.GetOrdinal("shapename")),
                    isactive = reader.GetBoolean(reader.GetOrdinal("isactive")),
                    perkgvalue = reader.GetDecimal(reader.GetOrdinal("perkgvalue"))
                };
            }

            // ? Load the table *after* form is filled
            await LoadShapes();

            ModelState.Clear(); // Ensure form populates with new values
            return Page();
        }
    }
}
