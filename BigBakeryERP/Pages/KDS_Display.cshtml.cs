using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BigBakeryERP.Models;
using BigBakeryERP.Services;
using BigBakeryERP.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using Microsoft.AspNetCore.Authorization;
using BigBakeryERP.Pages.Api;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class KDSDisplayModel : PageModel
    {
        private readonly IPermissionService _permissionService;
        private readonly string _conn;
        private readonly ILogger<KDSDisplayModel> _logger;
        private readonly RedisCacheService _cache;

        public KDSDisplayModel(IPermissionService permissionService, IConfiguration configuration, ILogger<KDSDisplayModel> logger, RedisCacheService cache)
        {
            _permissionService = permissionService;
            _conn = configuration.GetConnectionString("MainDb");
            _logger = logger;
            _cache = cache;
        }

        public List<ActiveKOTGroup> ActiveKOTs { get; set; } = new List<ActiveKOTGroup>();

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/KOT_Billing")) // Reusing KOT permission for now
            {
                return RedirectToPage("/AccessDenied");
            }

            await LoadActiveKOTsAsync();
            return Page();
        }

        private async Task LoadActiveKOTsAsync()
        {
            var companyId = GetCompanyId();
            var tenantId = GetTenantId();

            if (companyId == Guid.Empty) return;

            using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            // 1. Get All Tables
            var tables = new List<TableInfo>();
            using (var cmd = new NpgsqlCommand("SELECT tableid, tablename FROM tbltable WHERE \"CompanyId\" = @CID AND \"TenantId\" = @TID ORDER BY tablename", con))
            {
                cmd.Parameters.AddWithValue("CID", companyId);
                cmd.Parameters.AddWithValue("TID", tenantId);
                using (var reader = await cmd.ExecuteReaderAsync())
                {
                    while (await reader.ReadAsync())
                    {
                        tables.Add(new TableInfo { Id = reader.GetInt32(0), Name = reader.GetString(1) });
                    }
                }
            }

            // 2. Check Redis for each table
            foreach (var table in tables)
            {
                string redisKey = $"kot:table:{table.Id}";
                var items = await _cache.GetAsync<List<KOTAppModel.KOTItemDto>>(redisKey);

                if (items != null && items.Any())
                {
                    // Group by KOT Number
                    var groups = items.Where(x => !x.IsCancelled && !x.IsCompleted)
                                     .GroupBy(x => x.KotNo ?? 1)
                                     .Select(g => new ActiveKOTGroup
                                     {
                                         TableId = table.Id,
                                         TableName = table.Name,
                                         KotNo = g.Key,
                                         Items = g.ToList()
                                     }).ToList();

                    ActiveKOTs.AddRange(groups);
                }
            }
            
            // Sort by KotNo or something? 
            ActiveKOTs = ActiveKOTs.OrderBy(x => x.KotNo).ToList();
        }

        public async Task<IActionResult> OnPostCloseKOTAsync(int tableId, int kotNo)
        {
            try
            {
                string redisKey = $"kot:table:{tableId}";
                var items = await _cache.GetAsync<List<KOTAppModel.KOTItemDto>>(redisKey);

                if (items != null)
                {
                    bool updated = false;
                    foreach (var item in items)
                    {
                        if (item.KotNo == kotNo && !item.IsCompleted)
                        {
                            item.IsCompleted = true;
                            updated = true;
                        }
                    }

                    if (updated)
                    {
                        await _cache.SetAsync(redisKey, items, sliding: TimeSpan.FromHours(24));
                    }
                }

                return new JsonResult(new { success = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error closing KOT");
                return new JsonResult(new { success = false, message = ex.Message });
            }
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

        public class TableInfo
        {
            public int Id { get; set; }
            public string Name { get; set; }
        }

        public class ActiveKOTGroup
        {
            public int TableId { get; set; }
            public string TableName { get; set; }
            public int KotNo { get; set; }
            public List<KOTAppModel.KOTItemDto> Items { get; set; }
        }
    }
}
