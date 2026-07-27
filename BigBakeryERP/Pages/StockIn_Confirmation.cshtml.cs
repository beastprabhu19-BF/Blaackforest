using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Microsoft.AspNetCore.Mvc.Rendering;
using BigBakeryERP.Api.Services;

using BigBakeryERP.Services.ERP;
using GovPermissionService = BigBakeryERP.Services.ERP.PermissionService;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class StockIn_ConfirmationModel : PageModel
    {
        private readonly ILogger<StockIn_ConfirmationModel> _logger;
        private readonly IConfiguration _configuration;
        private readonly string _connectionString;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly GovPermissionService _permission;

        public StockIn_ConfirmationModel(ILogger<StockIn_ConfirmationModel> logger, IConfiguration configuration, ITenantAccessor tenantAccessor, GovPermissionService permission)
        {
            _logger = logger;
            _configuration = configuration;
            _connectionString = _configuration.GetConnectionString("MainDb");
            _tenantAccessor = tenantAccessor;
            _permission = permission;
        }

        // --- View Models ---
        public List<SelectListItem> PendingDispatches { get; set; } = new List<SelectListItem>();
        
        [BindProperty(SupportsGet = true)]
        public int SelectedDispatchId { get; set; }

        public DispatchHeaderInfo DispatchHeader { get; set; } = new DispatchHeaderInfo();
        public List<DispatchItemDetail> Items { get; set; } = new List<DispatchItemDetail>();

        // --- Page Handlers ---

        public async Task OnGetAsync()
        {
            await LoadPendingDispatches();

            if (SelectedDispatchId > 0)
            {
                await LoadDispatchDetails(SelectedDispatchId);
            }
        }

        private async Task LoadPendingDispatches()
        {
            var tenantId = _tenantAccessor.Current?.Id;
            if (tenantId == null) return;

            using (var conn = new NpgsqlConnection(_connectionString))
            {
                await conn.OpenAsync();

                // Filter by branch: Find dispatches mapped to demands from THIS branch
                string sql = @"
                    SELECT DISTINCT h.DispatchId, h.DispatchNo 
                    FROM Dispatch_Header h 
                    JOIN BranchDemand_Dispatch_Map m ON h.DispatchId = m.DispatchId
                    JOIN BranchDemand_Header d ON m.DemandId = d.DemandId
                    WHERE h.Status = 'Dispatched' AND d.BranchId = @bid
                    ORDER BY h.DispatchId DESC";

                using (var cmd = new NpgsqlCommand(sql, conn))
                {
                    cmd.Parameters.AddWithValue("bid", tenantId);
                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            PendingDispatches.Add(new SelectListItem
                            {
                                Value = reader.GetInt32(0).ToString(),
                                Text = reader.GetString(1)
                            });
                        }
                    }
                }
            }
        }

        private async Task LoadDispatchDetails(int dispatchId)
        {
            using (var conn = new NpgsqlConnection(_connectionString))
            {
                await conn.OpenAsync();

                // 1. Load Header
                string headerSql = @"
                    SELECT h.DispatchId, h.DispatchNo, h.VehicleNo, h.CreatedDate, h.Status,
                           b.""BranchName"", d.IndentNo
                    FROM Dispatch_Header h
                    JOIN BranchDemand_Dispatch_Map m ON h.DispatchId = m.DispatchId
                    JOIN BranchDemand_Header d ON m.DemandId = d.DemandId
                    JOIN tblbranchmaster b ON d.BranchId = b.""TenantId""
                    WHERE h.DispatchId = @id LIMIT 1";

                using (var cmd = new NpgsqlCommand(headerSql, conn))
                {
                    cmd.Parameters.AddWithValue("id", dispatchId);
                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        if (await reader.ReadAsync())
                        {
                            DispatchHeader = new DispatchHeaderInfo
                            {
                                DispatchNo = reader.GetString(reader.GetOrdinal("DispatchNo")),
                                DispatchDate = reader.GetDateTime(reader.GetOrdinal("CreatedDate")),
                                VehicleNo = reader.IsDBNull(reader.GetOrdinal("VehicleNo")) ? "" : reader.GetString(reader.GetOrdinal("VehicleNo")),
                                BranchName = reader.GetString(reader.GetOrdinal("BranchName")),
                                IndentNo = reader.IsDBNull(reader.GetOrdinal("IndentNo")) ? "" : reader.GetString(reader.GetOrdinal("IndentNo")),
                                Status = reader.GetString(reader.GetOrdinal("Status"))
                            };
                        }
                    }
                }

                // 2. Load Items
                string itemSql = @"
                    SELECT m.ItemId, i.itemname, c.""category"" as CategoryName, i.uom,
                           m.DispatchedQty, det.ApprovedQty
                    FROM BranchDemand_Dispatch_Map m
                    JOIN tblitems i ON m.ItemId = i.itemid
                    JOIN tblcategory c ON i.categoryid = c.""categoryid""
                    JOIN BranchDemand_Detail det ON m.DemandId = det.DemandId AND m.ItemId = det.ItemId
                    WHERE m.DispatchId = @id";

                using (var cmd = new NpgsqlCommand(itemSql, conn))
                {
                    cmd.Parameters.AddWithValue("id", dispatchId);
                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            Items.Add(new DispatchItemDetail
                            {
                                ItemId = reader.GetInt32(reader.GetOrdinal("ItemId")),
                                Category = reader.GetString(reader.GetOrdinal("CategoryName")),
                                Name = reader.GetString(reader.GetOrdinal("itemname")),
                                Uom = reader.IsDBNull(reader.GetOrdinal("uom")) ? "Pcs" : reader.GetString(reader.GetOrdinal("uom")),
                                ApprovedQty = reader.GetDecimal(reader.GetOrdinal("ApprovedQty")),
                                DispatchedQty = reader.GetDecimal(reader.GetOrdinal("DispatchedQty")),
                                ReceivedQty = reader.GetDecimal(reader.GetOrdinal("DispatchedQty")) // Default to Dispatched
                            });
                        }
                    }
                }
            }
        }

        public async Task<IActionResult> OnPostConfirmAsync(int dispatchId, List<DispatchItemDetail> items)
        {
            var tenantId = _tenantAccessor.Current?.Id;
            if (tenantId == null) return RedirectToPage("/Login");

            Guid currentUserId = Guid.TryParse(User.FindFirst("UserId")?.Value, out var uid) ? uid : Guid.Empty;
            if (!await _permission.HasPermissionAsync(currentUserId, "stock_in", "confirm"))
                return Forbid();

            Guid userId = currentUserId;

            if (dispatchId == 0 || items == null || !items.Any())
            {
                return Page();
            }

            using (var conn = new NpgsqlConnection(_connectionString))
            {
                await conn.OpenAsync();
                using (var trans = await conn.BeginTransactionAsync())
                {
                    try
                    {
                        // 1. Create Stock In Header
                        string headSql = @"
                            INSERT INTO StockIn_Confirmation_Header (BranchId, DispatchId, Status, ConfirmedDate, ConfirmedBy)
                            VALUES (@bid, @dispId, 'Confirmed', CURRENT_TIMESTAMP, @uid)
                            RETURNING StockInId";
                        
                        int stockInId = 0;
                        using (var cmd = new NpgsqlCommand(headSql, conn, trans))
                        {
                            cmd.Parameters.AddWithValue("bid", tenantId);
                            cmd.Parameters.AddWithValue("uid", userId == Guid.Empty ? (object)DBNull.Value : userId);
                            cmd.Parameters.AddWithValue("dispId", dispatchId);
                            stockInId = (int)await cmd.ExecuteScalarAsync();
                        }

                        // 2. Process Items
                        foreach (var item in items)
                        {
                            // Save Detail
                            string detSql = @"
                                INSERT INTO StockIn_Confirmation_Detail (StockInId, ItemId, DispatchedQty, ReceivedQty, DifferenceQty, Remarks)
                                VALUES (@sid, @iid, @dqty, @rqty, @diff, @rem)";
                            
                            using (var cmd = new NpgsqlCommand(detSql, conn, trans))
                            {
                                cmd.Parameters.AddWithValue("sid", stockInId);
                                cmd.Parameters.AddWithValue("iid", item.ItemId);
                                cmd.Parameters.AddWithValue("dqty", item.DispatchedQty);
                                cmd.Parameters.AddWithValue("rqty", item.ReceivedQty);
                                cmd.Parameters.AddWithValue("diff", item.Difference);
                                cmd.Parameters.AddWithValue("rem", item.Remarks ?? "");
                                await cmd.ExecuteNonQueryAsync();
                            }

                            // 3. POST TO LEDGER (FG_Stock_Ledger)
                            if (item.ReceivedQty > 0)
                            {
                                string ledgerSql = @"
                                    INSERT INTO FG_Stock_Ledger (BranchId, ItemId, TransactionType, ReferenceId, InQty, TransactionDate)
                                    SELECT BranchId, @iid, 'StockIn', @sid, @rqty, CURRENT_TIMESTAMP
                                    FROM StockIn_Confirmation_Header WHERE StockInId = @sid";
                                
                                using (var cmd = new NpgsqlCommand(ledgerSql, conn, trans))
                                {
                                    cmd.Parameters.AddWithValue("iid", item.ItemId);
                                    cmd.Parameters.AddWithValue("sid", stockInId);
                                    cmd.Parameters.AddWithValue("rqty", item.ReceivedQty);
                                    await cmd.ExecuteNonQueryAsync();
                                }
                            }
                        }

                        // 4. Update Statuses
                        // Dispatch Header -> Received
                        await new NpgsqlCommand($"UPDATE Dispatch_Header SET Status = 'Received' WHERE DispatchId = {dispatchId}", conn, trans).ExecuteNonQueryAsync();
                        
                        // BranchDemand_Header -> Completed (Simplified logic)
                        string updateDemandSql = @"
                            UPDATE BranchDemand_Header SET Status = 'Completed' 
                            WHERE DemandId IN (SELECT DemandId FROM BranchDemand_Dispatch_Map WHERE DispatchId = @did)";
                        using (var cmd = new NpgsqlCommand(updateDemandSql, conn, trans))
                        {
                            cmd.Parameters.AddWithValue("did", dispatchId);
                            await cmd.ExecuteNonQueryAsync();
                        }

                        await trans.CommitAsync();
                        TempData["Message"] = "Stock receipt confirmed and inventory updated successfully!";
                        return RedirectToPage();
                    }
                    catch (Exception ex)
                    {
                        await trans.RollbackAsync();
                        _logger.LogError(ex, "Error confirming stock in");
                        ModelState.AddModelError("", "Internal error during confirmation: " + ex.Message);
                        return Page();
                    }
                }
            }
        }

        // --- Helper Classes ---
        public class DispatchHeaderInfo
        {
            public string BranchName { get; set; }
            public string DispatchNo { get; set; }
            public DateTime DispatchDate { get; set; }
            public string VehicleNo { get; set; }
            public string DriverName { get; set; } = "Logistics Team";
            public string IndentNo { get; set; }
            public string Status { get; set; }
        }

        public class DispatchItemDetail
        {
            public int ItemId { get; set; }
            public string Category { get; set; }
            public string Name { get; set; }
            public string Uom { get; set; }
            public decimal ApprovedQty { get; set; }
            public decimal DispatchedQty { get; set; }
            public decimal ReceivedQty { get; set; }
            public decimal Difference => DispatchedQty - ReceivedQty;
            public string Reason { get; set; }
            public string Remarks { get; set; }
        }
    }
}
