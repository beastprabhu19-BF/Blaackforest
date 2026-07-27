using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using BigBakeryERP.Services.ERP;
using GovPermissionService = BigBakeryERP.Services.ERP.PermissionService;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class DemandTemplateListModel : PageModel
    {
        private readonly IConfiguration _config;
        private readonly GovPermissionService _permission;
        public List<TmpItem> Items { get; set; } = new();

        public DemandTemplateListModel(IConfiguration config, GovPermissionService permission) {
            _config = config;
            _permission = permission;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            bool isPrivileged = User.IsInRole("Admin") || string.Equals(User.FindFirst("IsSuperAdmin")?.Value, "true", StringComparison.OrdinalIgnoreCase);
            Guid currentUserId = Guid.TryParse(User.FindFirst("UserId")?.Value, out var uid) ? uid : Guid.Empty;
            
            if (!isPrivileged && !await _permission.HasPermissionAsync(currentUserId, "demand_template", "view")) return Forbid();

            try {
                string cs = _config.GetConnectionString("MainDb");
                using(var con = new NpgsqlConnection(cs)) {
                    await con.OpenAsync();
                    
                    // Simple check if table exists
                    bool tableExists = false;
                    using(var checkCmd = new NpgsqlCommand("SELECT EXISTS (SELECT FROM information_schema.tables WHERE table_name = 'DemandTemplate_Header')", con)) {
                        tableExists = (bool)await checkCmd.ExecuteScalarAsync();
                    }

                    if(tableExists) {
                        string sql = "SELECT \"TemplateId\", \"TemplateName\", \"TemplateCode\", \"VersionNo\", \"EffectiveFrom\", \"DayType\", \"Status\" FROM \"DemandTemplate_Header\" ORDER BY \"TemplateId\" DESC";
                        using(var cmd = new NpgsqlCommand(sql,con))
                        using(var rdr = await cmd.ExecuteReaderAsync()) {
                            while(await rdr.ReadAsync()) {
                                Items.Add(new TmpItem {
                                    Id = rdr.GetInt32(0),
                                    Name = rdr.GetString(1),
                                    Code = rdr.GetString(2),
                                    Version = rdr.GetDecimal(3).ToString("0.0"),
                                    EffectiveFrom = rdr.GetDateTime(4),
                                    DayType = rdr.GetString(5),
                                    Status = rdr.GetString(6)
                                });
                            }
                        }
                    }
                }
            } catch { 
                // DB schema might need a page reload to trigger via the master creation initially 
            }
            return Page();
        }

        public class TmpItem {
            public int Id { get; set; }
            public string Name { get; set; }
            public string Code { get; set; }
            public string Version { get; set; }
            public DateTime EffectiveFrom { get; set; }
            public string DayType { get; set; }
            public string Status { get; set; }
        }
    }
}
