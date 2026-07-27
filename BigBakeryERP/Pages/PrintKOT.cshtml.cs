using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using BigBakeryERP.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Distributed;
using System.Linq;

namespace BigBakeryERP.Pages
{
    public class KOTItem
    {
        public string ItemName { get; set; } = string.Empty;
        public decimal Quantity { get; set; }
        public bool IsCancelled { get; set; }
        public string? CookingInstruction { get; set; }
    }

    public class PrintKOTModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<PrintKOTModel> _logger;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly RedisCacheService _cache;
        private readonly IDistributedCache _distCache;

        public PrintKOTModel(IConfiguration configuration, ILogger<PrintKOTModel> logger, ITenantAccessor tenantAccessor, RedisCacheService cache, IDistributedCache distCache)
        {
            _conn = configuration.GetConnectionString("MainDb")
                ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger;
            _tenantAccessor = tenantAccessor;
            _cache = cache;
            _distCache = distCache;
        }

        [BindProperty(SupportsGet = true)]
        public int? TableId { get; set; }

        [BindProperty(SupportsGet = true)]
        public string? TableName { get; set; }

        [BindProperty(SupportsGet = true)]
        public int? KOTNo { get; set; }

        [BindProperty(SupportsGet = true)]
        public string? CompanyId { get; set; }

        [BindProperty(SupportsGet = true)]
        public string? TenantId { get; set; }

        public List<KOTItem> KOTItems { get; set; } = new List<KOTItem>();
        public BranchMaster? Branch { get; set; }
        public SubCompany? SubCompany { get; set; }
        public DateTime PrintDateTime { get; set; }
        [BindProperty(SupportsGet = true)]
        public string? Attender { get; set; }

