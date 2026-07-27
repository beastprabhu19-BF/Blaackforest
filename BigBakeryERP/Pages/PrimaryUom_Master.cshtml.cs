using BigBakeryERP.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Npgsql;
using NpgsqlTypes;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using Microsoft.Extensions.Logging;

namespace BigBakeryERP.Pages
{
    public class PrimaryUomModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<PrimaryUomModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public PrimaryUomModel(IConfiguration configuration, ILogger<PrimaryUomModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        public List<PrimaryUom> PrimaryUomList { get; set; } = new();

        [BindProperty]
        public PrimaryUom Form { get; set; } = new();

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
                return companyId;
            return Guid.Empty;
        }

        // ? Load all Primary UOMs
        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/PrimaryUom_Master"))
            {
                return Forbid();
            }

            LoadPrimaryUoms();
            return Page();
        }

        private void LoadPrimaryUoms()
        {
            PrimaryUomList.Clear();

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            string query = @"SELECT ""PrimaryUOMId"", ""PrimaryName"", ""PrimaryValue"", ""IsActive"" 
                             FROM ""tblprimaryuom"" 
                             WHERE ""CompanyId"" = @CompanyId
                             ORDER BY ""PrimaryUOMId"" DESC;";

            using var cmd = new NpgsqlCommand(query, con);
            cmd.Parameters.AddWithValue("@CompanyId", NpgsqlDbType.Uuid, GetCompanyId());

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                PrimaryUomList.Add(new PrimaryUom
                {
                    PrimaryUomid = reader.GetInt32(0),
                    PrimaryName = reader.IsDBNull(1) ? "" : reader.GetString(1),
                    PrimaryValue = reader.IsDBNull(2) ? 0 : reader.GetDouble(2),
                    IsActive = reader.IsDBNull(3) ? "Yes" : reader.GetString(3)
                });
            }
        }

        // ? Insert / Update
        public async Task<IActionResult> OnPostAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/PrimaryUom_Master"))
            {
                return Forbid();
            }

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            if (Form.PrimaryUomid > 0)
            {
                // UPDATE
                string updateQuery = @"UPDATE ""tblprimaryuom""
                                       SET ""PrimaryName"" = INITCAP(@PrimaryName),
                                           ""PrimaryValue"" = @PrimaryValue,
                                           ""IsActive"" = @IsActive
                                       WHERE ""PrimaryUomid"" = @PrimaryUomid 
                                         AND ""CompanyId"" = @CompanyId;";

                using var cmd = new NpgsqlCommand(updateQuery, con);
                cmd.Parameters.AddWithValue("@PrimaryUomid", NpgsqlDbType.Integer, Form.PrimaryUomid);
                cmd.Parameters.AddWithValue("@PrimaryName", NpgsqlDbType.Varchar, Form.PrimaryName ?? "");
                cmd.Parameters.AddWithValue("@PrimaryValue", NpgsqlDbType.Double, Form.PrimaryValue);
                cmd.Parameters.AddWithValue("@IsActive", NpgsqlDbType.Varchar, string.IsNullOrEmpty(Form.IsActive) ? "Yes" : Form.IsActive);
                cmd.Parameters.AddWithValue("@CompanyId", NpgsqlDbType.Uuid, GetCompanyId());
                cmd.ExecuteNonQuery();
            }
            else
            {
                // INSERT
                string insertQuery = @"INSERT INTO ""tblprimaryuom""
                                       (""PrimaryName"", ""PrimaryValue"", ""IsActive"", ""CompanyId"")
                                       VALUES
                                       (INITCAP(@PrimaryName), @PrimaryValue, @IsActive, @CompanyId);";

                using var cmd = new NpgsqlCommand(insertQuery, con);
                cmd.Parameters.AddWithValue("@PrimaryName", NpgsqlDbType.Varchar, Form.PrimaryName ?? "");
                cmd.Parameters.AddWithValue("@PrimaryValue", NpgsqlDbType.Double, Form.PrimaryValue);
                cmd.Parameters.AddWithValue("@IsActive", NpgsqlDbType.Varchar, string.IsNullOrEmpty(Form.IsActive) ? "Yes" : Form.IsActive);
                cmd.Parameters.AddWithValue("@CompanyId", NpgsqlDbType.Uuid, GetCompanyId());
                cmd.ExecuteNonQuery();
            }

            return RedirectToPage();
        }

        // ? Delete
        public async Task<IActionResult> OnPostDeleteAsync(int id)
        {
            if (!await _permissionService.CanViewAsync(User, "/PrimaryUom_Master"))
            {
                return Forbid();
            }

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            string deleteQuery = @"DELETE FROM ""tblprimaryuom""
                                   WHERE ""PrimaryUomid"" = @PrimaryUomid 
                                     AND ""CompanyId"" = @CompanyId;";

            using var cmd = new NpgsqlCommand(deleteQuery, con);
            cmd.Parameters.AddWithValue("@PrimaryUomid", NpgsqlDbType.Integer, id);
            cmd.Parameters.AddWithValue("@CompanyId", NpgsqlDbType.Uuid, GetCompanyId());
            cmd.ExecuteNonQuery();

            return RedirectToPage();
        }

        // ? Edit (Load one record)
        public async Task<IActionResult> OnGetEditAsync(int id)
        {
            if (!await _permissionService.CanViewAsync(User, "/PrimaryUom_Master"))
            {
                return Forbid();
            }

            LoadPrimaryUoms(); // reload list for table

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            string query = @"SELECT ""PrimaryUomid"", ""PrimaryName"", ""PrimaryValue"", ""IsActive"" 
                             FROM ""tblprimaryuom"" 
                             WHERE ""PrimaryUomid"" = @PrimaryUomid AND ""CompanyId"" = @CompanyId;";

            using var cmd = new NpgsqlCommand(query, con);
            cmd.Parameters.AddWithValue("@PrimaryUomid", NpgsqlDbType.Integer, id);
            cmd.Parameters.AddWithValue("@CompanyId", NpgsqlDbType.Uuid, GetCompanyId());

            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                Form = new PrimaryUom
                {
                    PrimaryUomid = reader.GetInt32(0),
                    PrimaryName = reader.GetString(1),
                    PrimaryValue = reader.GetDouble(2),
                    IsActive = reader.GetString(3)
                };
            }

            return Page();
        }
    }
}
