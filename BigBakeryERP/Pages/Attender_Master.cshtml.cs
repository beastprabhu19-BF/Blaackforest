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
    public class AttenderMasterModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<AttenderMasterModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly IPermissionService _permissionService;

        public AttenderMasterModel(IConfiguration configuration, ILogger<AttenderMasterModel> logger, ITenantAccessor tenantAccessor, IPermissionService permissionService)
        {
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _permissionService = permissionService;
        }

        public List<Attender> AttenderList { get; set; } = new();
        public List<Microsoft.AspNetCore.Mvc.Rendering.SelectListItem> BranchList { get; set; } = new();

        [BindProperty]
        public Attender Form { get; set; } = new();

        private Guid GetCompanyId()
        {
            var companyIdClaim = User.FindFirst("CompanyId");
            if (companyIdClaim != null && Guid.TryParse(companyIdClaim.Value, out Guid companyId))
                return companyId;
            return Guid.Empty;
        }

        private Guid GetTenantId()
        {
             var tenantIdClaim = User.FindFirst("TenantId");
             if (tenantIdClaim != null && Guid.TryParse(tenantIdClaim.Value, out Guid tenantId))
                 return tenantId;
             // Fallback or retrieval from accessor if needed, but claim is standard
             return Guid.Empty;
        }

        // ? Load all Attenders
        public async Task<IActionResult> OnGetAsync()
        {
             if (!await _permissionService.CanViewAsync(User, "/Attender_Master"))
             {
                 return Forbid();
             }

            LoadAttenders();
            return Page();
        }

        private void LoadAttenders()
        {
            AttenderList.Clear();

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            string query = @"SELECT a.""attid"", a.""code"", a.""name"", a.""phonenumber"", a.""TenantId"", a.""CompanyId"", a.""isactive"",
                             COALESCE(
                                 (SELECT string_agg(bm.""BranchName"", ', ') 
                                  FROM public.tblattenderbranchmapping abm 
                                  JOIN public.tblbranchmaster bm ON abm.""TenantId"" = bm.""TenantId"" 
                                  WHERE abm.""AttId"" = a.""attid""), 
                                 ''
                             ) as BranchName
                             FROM ""tblattender"" a
                             WHERE a.""CompanyId"" = @CompanyId
                             ORDER BY a.""attid"" DESC;";

            using var cmd = new NpgsqlCommand(query, con);
            cmd.Parameters.AddWithValue("@CompanyId", NpgsqlDbType.Uuid, GetCompanyId());

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                AttenderList.Add(new Attender
                {
                    AttId = reader.GetInt32(0),
                    Code = reader.IsDBNull(1) ? "" : reader.GetString(1),
                    Name = reader.IsDBNull(2) ? "" : reader.GetString(2),
                    PhoneNumber = reader.IsDBNull(3) ? "" : reader.GetString(3),
                    TenantId = reader.IsDBNull(4) ? Guid.Empty : reader.GetGuid(4),
                    CompanyId = reader.IsDBNull(5) ? Guid.Empty : reader.GetGuid(5),
                    IsActive = reader.IsDBNull(6) ? true : reader.GetBoolean(6),
                    BranchName = reader.IsDBNull(7) ? "" : reader.GetString(7)
                });
            }
        }

        // ? Insert / Update
        public async Task<IActionResult> OnPostAsync()
        {
             if (!await _permissionService.CanViewAsync(User, "/Attender_Master"))
             {
                 return Forbid();
             }

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            if (Form.AttId > 0)
            {
                // UPDATE
                string updateQuery = @"UPDATE ""tblattender""
                                       SET ""code"" = @code,
                                           ""name"" = @name,
                                           ""phonenumber"" = @phonenumber,
                                           ""TenantId"" = @TenantId,
                                           ""isactive"" = @isactive
                                       WHERE ""attid"" = @attid 
                                         AND ""CompanyId"" = @CompanyId;";

                using var cmd = new NpgsqlCommand(updateQuery, con);
                cmd.Parameters.AddWithValue("@attid", NpgsqlDbType.Integer, Form.AttId);
                cmd.Parameters.AddWithValue("@code", NpgsqlDbType.Varchar, Form.Code ?? "");
                cmd.Parameters.AddWithValue("@name", NpgsqlDbType.Varchar, Form.Name ?? "");
                cmd.Parameters.AddWithValue("@phonenumber", NpgsqlDbType.Varchar, Form.PhoneNumber ?? "");
                cmd.Parameters.AddWithValue("@TenantId", NpgsqlDbType.Uuid, DBNull.Value);
                cmd.Parameters.AddWithValue("@isactive", NpgsqlDbType.Boolean, Form.IsActive);
                cmd.Parameters.AddWithValue("@CompanyId", NpgsqlDbType.Uuid, GetCompanyId());
                cmd.ExecuteNonQuery();
            }
            else
            {
                // INSERT
                string insertQuery = @"INSERT INTO ""tblattender""
                                       (""code"", ""name"", ""phonenumber"", ""TenantId"", ""CompanyId"", ""isactive"")
                                       VALUES
                                       (@code, @name, @phonenumber, @TenantId, @CompanyId, @isactive);";

                using var cmd = new NpgsqlCommand(insertQuery, con);
                cmd.Parameters.AddWithValue("@code", NpgsqlDbType.Varchar, Form.Code ?? "");
                cmd.Parameters.AddWithValue("@name", NpgsqlDbType.Varchar, Form.Name ?? "");
                cmd.Parameters.AddWithValue("@phonenumber", NpgsqlDbType.Varchar, Form.PhoneNumber ?? "");
                cmd.Parameters.AddWithValue("@TenantId", NpgsqlDbType.Uuid, DBNull.Value);
                cmd.Parameters.AddWithValue("@CompanyId", NpgsqlDbType.Uuid, GetCompanyId());
                cmd.Parameters.AddWithValue("@isactive", NpgsqlDbType.Boolean, Form.IsActive);
                cmd.ExecuteNonQuery();
            }

            return RedirectToPage();
        }

        // ? Delete
        public async Task<IActionResult> OnPostDeleteAsync(int id)
        {
             if (!await _permissionService.CanViewAsync(User, "/Attender_Master"))
             {
                 return Forbid();
             }

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            string deleteQuery = @"DELETE FROM ""tblattender""
                                   WHERE ""attid"" = @attid 
                                     AND ""CompanyId"" = @CompanyId;";

            using var cmd = new NpgsqlCommand(deleteQuery, con);
            cmd.Parameters.AddWithValue("@attid", NpgsqlDbType.Integer, id);
            cmd.Parameters.AddWithValue("@CompanyId", NpgsqlDbType.Uuid, GetCompanyId());
            cmd.ExecuteNonQuery();

            return RedirectToPage();
        }

        // ? Edit (Load one record)
        public async Task<IActionResult> OnGetEditAsync(int id)
        {
             if (!await _permissionService.CanViewAsync(User, "/Attender_Master"))
             {
                 return Forbid();
             }

            LoadAttenders(); // reload list for table

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            string query = @"SELECT ""attid"", ""code"", ""name"", ""phonenumber"", ""TenantId"", ""CompanyId"", ""isactive"" 
                             FROM ""tblattender"" 
                             WHERE ""attid"" = @attid AND ""CompanyId"" = @CompanyId;";

            using var cmd = new NpgsqlCommand(query, con);
            cmd.Parameters.AddWithValue("@attid", NpgsqlDbType.Integer, id);
            cmd.Parameters.AddWithValue("@CompanyId", NpgsqlDbType.Uuid, GetCompanyId());

            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                Form = new Attender
                {
                    AttId = reader.GetInt32(0),
                    Code = reader.GetString(1),
                    Name = reader.GetString(2),
                    PhoneNumber = reader.IsDBNull(3) ? "" : reader.GetString(3),
                    TenantId = reader.GetGuid(4),
                    CompanyId = reader.GetGuid(5),
                    IsActive = reader.IsDBNull(6) ? true : reader.GetBoolean(6)
                };
            }

            return Page();
        }
    }
}
