using BigBakeryERP.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Npgsql;
using NpgsqlTypes;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks; // Added namespace
using BigBakeryERP.Services; // Added namespace
using Microsoft.AspNetCore.Authorization; // Added namespace

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class CakeModelMasterModel : PageModel
    {
        private readonly string _conn;
        private readonly IWebHostEnvironment _env;
        private readonly IPermissionService _permissionService; // Injected service

        public CakeModelMasterModel(IConfiguration configuration, IWebHostEnvironment env, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _env = env;
            _permissionService = permissionService;
        }

        [BindProperty]
        public ModelCake Form { get; set; } = new ModelCake();

        public List<ModelCake> CakeModels { get; set; } = new List<ModelCake>();

        [TempData]
        public string? Message { get; set; }

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
                return companyId;
            return Guid.Empty;
        }
        // ---------- OnGet ----------

        public async Task<IActionResult> OnGetAsync(int? editId = null)
        {
            // 1. Check Role-Based Access (View Permission)
            if (!await _permissionService.CanViewAsync(User, "/CakeModel_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            if (User.IsInRole("User"))
            {
                return RedirectToPage("/Billing_Sales");
            }

            await LoadModelsAsync();

            if (editId.HasValue)
            {
                // Check Edit Permission
                if (!await _permissionService.CanEditAsync(User, "/CakeModel_Master"))
                {
                    return RedirectToPage("/AccessDenied");
                }

                Form = CakeModels.Find(m => m.ModelId == editId.Value) ?? new ModelCake();
            }

            // ? Keep TempData message after redirect
            if (TempData.ContainsKey("Message"))
                Message = TempData["Message"]?.ToString();

            return Page();
        }

        // ---------- OnPost Add/Edit ----------
        public async Task<IActionResult> OnPostAsync()
        {
            // Check Permissions
            if (Form.ModelId > 0)
            {
                if (!await _permissionService.CanEditAsync(User, "/CakeModel_Master"))
                {
                    TempData["Message"] = "You do not have permission to edit cake models.";
                    return RedirectToPage("/CakeModel_Master");
                }
            }
            else
            {
                if (!await _permissionService.CanAddAsync(User, "/CakeModel_Master"))
                {
                    TempData["Message"] = "You do not have permission to add cake models.";
                    return RedirectToPage("/CakeModel_Master");
                }
            }

            if (!ModelState.IsValid)
            {
                await LoadModelsAsync();
                return Page();
            }

            string? filePath = Form.ModelImagePath;

            // ---- File Upload ----
            if (Form.ModelImage != null)
            {
                string uploadDir = Path.Combine(_env.WebRootPath, "uploads");
                Directory.CreateDirectory(uploadDir);

                string fileName = $"{Guid.NewGuid()}{Path.GetExtension(Form.ModelImage.FileName)}";
                string fullPath = Path.Combine(uploadDir, fileName);

                using var stream = new FileStream(fullPath, FileMode.Create);
                await Form.ModelImage.CopyToAsync(stream);

                filePath = $"/uploads/{fileName}";
            }

            // ✅ Assign CompanyId properly before inserting
            Form.CompanyId = GetCompanyId();

            // ✅ Debug: Check if CompanyId is assigned
            Console.WriteLine("CompanyId before insert: " + Form.CompanyId);

            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            string mode = Form.ModelId > 0 ? "UPDATE" : "INSERT";

            using var cmd = new NpgsqlCommand("SELECT sp_manage_modelcake(@p_mode, @p_modelid, @p_modelcode, @p_modelname, @p_modelimage, @p_companyid)", con);
            cmd.Parameters.AddWithValue("p_mode", NpgsqlDbType.Text, mode);
            cmd.Parameters.AddWithValue("p_modelid", NpgsqlDbType.Integer, Form.ModelId > 0 ? Form.ModelId : (object)DBNull.Value);
            cmd.Parameters.AddWithValue("p_modelcode", NpgsqlDbType.Text, Form.ModelCode ?? "");
            cmd.Parameters.AddWithValue("p_modelname", NpgsqlDbType.Text, Form.ModelName ?? "");
            cmd.Parameters.AddWithValue("p_modelimage", NpgsqlDbType.Text, (object?)filePath ?? DBNull.Value);
            cmd.Parameters.AddWithValue("p_companyid", NpgsqlDbType.Uuid, Form.CompanyId);

            if (mode == "INSERT" || mode == "UPDATE")
            {
                await cmd.ExecuteNonQueryAsync();
            }
            else
            {
                await cmd.ExecuteScalarAsync();
            }

            TempData["Message"] = Form.ModelId > 0
                ? "Model updated successfully!"
                : "Model added successfully!";

            return RedirectToPage("/CakeModel_Master");
        }

        public async Task<IActionResult> OnGetDeleteAsync(int id)
        {
            // Check Delete Permission
            if (!await _permissionService.CanDeleteAsync(User, "/CakeModel_Master"))
            {
                TempData["Message"] = "You do not have permission to delete cake models.";
                return RedirectToPage("/CakeModel_Master");
            }

            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            using var cmd = new NpgsqlCommand("SELECT sp_manage_modelcake(@p_mode, @p_modelid, NULL, NULL, NULL, NULL)", con);
            cmd.Parameters.AddWithValue("p_mode", NpgsqlDbType.Text, "DELETE");
            cmd.Parameters.AddWithValue("p_modelid", NpgsqlDbType.Integer, id);
            await cmd.ExecuteNonQueryAsync();

            TempData["Message"] = "Model deleted successfully!";

            // ? Redirect instead of returning Page()
            return RedirectToPage("/CakeModel_Master");
        }

        // ---------- Load All Models ----------
        private async Task LoadModelsAsync()
        {
            CakeModels.Clear();
            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            using var cmd = new NpgsqlCommand("SELECT * FROM sp_manage_modelcake(@p_mode, NULL, NULL, NULL, NULL, NULL)", con);
            cmd.Parameters.AddWithValue("p_mode", NpgsqlDbType.Text, "SELECT_ALL");

            using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                CakeModels.Add(new ModelCake
                {
                    ModelId = reader.IsDBNull(reader.GetOrdinal("modelid")) ? 0 : reader.GetInt32(reader.GetOrdinal("modelid")),
                    ModelCode = reader.IsDBNull(reader.GetOrdinal("modelcode")) ? string.Empty : reader.GetString(reader.GetOrdinal("modelcode")),
                    ModelName = reader.IsDBNull(reader.GetOrdinal("modelname")) ? string.Empty : reader.GetString(reader.GetOrdinal("modelname")),
                    ModelImagePath = reader.IsDBNull(reader.GetOrdinal("modelimage")) ? null : reader.GetString(reader.GetOrdinal("modelimage")),
                    CompanyId = reader.IsDBNull(reader.GetOrdinal("companyid"))? (Guid?)null : reader.GetGuid(reader.GetOrdinal("companyid")),

                });
            }
        }
    }
}
