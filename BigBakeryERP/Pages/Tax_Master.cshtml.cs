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
    public class TaxmasterModel : PageModel
    {
        private readonly string _conn;
        private readonly IPermissionService _permissionService; // Injected service

        public TaxmasterModel(IConfiguration configuration, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _permissionService = permissionService;
        }

        public List<Taxmaster> Taxes { get; set; } = new List<Taxmaster>();

        [BindProperty]
        public Taxmaster Form { get; set; } = new Taxmaster();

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
            if (!await _permissionService.CanViewAsync(User, "/Tax_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            // Check if user is tenant (User role) and deny access to master pages
            if (User.IsInRole("User"))
            {
                return RedirectToPage("/Billing_Sales");
            }
            
            await LoadTaxesAsync();
            return Page();
        }

        private async Task LoadTaxesAsync()
        {
            Taxes.Clear();
            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            using var cmd = new NpgsqlCommand("SELECT o_taxid, o_tax FROM sp_manage_taxmaster(p_mode := 'SELECT_ALL', p_companyid := @p_companyid)", con);
            cmd.Parameters.Add(new NpgsqlParameter("p_companyid", NpgsqlDbType.Uuid) { Value = GetCompanyId() });

            using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                Taxes.Add(new Taxmaster
                {
                    TaxId = reader.GetInt32(0),
                    Tax = reader.GetString(1)
                });
            }
        }

        public async Task<IActionResult> OnPostAsync()
        {
            // Check Permissions
            if (Form.TaxId > 0)
            {
                if (!await _permissionService.CanEditAsync(User, "/Tax_Master"))
                {
                    TempData["ErrorMessage"] = "You do not have permission to edit taxes.";
                    return RedirectToPage("/Tax_Master");
                }
            }
            else
            {
                if (!await _permissionService.CanAddAsync(User, "/Tax_Master"))
                {
                    TempData["ErrorMessage"] = "You do not have permission to add taxes.";
                    return RedirectToPage("/Tax_Master");
                }
            }

            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            string mode = Form.TaxId > 0 ? "UPDATE" : "INSERT";

            // Append '%' symbol if it's not already there and the input is not empty
            string taxValue = Form.Tax;
            if (!string.IsNullOrEmpty(taxValue) && !taxValue.EndsWith("%"))
            {
                taxValue = $"{taxValue}%";
            }

            using var cmd = new NpgsqlCommand("SELECT * FROM sp_manage_taxmaster(@p_mode, @p_taxid, @p_tax, @p_companyid)", con);
            cmd.Parameters.Add(new NpgsqlParameter("p_mode", NpgsqlDbType.Text) { Value = mode });
            cmd.Parameters.Add(new NpgsqlParameter("p_taxid", NpgsqlDbType.Integer) { Value = Form.TaxId > 0 ? Form.TaxId : (object)DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("p_tax", NpgsqlDbType.Text) { Value = taxValue });
            cmd.Parameters.Add(new NpgsqlParameter("p_companyid", NpgsqlDbType.Uuid) { Value = GetCompanyId() });

            await cmd.ExecuteReaderAsync();

            return RedirectToPage();
        }

        public async Task<IActionResult> OnPostDeleteAsync(int id)
        {
            // Check Delete Permission
            if (!await _permissionService.CanDeleteAsync(User, "/Tax_Master"))
            {
                TempData["ErrorMessage"] = "You do not have permission to delete taxes.";
                return RedirectToPage("/Tax_Master");
            }

            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            using var cmd = new NpgsqlCommand("SELECT * FROM sp_manage_taxmaster(p_mode := 'DELETE', p_taxid := @p_taxid, p_companyid := @p_companyid)", con);
            cmd.Parameters.Add(new NpgsqlParameter("p_taxid", NpgsqlDbType.Integer) { Value = id });
            cmd.Parameters.Add(new NpgsqlParameter("p_companyid", NpgsqlDbType.Uuid) { Value = GetCompanyId() });

            await cmd.ExecuteReaderAsync();

            return RedirectToPage();
        }

        public async Task<IActionResult> OnGetEditAsync(int id)
        {
            // Check Edit Permission
            if (!await _permissionService.CanEditAsync(User, "/Tax_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            await LoadTaxesAsync(); // Load the list for the background
            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            using var cmd = new NpgsqlCommand("SELECT o_taxid, o_tax FROM sp_manage_taxmaster(p_mode := 'SELECT_BY_ID', p_taxid := @p_taxid, p_companyid := @p_companyid)", con);
            cmd.Parameters.Add(new NpgsqlParameter("p_taxid", NpgsqlDbType.Integer) { Value = id });
            cmd.Parameters.Add(new NpgsqlParameter("p_companyid", NpgsqlDbType.Uuid) { Value = GetCompanyId() });

            using var reader = await cmd.ExecuteReaderAsync();
            if (await reader.ReadAsync())
            {
                Form = new Taxmaster
                {
                    TaxId = reader.GetInt32(0),
                    Tax = reader.GetString(1)
                };
            }

            return Page();
        }
    }
}