        public async Task<IActionResult> OnGetAsync()
        {
            if (TableId == null)
            {
                _logger.LogWarning("TableId is null in PrintKOT.OnGetAsync.");
                return NotFound("Table ID is required.");
            }

            Guid tenantId = Guid.Empty;
            Guid companyId = Guid.Empty;

            // Prefer query params (used by KOTAPP which has no session)
            if (!string.IsNullOrEmpty(TenantId) && Guid.TryParse(TenantId, out var tIdFromQuery))
                tenantId = tIdFromQuery;
            if (!string.IsNullOrEmpty(CompanyId) && Guid.TryParse(CompanyId, out var cIdFromQuery))
                companyId = cIdFromQuery;

            // Fallback to session/claims if query params not provided
            if (tenantId == Guid.Empty || companyId == Guid.Empty)
            {
                var tenant = _tenantAccessor.Current;
                if (tenant != null)
                {
                    tenantId = tenant.Id;
                    companyId = tenant.CompanyId;
                }
            }

            // Fallback to User claims
            if (tenantId == Guid.Empty || companyId == Guid.Empty)
            {
                var claimTenant = User.FindFirst("TenantId")?.Value;
                var claimCompany = User.FindFirst("CompanyId")?.Value;
                if (!string.IsNullOrEmpty(claimTenant)) Guid.TryParse(claimTenant, out tenantId);
                if (!string.IsNullOrEmpty(claimCompany)) Guid.TryParse(claimCompany, out companyId);
            }

            PrintDateTime = DateTime.Now;

            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();

            // Fetch Branch Details (using tenantId)
            if (tenantId != Guid.Empty)
            {
                const string branchSql = @"SELECT ""TenantId"", ""BranchName"", ""Address"" FROM ""tblbranchmaster"" WHERE ""TenantId"" = @TenantId LIMIT 1";
                await using (var branchCmd = new NpgsqlCommand(branchSql, con))
                {
                    branchCmd.Parameters.AddWithValue("@TenantId", tenantId);
                    await using var branchReader = await branchCmd.ExecuteReaderAsync();
                    if (await branchReader.ReadAsync())
                    {
                        Branch = new BranchMaster
                        {
                            TenantId = branchReader.GetGuid(branchReader.GetOrdinal("TenantId")),
                            BranchName = branchReader.IsDBNull(branchReader.GetOrdinal("BranchName")) ? "" : branchReader.GetString(branchReader.GetOrdinal("BranchName")),
                            Address = branchReader.IsDBNull(branchReader.GetOrdinal("Address")) ? "" : branchReader.GetString(branchReader.GetOrdinal("Address"))
                        };
                    }
                }
            }

            // Fetch SubCompany Details (using companyId)
            if (companyId != Guid.Empty)
            {
                const string subCompanySql = @"SELECT ""CompanyName"" FROM ""tblsubcompany"" WHERE ""CompanyId"" = @CompanyId LIMIT 1";
                await using (var subCompanyCmd = new NpgsqlCommand(subCompanySql, con))
                {
                    subCompanyCmd.Parameters.AddWithValue("@CompanyId", companyId);
                    await using var subCompanyReader = await subCompanyCmd.ExecuteReaderAsync();
                    if (await subCompanyReader.ReadAsync())
                    {
                        SubCompany = new SubCompany
                        {
                            CompanyName = subCompanyReader.IsDBNull(0) ? null : subCompanyReader.GetString(0)
                        };
                    }
                }
            }

            // Fetch Items - Try Redis first
            if (TableId.HasValue)
            {
                string redisKey = $"kot:table:{TableId}";
                var rawJson = await _distCache.GetStringAsync(redisKey);

                if (!string.IsNullOrEmpty(rawJson))
                {
                    try
                    {
                        var options = new System.Text.Json.JsonSerializerOptions
                        {
                            PropertyNameCaseInsensitive = true
                        };
                        var items = System.Text.Json.JsonSerializer.Deserialize<List<LocalKOTItemDto>>(rawJson, options);

                        if (items != null)
                        {
                            IEnumerable<LocalKOTItemDto> filteredItems = items;
                            if (KOTNo.HasValue && KOTNo.Value > 0)
                            {
                                filteredItems = items.Where(x => x.KotNo == KOTNo.Value);
                                // If filtering by KotNo returns nothing, show all items (KotNo may not be set)
                                if (!filteredItems.Any())
                                    filteredItems = items;
                            }

                            KOTItems = filteredItems.Select(x => new KOTItem
                            {
                                ItemName = x.ItemName,
                                Quantity = x.Qty,
                                IsCancelled = x.IsCancelled,
                                CookingInstruction = x.CookingInstruction
                            }).ToList();

                            // Try to get attender from any item if available (LocalKOTItemDto doesn't have it yet but let's be safe)
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Failed to deserialize KOT items from Redis in PrintKOT");
                    }
                }

                // Fallback: Fetch from DB using tbltranssales if Redis has no items
                if (!KOTItems.Any() && companyId != Guid.Empty)
                {
                    try
                    {
                        const string itemsSql = @"
                            SELECT i.itemname, t.quantity, t.iscancelled, s.ordertakenby
                            FROM public.tbltranssales t
                            JOIN public.tblitems i ON t.itemid = i.itemid
                            JOIN public.tblsales s ON t.salesid = s.salesid
                            WHERE s.""CompanyId"" = @CID
                              AND s.billno = @KOTNo
                              AND s.cancelstatus = false
                            ORDER BY t.transid";

                        await using var itemCmd = new NpgsqlCommand(itemsSql, con);
                        itemCmd.Parameters.AddWithValue("@CID", companyId);
                        itemCmd.Parameters.AddWithValue("@KOTNo", KOTNo?.ToString() ?? "0");
                        await using var itemReader = await itemCmd.ExecuteReaderAsync();
                        bool attenderSet = !string.IsNullOrEmpty(Attender);
                        while (await itemReader.ReadAsync())
                        {
                            if (!attenderSet)
                            {
                                Attender = itemReader.IsDBNull(3) ? "" : itemReader.GetString(3);
                                attenderSet = true;
                            }
                            KOTItems.Add(new KOTItem
                            {
                                ItemName = itemReader.IsDBNull(0) ? "Unknown" : itemReader.GetString(0),
                                Quantity = itemReader.IsDBNull(1) ? 0 : itemReader.GetDecimal(1),
                                IsCancelled = !itemReader.IsDBNull(2) && itemReader.GetBoolean(2)
                            });
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Failed to fetch KOT items from DB fallback in PrintKOT");
                    }
                }
            }

            return Page();
        }

        public class LocalKOTItemDto
        {
            public int ItemId { get; set; }
            public string ItemName { get; set; } = string.Empty;
            public decimal Qty { get; set; }
            public int? KotNo { get; set; }
            public bool IsCancelled { get; set; }
            public string? CookingInstruction { get; set; }
        }
    }
}
