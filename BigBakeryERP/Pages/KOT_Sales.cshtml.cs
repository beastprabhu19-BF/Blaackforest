using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Npgsql;
using NpgsqlTypes;
using Microsoft.AspNetCore.Authorization;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class KOTSalesModel : PageModel
    {
        private readonly IPermissionService _permissionService;
        private readonly string _conn;

        public KOTSalesModel(IPermissionService permissionService, IConfiguration configuration)
        {
            _permissionService = permissionService;
            _conn = configuration.GetConnectionString("MainDb");
        }

        public List<TableItem> TableList { get; set; } = new List<TableItem>();

        [BindProperty]
        public string Mode { get; set; } = "Billing"; // Default to Billing

        public async Task<IActionResult> OnGetAsync()
        {
            // Permission check - using KOT_Sales path
            if (!await _permissionService.CanViewAsync(User, "/KOT_Sales"))
            {
                 return RedirectToPage("/AccessDenied");
            }

            await LoadTablesAsync();
            return Page();
        }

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

        private async Task LoadTablesAsync()
        {
            TableList.Clear();
            try 
            {
                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                using var cmd = new NpgsqlCommand("SELECT tableid, tablename, no_of_chairs FROM tbltable WHERE \"CompanyId\" = @p_companyid AND \"TenantId\" = @p_tenantid ORDER BY tablename", con);
                cmd.Parameters.Add(new NpgsqlParameter("p_companyid", NpgsqlDbType.Uuid) { Value = GetCompanyId() });
                cmd.Parameters.Add(new NpgsqlParameter("p_tenantid", NpgsqlDbType.Uuid) { Value = GetTenantId() });

                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    TableList.Add(new TableItem
                    {
                        TableId = Convert.ToInt32(reader["tableid"]),
                        TableName = reader["tablename"].ToString()
                    });
                }
            }
            catch (Exception)
            {
                // Handle or log error
            }
        }

        public class TableItem
        {
            public int TableId { get; set; }
            public string TableName { get; set; }
        }
    }
}
