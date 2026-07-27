using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration; // Added
using Npgsql; // Added
using NpgsqlTypes; // Added
using Microsoft.AspNetCore.Authorization; // Added

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class TableMasterModel : PageModel
    {
        private readonly IPermissionService _permissionService;
        private readonly string _conn; // Added connection string

        public TableMasterModel(IPermissionService permissionService, IConfiguration configuration)
        {
            _permissionService = permissionService;
            _conn = configuration.GetConnectionString("MainDb");
        }

        public bool CanAdd { get; set; }
        public bool CanEdit { get; set; }
        public bool CanDelete { get; set; }

        [BindProperty]
        public TableMaster Table { get; set; } = new TableMaster();

        public List<TableMaster> TableList { get; set; } = new List<TableMaster>();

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
            
            return Guid.Empty;
        }

        public async Task<IActionResult> OnGetAsync(int? id)
        {
            if (!await _permissionService.CanViewAsync(User, "/Table_Master"))
            {
                return RedirectToPage("/AccessDenied");
            }

            CanAdd = await _permissionService.CanAddAsync(User, "/Table_Master");
            CanEdit = await _permissionService.CanEditAsync(User, "/Table_Master");
            CanDelete = await _permissionService.CanDeleteAsync(User, "/Table_Master");

            LoadTables();

            if (id.HasValue && id > 0)
            {
                if (!await _permissionService.CanEditAsync(User, "/Table_Master"))
                {
                    return RedirectToPage("/AccessDenied");
                }
                
                using var con = new NpgsqlConnection(_conn);
                con.Open();
                using var cmd = new NpgsqlCommand("SELECT tableid, tablename, no_of_chairs, \"CompanyId\", \"TenantId\" FROM tbltable WHERE tableid = @p_tableid AND \"CompanyId\" = @p_companyid AND \"TenantId\" = @p_tenantid", con);
                cmd.Parameters.Add(new NpgsqlParameter("p_tableid", NpgsqlDbType.Integer) { Value = id.Value });
                cmd.Parameters.Add(new NpgsqlParameter("p_companyid", NpgsqlDbType.Uuid) { Value = GetCompanyId() });
                cmd.Parameters.Add(new NpgsqlParameter("p_tenantid", NpgsqlDbType.Uuid) { Value = GetTenantId() });

                using var reader = cmd.ExecuteReader();
                if (reader.Read())
                {
                    Table = new TableMaster
                    {
                        TableId = Convert.ToInt32(reader["tableid"]),
                        TableName = reader["tablename"].ToString(),
                        NoOfChairs = reader["no_of_chairs"] != DBNull.Value ? Convert.ToInt32(reader["no_of_chairs"]) : 0,
                        CompanyId = Guid.Parse(reader["CompanyId"].ToString()),
                        TenantId = Guid.Parse(reader["TenantId"].ToString())
                    };
                }
            }

            return Page();
        }

        private void LoadTables()
        {
            TableList.Clear();
            using var con = new NpgsqlConnection(_conn);
            con.Open();

            using var cmd = new NpgsqlCommand("SELECT tableid, tablename, no_of_chairs, \"CompanyId\", \"TenantId\" FROM tbltable WHERE \"CompanyId\" = @p_companyid AND \"TenantId\" = @p_tenantid ORDER BY tablename", con);
            cmd.Parameters.Add(new NpgsqlParameter("p_companyid", NpgsqlDbType.Uuid) { Value = GetCompanyId() });
            cmd.Parameters.Add(new NpgsqlParameter("p_tenantid", NpgsqlDbType.Uuid) { Value = GetTenantId() });

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                TableList.Add(new TableMaster
                {
                    TableId = Convert.ToInt32(reader["tableid"]),
                    TableName = reader["tablename"].ToString(),
                    NoOfChairs = reader["no_of_chairs"] != DBNull.Value ? Convert.ToInt32(reader["no_of_chairs"]) : 0,
                    CompanyId = Guid.Parse(reader["CompanyId"].ToString()),
                    TenantId = Guid.Parse(reader["TenantId"].ToString())
                });
            }
        }

        public async Task<IActionResult> OnPostSaveAsync()
        {
            if (Table.TableId > 0)
            {
                if (!await _permissionService.CanEditAsync(User, "/Table_Master"))
                {
                    TempData["ErrorMessage"] = "You do not have permission to edit tables.";
                    return RedirectToPage("/Table_Master");
                }
            }
            else
            {
                if (!await _permissionService.CanAddAsync(User, "/Table_Master"))
                {
                    TempData["ErrorMessage"] = "You do not have permission to add tables.";
                    return RedirectToPage("/Table_Master");
                }
            }

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            if (Table.TableId > 0)
            {
                 // Update
                 using var cmd = new NpgsqlCommand("UPDATE tbltable SET tablename = @p_tablename, no_of_chairs = @p_chairs, \"CompanyId\" = @p_companyid, \"TenantId\" = @p_tenantid WHERE tableid = @p_tableid AND \"CompanyId\" = @p_companyid AND \"TenantId\" = @p_tenantid", con);
                 cmd.Parameters.Add(new NpgsqlParameter("p_tableid", NpgsqlDbType.Integer) { Value = Table.TableId });
                 cmd.Parameters.Add(new NpgsqlParameter("p_tablename", NpgsqlDbType.Varchar) { Value = Table.TableName });
                 cmd.Parameters.Add(new NpgsqlParameter("p_chairs", NpgsqlDbType.Integer) { Value = Table.NoOfChairs });
                 cmd.Parameters.Add(new NpgsqlParameter("p_companyid", NpgsqlDbType.Uuid) { Value = GetCompanyId() });
                 cmd.Parameters.Add(new NpgsqlParameter("p_tenantid", NpgsqlDbType.Uuid) { Value = GetTenantId() });
                 cmd.ExecuteNonQuery();
            }
            else
            {
                // Insert
                using var cmd = new NpgsqlCommand("INSERT INTO tbltable (tablename, no_of_chairs, \"CompanyId\", \"TenantId\") VALUES (@p_tablename, @p_chairs, @p_companyid, @p_tenantid)", con);
                cmd.Parameters.Add(new NpgsqlParameter("p_tablename", NpgsqlDbType.Varchar) { Value = Table.TableName });
                cmd.Parameters.Add(new NpgsqlParameter("p_chairs", NpgsqlDbType.Integer) { Value = Table.NoOfChairs });
                cmd.Parameters.Add(new NpgsqlParameter("p_companyid", NpgsqlDbType.Uuid) { Value = GetCompanyId() });
                cmd.Parameters.Add(new NpgsqlParameter("p_tenantid", NpgsqlDbType.Uuid) { Value = GetTenantId() });
                cmd.ExecuteNonQuery();
            }

            return RedirectToPage("/Table_Master");
        }

        public async Task<IActionResult> OnPostDeleteAsync(int id)
        {
            if (!await _permissionService.CanDeleteAsync(User, "/Table_Master"))
            {
                 TempData["ErrorMessage"] = "You do not have permission to delete tables.";
                 return RedirectToPage("/Table_Master");
            }

            using var con = new NpgsqlConnection(_conn);
            con.Open();

            using var cmd = new NpgsqlCommand("DELETE FROM tbltable WHERE tableid = @p_tableid AND \"CompanyId\" = @p_companyid AND \"TenantId\" = @p_tenantid", con);
            cmd.Parameters.Add(new NpgsqlParameter("p_tableid", NpgsqlDbType.Integer) { Value = id });
            cmd.Parameters.Add(new NpgsqlParameter("p_companyid", NpgsqlDbType.Uuid) { Value = GetCompanyId() });
            cmd.Parameters.Add(new NpgsqlParameter("p_tenantid", NpgsqlDbType.Uuid) { Value = GetTenantId() });

            cmd.ExecuteNonQuery();

            return RedirectToPage("/Table_Master");
        }

        public class TableMaster
        {
            public int TableId { get; set; }
            public string TableName { get; set; }
            public int NoOfChairs { get; set; }
            public Guid CompanyId { get; set; }
            public Guid TenantId { get; set; }
        }
    }
}
