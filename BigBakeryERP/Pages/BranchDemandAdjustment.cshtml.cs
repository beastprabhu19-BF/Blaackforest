using BigBakeryERP.Api.Models;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using BigBakeryERP.Services.ERP;
using BigBakeryERP.Services;
using Npgsql;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class BranchDemandAdjustmentModel : PageModel
    {
        private readonly ILogger<BranchDemandAdjustmentModel> _logger;
        private readonly IConfiguration _configuration;
        private readonly string _connectionString;
        private readonly ITenantAccessor _tenantAccessor;

        public BranchDemandAdjustmentModel(ILogger<BranchDemandAdjustmentModel> logger, IConfiguration configuration, ITenantAccessor tenantAccessor)
        {
            _logger = logger;
            _configuration = configuration;
            _connectionString = _configuration.GetConnectionString("MainDb");
            _tenantAccessor = tenantAccessor;
        }

        private Guid GetTenantId() => _tenantAccessor.Current?.Id ?? Guid.Empty;

        [BindProperty]
        public BranchDemandInput Input { get; set; } = new BranchDemandInput();

        [BindProperty]
        public List<BranchDemandGridItem> GridItems { get; set; } = new();

        public List<ProductLookupItem> AvailableItems { get; set; } = new();
        public List<DemandAuditLog> AuditLogs { get; set; } = new();

        public decimal TotalDefaultQty => GridItems.Where(x => !x.IsRemoved).Sum(x => x.DefaultQty);
        public decimal TotalAdjustedQty => GridItems.Where(x => !x.IsRemoved).Sum(x => x.AdjustedQty);
        public decimal NetDifference => TotalAdjustedQty - TotalDefaultQty;

        private async Task InitializeSchemaAsync()
        {
            try {
                using(var con = new NpgsqlConnection(_connectionString)) {
                    await con.OpenAsync();
                    var sql = @"
                        CREATE TABLE IF NOT EXISTS ""BranchDemand_Header"" (
                            ""DemandId"" SERIAL PRIMARY KEY,
                            ""BranchId"" UUID NOT NULL,
                            ""TemplateId"" INT NULL,
                            ""TemplateVersion"" DECIMAL(5,1) NULL,
                            ""IndentDate"" DATE NOT NULL,
                            ""RequiredDeliveryDate"" DATE NOT NULL,
                            ""Status"" VARCHAR(50) NOT NULL DEFAULT 'Draft',
                            ""TotalDefaultQty"" DECIMAL(12,2) DEFAULT 0,
                            ""TotalAdjustedQty"" DECIMAL(12,2) DEFAULT 0,
                            ""CreatedBy"" UUID,
                            ""CreatedDate"" TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
                            ""ModifiedBy"" UUID,
                            ""ModifiedDate"" TIMESTAMP
                        );

                        CREATE TABLE IF NOT EXISTS ""BranchDemand_Detail"" (
                            ""DetailId"" SERIAL PRIMARY KEY,
                            ""DemandId"" INT REFERENCES ""BranchDemand_Header""(""DemandId"") ON DELETE CASCADE,
                            ""ItemId"" INT NOT NULL,
                            ""DefaultQty"" DECIMAL(12,2) NOT NULL DEFAULT 0,
                            ""MinQty"" DECIMAL(12,2) NOT NULL DEFAULT 0,
                            ""MaxQty"" DECIMAL(12,2) NOT NULL DEFAULT 0,
                            ""AdjustedQty"" DECIMAL(12,2) NOT NULL DEFAULT 0,
                            ""Remarks"" VARCHAR(500) NULL,
                            ""IsRemoved"" BOOLEAN DEFAULT FALSE
                        );

                        CREATE TABLE IF NOT EXISTS ""BranchDemand_AuditLog"" (
                            ""LogId"" SERIAL PRIMARY KEY,
                            ""DemandId"" INT NOT NULL,
                            ""ActionDate"" TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
                            ""ActionBy"" UUID,
                            ""ActionType"" VARCHAR(100),
                            ""Remarks"" TEXT
                        );
                    ";
                    using(var cmd = new NpgsqlCommand(sql, con)) await cmd.ExecuteNonQueryAsync();
                }
            } catch(Exception ex) { _logger.LogError(ex, "Branch Demand Schema Init failed"); }
        }

        public async Task<IActionResult> OnGetAsync()
        {
            await InitializeSchemaAsync();
            
            // Derive identity from session
            Guid currentUserId = Guid.TryParse(User.FindFirst("UserId")?.Value, out var uid) ? uid : Guid.Empty;
            
            Guid currentBranchId = GetTenantId();
            if (currentBranchId == Guid.Empty)
            {
                ModelState.AddModelError("", "Unable to determine your Branch ID. Please ensure you are logged in and your branch is configured.");
                return Page();
            }

            Input.IndentDate = DateTime.Today;
            await LoadAvailableItemsAsync();

            try {
                using (var conn = new NpgsqlConnection(_connectionString))
                {
                    await conn.OpenAsync();
                    
                    // 1. Check if an active demand already exists for today & this branch
                    string checkSql = @"SELECT ""DemandId"", ""TemplateId"", ""TemplateVersion"", ""RequiredDeliveryDate"", ""Status"", ""ModifiedDate"" 
                                        FROM ""BranchDemand_Header"" 
                                        WHERE ""IndentDate"" = @date AND ""BranchId"" = @bid 
                                        ORDER BY ""DemandId"" DESC LIMIT 1";
                    
                    int existingDemandId = 0;
                    using (var cmd = new NpgsqlCommand(checkSql, conn))
                    {
                        cmd.Parameters.AddWithValue("date", Input.IndentDate);
                        cmd.Parameters.AddWithValue("bid", currentBranchId);
                        using (var reader = await cmd.ExecuteReaderAsync())
                        {
                            if (await reader.ReadAsync())
                            {
                                existingDemandId = reader.GetInt32(0);
                                Input.DemandId = existingDemandId;
                                Input.TemplateId = reader.IsDBNull(1) ? 0 : reader.GetInt32(1);
                                Input.TemplateVersion = reader.IsDBNull(2) ? 1.0m : reader.GetDecimal(2);
                                Input.RequiredDeliveryDate = reader.GetDateTime(3);
                                Input.Status = reader.GetString(4);
                                Input.LastUpdatedDate = reader.IsDBNull(5) ? DateTime.Now : reader.GetDateTime(5);
                            }
                        }
                    }

                    if (existingDemandId > 0)
                    {
                        // Load Existing Branch Draft or Submitted record
                        await LoadTemplateHeaderInfo(Input.TemplateId, conn);
                        await LoadExistingDemandDetails(existingDemandId, conn);
                        await LoadAuditLogs(existingDemandId, conn);
                    }
                    else
                    {
                        // 2. Discover Central Template mapped to this branch
                        string tplFindSql = @"
                            SELECT h.""TemplateId"", h.""VersionNo"", h.""TemplateName""
                            FROM ""DemandTemplate_Branch_Map"" m
                            JOIN ""DemandTemplate_Header"" h ON m.""TemplateId"" = h.""TemplateId""
                            WHERE m.""BranchId"" = @bid AND m.""IsActive"" = true AND h.""Status"" = 'Locked'
                            ORDER BY h.""EffectiveFrom"" DESC LIMIT 1";
                        
                        using (var cmd = new NpgsqlCommand(tplFindSql, conn))
                        {
                            // If branch has no map, we fallback entirely. Since dev data is incomplete, we query the FIRST Locked form globally if direct branch match fails.
                            cmd.Parameters.AddWithValue("bid", currentBranchId);
                            using (var reader = await cmd.ExecuteReaderAsync())
                            {
                                if (await reader.ReadAsync())
                                {
                                    Input.TemplateId = reader.GetInt32(0);
                                    Input.TemplateVersion = reader.GetDecimal(1);
                                    Input.TemplateName = reader.GetString(2);
                                }
                            }
                        }
                        
                        // Failover for developer demo if map isn't configured
                        if(Input.TemplateId == 0) {
                            string fallSql = @"SELECT ""TemplateId"", ""VersionNo"", ""TemplateName"" FROM ""DemandTemplate_Header"" WHERE ""Status"" = 'Locked' ORDER BY ""TemplateId"" DESC LIMIT 1";
                            using(var cmd = new NpgsqlCommand(fallSql, conn))
                            using (var reader = await cmd.ExecuteReaderAsync()) {
                                if(await reader.ReadAsync()) {
                                    Input.TemplateId = reader.GetInt32(0);
                                    Input.TemplateVersion = reader.GetDecimal(1);
                                    Input.TemplateName = reader.GetString(2);
                                }
                            }
                        }

                        Input.Status = "Draft";
                        Input.RequiredDeliveryDate = DateTime.Today.AddDays(1);
                        Input.LastUpdatedDate = DateTime.Now;
                        
                        // Seed Grid with locked Template rules
                        if (Input.TemplateId > 0)
                        {
                            await LoadTemplateDetailsAsSeed(Input.TemplateId, conn);
                        }
                        
                        AuditLogs.Add(new DemandAuditLog { ActionDate = DateTime.Now, ActionType = "Template Assigned", Remarks = $"System auto-loaded central configuration {Input.TemplateName}.", ActionBy = "System Engine" });
                    }
                }
            } catch (Exception ex) {
                _logger.LogError(ex, "Failed loading branch demand context");
            }
            
            Input.BranchName = "Downtown Main Branch"; // Masked local name
            return Page();
        }

        private async Task LoadTemplateHeaderInfo(int templateId, NpgsqlConnection conn)
        {
            if (templateId <= 0) return;
            string sql = @"SELECT ""TemplateName"" FROM ""DemandTemplate_Header"" WHERE ""TemplateId"" = @id";
            using(var cmd = new NpgsqlCommand(sql, conn)) {
                cmd.Parameters.AddWithValue("id", templateId);
                var res = await cmd.ExecuteScalarAsync();
                if (res != null) Input.TemplateName = res.ToString();
            }
        }

        private async Task LoadExistingDemandDetails(int demandId, NpgsqlConnection conn)
        {
            GridItems.Clear();
            string sql = @"
                SELECT d.""ItemId"", i.itemname, COALESCE(c.category, 'General'), 
                       d.""DefaultQty"", d.""MinQty"", d.""MaxQty"", d.""AdjustedQty"", d.""Remarks"", d.""IsRemoved""
                FROM ""BranchDemand_Detail"" d
                JOIN tblitems i ON d.""ItemId"" = i.itemid
                LEFT JOIN tblcategory c ON i.categoryid = c.categoryid
                WHERE d.""DemandId"" = @did
                ORDER BY i.itemname";
            using (var cmd = new NpgsqlCommand(sql, conn))
            {
                cmd.Parameters.AddWithValue("did", demandId);
                using (var reader = await cmd.ExecuteReaderAsync())
                {
                    while (await reader.ReadAsync())
                    {
                        GridItems.Add(new BranchDemandGridItem {
                            ItemId = reader.GetInt32(0),
                            Name = reader.GetString(1),
                            Category = reader.GetString(2),
                            Uom = "PCS",
                            DefaultQty = reader.GetDecimal(3),
                            MinQty = reader.GetDecimal(4),
                            MaxQty = reader.GetDecimal(5),
                            AdjustedQty = reader.GetDecimal(6),
                            Remarks = reader.IsDBNull(7) ? "" : reader.GetString(7),
                            IsRemoved = reader.GetBoolean(8)
                        });
                    }
                }
            }
        }

        private async Task LoadTemplateDetailsAsSeed(int templateId, NpgsqlConnection conn)
        {
            GridItems.Clear();
            string sql = @"
                SELECT d.""ItemId"", i.itemname, COALESCE(c.category, 'General'), 
                       d.""DefaultQty"", d.""MinQty"", d.""MaxQty"", d.""BufferPercent"", d.""IsActive""
                FROM ""DemandTemplate_Detail"" d
                JOIN tblitems i ON d.""ItemId"" = i.itemid
                LEFT JOIN tblcategory c ON i.categoryid = c.categoryid
                WHERE d.""TemplateId"" = @id AND d.""IsActive"" = true";
            using (var cmd = new NpgsqlCommand(sql, conn))
            {
                cmd.Parameters.AddWithValue("id", templateId);
                using (var reader = await cmd.ExecuteReaderAsync())
                {
                    while (await reader.ReadAsync())
                    {
                        var defMatchQty = reader.GetDecimal(3);
                        var bufPct = reader.GetDecimal(6);
                        var finalDef = Math.Round(defMatchQty + (defMatchQty * (bufPct / 100m)), 2);

                        GridItems.Add(new BranchDemandGridItem {
                            ItemId = reader.GetInt32(0),
                            Name = reader.GetString(1),
                            Category = reader.GetString(2),
                            Uom = "PCS",
                            DefaultQty = finalDef,
                            AdjustedQty = finalDef, // Default pre-fill starts equal to template
                            MinQty = reader.GetDecimal(4),
                            MaxQty = reader.GetDecimal(5),
                            Remarks = "",
                            IsRemoved = false
                        });
                    }
                }
            }
        }

        private async Task LoadAvailableItemsAsync()
        {
            AvailableItems.Clear();
            try {
                using (var conn = new NpgsqlConnection(_connectionString))
                {
                    await conn.OpenAsync();
                    string sql = @"
                        SELECT i.itemid, i.itemname, COALESCE(c.category, 'General') 
                        FROM tblitems i 
                        LEFT JOIN tblcategory c ON i.categoryid = c.categoryid 
                        LIMIT 1000";
                    using (var cmd = new NpgsqlCommand(sql, conn))
                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            AvailableItems.Add(new ProductLookupItem { Id = reader.GetInt32(0), Name = reader.GetString(1), Category = reader.GetString(2) });
                        }
                    }
                }
            } catch { } 
        }

        private async Task LoadAuditLogs(int demandId, NpgsqlConnection conn)
        {
            AuditLogs.Clear();
            string sql = @"SELECT ""ActionDate"", ""ActionType"", ""Remarks"" FROM ""BranchDemand_AuditLog"" WHERE ""DemandId"" = @did ORDER BY ""ActionDate"" DESC";
            using (var cmd = new NpgsqlCommand(sql, conn))
            {
                cmd.Parameters.AddWithValue("did", demandId);
                using(var reader = await cmd.ExecuteReaderAsync())
                {
                    while(await reader.ReadAsync())
                    {
                        AuditLogs.Add(new DemandAuditLog {
                            ActionDate = reader.GetDateTime(0),
                            ActionType = reader.GetString(1),
                            Remarks = reader.IsDBNull(2) ? "" : reader.GetString(2),
                            ActionBy = "Branch User" // normally parsed via User Claim mapping
                        });
                    }
                }
            }
        }


        public async Task<IActionResult> OnPostAsync(string handlerType)
        {
            Guid currentUserId = Guid.TryParse(User.FindFirst("UserId")?.Value, out var uid) ? uid : Guid.Empty;
            Guid currentBranchId = GetTenantId();
            if (currentBranchId == Guid.Empty)
            {
                ModelState.AddModelError("", "Unable to determine your Branch ID.");
                return await OnGetAsync();
            }

            string nextStatus = Input.Status ?? "Draft";
            if (handlerType == "Submit") nextStatus = "Submitted";
            if (Input.Status == "Approved")
            {
                ModelState.AddModelError("", "Cannot modify an Approved central demand indent.");
                return await OnGetAsync();
            }
            if (Input.Status == "Submitted" && handlerType != "Submit")
            {
                ModelState.AddModelError("", "Demand already locked under submission review.");
                return await OnGetAsync();
            }

            // Validations
            if (GridItems != null)
            {
                foreach(var item in GridItems)
                {
                    if (!item.IsRemoved && item.MaxQty > 0 && item.AdjustedQty > item.MaxQty)
                    {
                        ModelState.AddModelError("", $"Limits Violated: {item.Name} adjusted quantity exceeds Max Allowable ({item.MaxQty}).");
                        return await OnGetAsync();
                    }
                    if (!item.IsRemoved && item.MinQty > 0 && item.AdjustedQty < item.MinQty)
                    {
                        ModelState.AddModelError("", $"Limits Violated: {item.Name} adjusted quantity violating Min Guarantee ({item.MinQty}).");
                        return await OnGetAsync();
                    }
                }
            }

            using (var conn = new NpgsqlConnection(_connectionString))
            {
                await conn.OpenAsync();
                using (var trans = await conn.BeginTransactionAsync())
                {
                    try
                    {
                        int dId = Input.DemandId;
                        if (dId == 0)
                        {
                            // Create Header
                            string hIns = @"
                                INSERT INTO ""BranchDemand_Header"" (""BranchId"", ""TemplateId"", ""TemplateVersion"", ""IndentDate"", ""RequiredDeliveryDate"", ""Status"", ""CreatedBy"")
                                VALUES (@bid, @tid, @ver, @indDt, @reqDt, @stat, @uid) RETURNING ""DemandId""";
                            using(var cmd = new NpgsqlCommand(hIns, conn, trans)) {
                                cmd.Parameters.AddWithValue("bid", currentBranchId);
                                cmd.Parameters.AddWithValue("tid", Input.TemplateId == 0 ? (object)DBNull.Value : Input.TemplateId);
                                cmd.Parameters.AddWithValue("ver", Input.TemplateVersion);
                                cmd.Parameters.AddWithValue("indDt", DateTime.Today);
                                cmd.Parameters.AddWithValue("reqDt", Input.RequiredDeliveryDate);
                                cmd.Parameters.AddWithValue("stat", nextStatus);
                                cmd.Parameters.AddWithValue("uid", currentUserId == Guid.Empty ? (object)DBNull.Value : currentUserId);
                                dId = (int)await cmd.ExecuteScalarAsync();
                            }
                        }
                        else
                        {
                            // Update Header
                            string hUpd = @"
                                UPDATE ""BranchDemand_Header"" SET ""RequiredDeliveryDate"" = @reqDt, ""Status"" = @stat, ""ModifiedBy"" = @uid, ""ModifiedDate"" = CURRENT_TIMESTAMP
                                WHERE ""DemandId"" = @did";
                            using(var cmd = new NpgsqlCommand(hUpd, conn, trans)) {
                                cmd.Parameters.AddWithValue("reqDt", Input.RequiredDeliveryDate);
                                cmd.Parameters.AddWithValue("stat", nextStatus);
                                cmd.Parameters.AddWithValue("uid", currentUserId == Guid.Empty ? (object)DBNull.Value : currentUserId);
                                cmd.Parameters.AddWithValue("did", dId);
                                await cmd.ExecuteNonQueryAsync();
                            }
                        }

                        // Wipe Details and Re-write (Clean sync pattern)
                        string clrDetails = @"DELETE FROM ""BranchDemand_Detail"" WHERE ""DemandId"" = @did";
                        using(var cmd = new NpgsqlCommand(clrDetails, conn, trans)) {
                            cmd.Parameters.AddWithValue("did", dId);
                            await cmd.ExecuteNonQueryAsync();
                        }

                        if (GridItems != null)
                        {
                            decimal totDef = 0, totAdj = 0;
                            string dIns = @"
                                INSERT INTO ""BranchDemand_Detail"" (""DemandId"", ""ItemId"", ""DefaultQty"", ""MinQty"", ""MaxQty"", ""AdjustedQty"", ""Remarks"", ""IsRemoved"")
                                VALUES (@did, @iid, @def, @min, @max, @adj, @rem, @rmv)";
                            foreach(var g in GridItems)
                            {
                                if(!g.IsRemoved) { totDef += g.DefaultQty; totAdj += g.AdjustedQty; }

                                using(var cmd = new NpgsqlCommand(dIns, conn, trans)) {
                                    cmd.Parameters.AddWithValue("did", dId);
                                    cmd.Parameters.AddWithValue("iid", g.ItemId);
                                    cmd.Parameters.AddWithValue("def", g.DefaultQty);
                                    cmd.Parameters.AddWithValue("min", g.MinQty);
                                    cmd.Parameters.AddWithValue("max", g.MaxQty);
                                    cmd.Parameters.AddWithValue("adj", g.AdjustedQty);
                                    cmd.Parameters.AddWithValue("rem", string.IsNullOrWhiteSpace(g.Remarks) ? (object)DBNull.Value : g.Remarks);
                                    cmd.Parameters.AddWithValue("rmv", g.IsRemoved);
                                    await cmd.ExecuteNonQueryAsync();
                                }
                            }

                            // Update Header Totals
                            string totUpd = @"UPDATE ""BranchDemand_Header"" SET ""TotalDefaultQty"" = @td, ""TotalAdjustedQty"" = @ta WHERE ""DemandId"" = @did";
                            using(var cmd = new NpgsqlCommand(totUpd, conn, trans)) {
                                cmd.Parameters.AddWithValue("td", totDef);
                                cmd.Parameters.AddWithValue("ta", totAdj);
                                cmd.Parameters.AddWithValue("did", dId);
                                await cmd.ExecuteNonQueryAsync();
                            }
                        }

                        // Audit Log Hook
                        string actionDesc = handlerType == "Submit" ? "Locked & Submitted Adjusted Demand for Central Review." : "Saved draft revisions locally.";
                        string audSql = @"INSERT INTO ""BranchDemand_AuditLog"" (""DemandId"", ""ActionBy"", ""ActionType"", ""Remarks"") VALUES (@did, @uid, @typ, @rem)";
                        using(var cmd = new NpgsqlCommand(audSql, conn, trans)) {
                            cmd.Parameters.AddWithValue("did", dId);
                            cmd.Parameters.AddWithValue("uid", currentUserId == Guid.Empty ? (object)DBNull.Value : currentUserId);
                            cmd.Parameters.AddWithValue("typ", handlerType == "Submit" ? "Submitted" : "Draft Saved");
                            cmd.Parameters.AddWithValue("rem", actionDesc);
                            await cmd.ExecuteNonQueryAsync();
                        }

                        await trans.CommitAsync();
                        TempData["SuccessMsg"] = handlerType == "Submit" ? "Demand Indent successfully dispatched for Super Admin approval." : "Local Draft securely saved.";
                        return RedirectToPage();
                    }
                    catch (Exception ex)
                    {
                        await trans.RollbackAsync();
                        _logger.LogError(ex, "Failed resolving Branch Demand Request POST.");
                        ModelState.AddModelError("", "Database Sync Constraint Error: Could not save adjustments.");
                        return await OnGetAsync();
                    }
                }
            }
        }

        // View Models
        public class BranchDemandInput {
            public int DemandId { get; set; }
            public int TemplateId { get; set; }
            public string TemplateName { get; set; }
            public decimal TemplateVersion { get; set; }
            public DateTime IndentDate { get; set; }
            public DateTime RequiredDeliveryDate { get; set; }
            public string Status { get; set; } = "Draft";
            public string BranchName { get; set; }
            public DateTime LastUpdatedDate { get; set; }
        }

        public class BranchDemandGridItem {
            public int ItemId { get; set; }
            public string? Category { get; set; }
            public string? Name { get; set; }
            public string? Uom { get; set; }
            public decimal DefaultQty { get; set; }
            public decimal MinQty { get; set; }
            public decimal MaxQty { get; set; }
            public decimal AdjustedQty { get; set; }
            public string? Remarks { get; set; }
            public bool IsRemoved { get; set; }
        }

        public class ProductLookupItem {
            public int Id { get; set; }
            public string Name { get; set; }
            public string Category { get; set; }
        }

        public class DemandAuditLog {
            public DateTime ActionDate { get; set; }
            public string ActionType { get; set; }
            public string Remarks { get; set; }
            public string ActionBy { get; set; }
        }
    }
}
