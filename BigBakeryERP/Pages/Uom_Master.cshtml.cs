using BigBakeryERP.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Npgsql;
using NpgsqlTypes;
using System;
using System.Collections.Generic;
using BigBakeryERP.Services; // Added namespace
using Microsoft.AspNetCore.Authorization; // Added namespace
using System.Threading.Tasks; // Added namespace

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class UomMasterModel : PageModel
    {
        private readonly string _conn;
        private readonly IPermissionService _permissionService; // Injected service

        public UomMasterModel(IConfiguration configuration, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _permissionService = permissionService;
        }

        public List<Uom> UomList { get; set; } = new();

        [BindProperty]
        public Uom Form { get; set; } = new();

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
                return companyId;
            return Guid.Empty;
        }

        // ? Load all UOMs using SP
        public async Task<IActionResult> OnGetAsync()
        {
            // 1. Check Role-Based Access (View Permission)
            if (!await _permissionService.CanViewAsync(User, "/Uom_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            if (User.IsInRole("User"))
            {
                return RedirectToPage("/Billing_Sales");
            }

            await LoadUomsAsync();
            return Page();
        }

        private async Task LoadUomsAsync()
        {
            UomList.Clear();

            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            using var cmd = new NpgsqlCommand("SELECT * FROM sp_manage_uom(@mode, NULL, NULL, NULL, @CompanyId)", con);
            cmd.Parameters.AddWithValue("@mode", NpgsqlDbType.Varchar, "SELECT");
            cmd.Parameters.AddWithValue("@CompanyId", NpgsqlDbType.Uuid, GetCompanyId());

            using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                UomList.Add(new Uom
                {
                    UnitId = reader.GetInt32(reader.GetOrdinal("UnitId")),
                    UomName = reader.GetString(reader.GetOrdinal("UomName")),
                    IsActive = reader.GetString(reader.GetOrdinal("IsActive"))
                });
            }
        }

        // ? Insert / Update via SP
        public async Task<IActionResult> OnPostAsync()
        {
            // Check Permissions
            if (Form.UnitId > 0)
            {
                if (!await _permissionService.CanEditAsync(User, "/Uom_Master"))
                {
                    TempData["Message"] = "You do not have permission to edit UOMs.";
                    return RedirectToPage("/Uom_Master");
                }
            }
            else
            {
                if (!await _permissionService.CanAddAsync(User, "/Uom_Master"))
                {
                    TempData["Message"] = "You do not have permission to add UOMs.";
                    return RedirectToPage("/Uom_Master");
                }
            }

            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            Guid companyId = GetCompanyId();
            string mode = Form.UnitId > 0 ? "UPDATE" : "INSERT";

            using var cmd = new NpgsqlCommand("SELECT * FROM sp_manage_uom(@mode, @UnitId, @UomName, @IsActive, @CompanyId)", con);
            cmd.Parameters.AddWithValue("@mode", NpgsqlDbType.Varchar, mode);
            cmd.Parameters.AddWithValue("@UnitId", NpgsqlDbType.Integer, Form.UnitId);
            cmd.Parameters.AddWithValue("@UomName", NpgsqlDbType.Varchar, Form.UomName ?? "");
            cmd.Parameters.AddWithValue("@IsActive", NpgsqlDbType.Varchar, string.IsNullOrEmpty(Form.IsActive) ? "Yes" : Form.IsActive);
            cmd.Parameters.AddWithValue("@CompanyId", NpgsqlDbType.Uuid, companyId);
            await cmd.ExecuteNonQueryAsync();

            return RedirectToPage();
        }

        // ? Delete via SP
        public async Task<IActionResult> OnPostDeleteAsync(int id)
        {
            // Check Delete Permission
            if (!await _permissionService.CanDeleteAsync(User, "/Uom_Master"))
            {
                TempData["Message"] = "You do not have permission to delete UOMs.";
                return RedirectToPage("/Uom_Master");
            }

            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            using var cmd = new NpgsqlCommand("SELECT * FROM sp_manage_uom(@mode, @UnitId, NULL, NULL, @CompanyId)", con);
            cmd.Parameters.AddWithValue("@mode", NpgsqlDbType.Varchar, "DELETE");
            cmd.Parameters.AddWithValue("@UnitId", NpgsqlDbType.Integer, id);
            cmd.Parameters.AddWithValue("@CompanyId", NpgsqlDbType.Uuid, GetCompanyId());
            await cmd.ExecuteNonQueryAsync();

            return RedirectToPage();
        }

        // ? Edit (load one record via SP)
        public async Task<IActionResult> OnGetEditAsync(int id)
        {
            // Check Edit Permission
            if (!await _permissionService.CanEditAsync(User, "/Uom_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            await LoadUomsAsync();

            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            using var cmd = new NpgsqlCommand("SELECT * FROM tbluom WHERE \"UnitId\" = @UnitId AND \"CompanyId\" = @CompanyId", con);
            cmd.Parameters.AddWithValue("@UnitId", NpgsqlDbType.Integer, id);
            cmd.Parameters.AddWithValue("@CompanyId", NpgsqlDbType.Uuid, GetCompanyId());

            using var reader = await cmd.ExecuteReaderAsync();
            if (await reader.ReadAsync())
            {
                Form = new Uom
                {
                    UnitId = reader.GetInt32(reader.GetOrdinal("UnitId")),
                    UomName = reader.GetString(reader.GetOrdinal("UomName")),
                    IsActive = reader.GetString(reader.GetOrdinal("IsActive"))
                };
            }

            return Page();
        }
    }
}
