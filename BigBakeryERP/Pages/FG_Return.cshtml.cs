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
    public class FG_ReturnModel : PageModel
    {
        private readonly ILogger<FG_ReturnModel> _logger;
        private readonly IConfiguration _configuration;
        private readonly string _connectionString;
        private readonly ITenantAccessor _tenantAccessor;
        private readonly GovPermissionService _permission;

        public FG_ReturnModel(ILogger<FG_ReturnModel> logger, IConfiguration configuration, ITenantAccessor tenantAccessor, GovPermissionService permission)
        {
            _logger = logger;
            _configuration = configuration;
            _connectionString = _configuration.GetConnectionString("MainDb");
            _tenantAccessor = tenantAccessor;
            _permission = permission;
        }

        // --- View Models ---
        public List<SelectListItem> ReceivedDispatches { get; set; } = new List<SelectListItem>();
        
        [BindProperty(SupportsGet = true)]
        public int SelectedDispatchId { get; set; }

        public DispatchInfo DispatchHeader { get; set; } = new DispatchInfo();
        public List<ReturnItemDetail> Items { get; set; } = new List<ReturnItemDetail>();
        public string NewReturnNo { get; set; }

        public async Task OnGetAsync()
        {
            await LoadReceivedDispatches();
            NewReturnNo = $"RET-{DateTime.Now:yyyyMMdd}-{new Random().Next(1000, 9999)}";

            if (SelectedDispatchId > 0)
            {
                await LoadDispatchDetails(SelectedDispatchId);
            }
        }

        private async Task LoadReceivedDispatches()
        {
            var tenantId = _tenantAccessor.Current?.Id;
            if (tenantId == null) return;

            using (var conn = new NpgsqlConnection(_connectionString))
            {
                await conn.OpenAsync();

                // Filter by 'Received' status and ensure it belongs to THIS branch
                string sql = @"
                    SELECT DISTINCT h.DispatchId, h.DispatchNo 
                    FROM Dispatch_Header h 
                    JOIN BranchDemand_Dispatch_Map m ON h.DispatchId = m.DispatchId
                    JOIN BranchDemand_Header d ON m.DemandId = d.DemandId
                    WHERE h.Status = 'Received' AND d.BranchId = @bid
                    ORDER BY h.DispatchId DESC";

                using (var cmd = new NpgsqlCommand(sql, conn))
                {
                    cmd.Parameters.AddWithValue("bid", tenantId);
                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            ReceivedDispatches.Add(new SelectListItem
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

                // 1. Header Info
                string headerSql = @"
                    SELECT h.DispatchNo, b.""BranchName"", d.IndentNo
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
                            DispatchHeader = new DispatchInfo
                            {
                                DispatchNo = reader.GetString(0),
                                BranchName = reader.GetString(1),
                                IndentNo = reader.IsDBNull(2) ? "" : reader.GetString(2)
                            };
                        }
                    }
                }

                // 2. Load Items & Their Current stock (Simplified stock fetch)
                string itemSql = @"
                    SELECT i.itemid, i.itemname, c.""category"" as CategoryName, i.uom,
                           sic.ReceivedQty,
                           COALESCE((SELECT SUM(InQty) - SUM(OutQty) FROM FG_Stock_Ledger WHERE ItemId = i.itemid), 0) as AvailableQty
                    FROM StockIn_Confirmation_Detail sic
                    JOIN StockIn_Confirmation_Header sih ON sic.StockInId = sih.StockInId
                    JOIN tblitems i ON sic.ItemId = i.itemid
                    JOIN tblcategory c ON i.categoryid = c.""categoryid""
                    WHERE sih.DispatchId = @id";

                using (var cmd = new NpgsqlCommand(itemSql, conn))
                {
                    cmd.Parameters.AddWithValue("id", dispatchId);
                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            Items.Add(new ReturnItemDetail
                            {
                                ItemId = reader.GetInt32(0),
                                Category = reader.GetString(2),
                                Name = reader.GetString(1),
                                Uom = reader.IsDBNull(3) ? "Pcs" : reader.GetString(3),
                                ReceivedQty = reader.GetDecimal(4),
                                AvailableStock = reader.GetDecimal(5),
                                ReturnQty = 0
                            });
                        }
                    }
                }
            }
        }

        public async Task<IActionResult> OnPostSubmitAsync(string returnNo, int dispatchId, List<ReturnItemDetail> items)
        {
            var tenantId = _tenantAccessor.Current?.Id;
            if (tenantId == null) return RedirectToPage("/Login");

            Guid currentUserId = Guid.TryParse(User.FindFirst("UserId")?.Value, out var uid) ? uid : Guid.Empty;
            if (!await _permission.HasPermissionAsync(currentUserId, "fg_return", "create"))
                return Forbid();

            Guid userId = currentUserId;

            if (string.IsNullOrEmpty(returnNo) || dispatchId == 0 || items == null || !items.Any(x => x.ReturnQty > 0))
            {
                ModelState.AddModelError("", "Please select a dispatch and enter at least one item to return.");
                return Page();
            }

            using (var conn = new NpgsqlConnection(_connectionString))
            {
                await conn.OpenAsync();
                using (var trans = await conn.BeginTransactionAsync())
                {
                    try
                    {
                        // 1. Insert Header
                        string headSql = @"
                            INSERT INTO FG_Return_Header (ReturnNo, BranchId, DispatchId, ReturnDate, Status, CreatedBy)
                            VALUES (@rno, @bid, @did, CURRENT_DATE, 'Completed', @uid)
                            RETURNING ReturnId";
                        
                        int returnId;
                        using (var cmd = new NpgsqlCommand(headSql, conn, trans))
                        {
                            cmd.Parameters.AddWithValue("rno", returnNo);
                            cmd.Parameters.AddWithValue("bid", tenantId);
                            cmd.Parameters.AddWithValue("did", dispatchId);
                            cmd.Parameters.AddWithValue("uid", userId == Guid.Empty ? (object)DBNull.Value : userId);
                            returnId = (int)await cmd.ExecuteScalarAsync();
                        }

                        // 2. Insert Details & Deduct Inventory
                        foreach (var item in items.Where(x => x.ReturnQty > 0))
                        {
                            string detSql = @"
                                INSERT INTO FG_Return_Detail (ReturnId, ItemId, ReturnQty, Reason, Remarks)
                                VALUES (@rid, @iid, @qty, @rea, @rem)";
                            
                            using (var cmd = new NpgsqlCommand(detSql, conn, trans))
                            {
                                cmd.Parameters.AddWithValue("rid", returnId);
                                cmd.Parameters.AddWithValue("iid", item.ItemId);
                                cmd.Parameters.AddWithValue("qty", item.ReturnQty);
                                cmd.Parameters.AddWithValue("rea", item.Reason ?? "Other");
                                cmd.Parameters.AddWithValue("rem", item.Remarks ?? "");
                                await cmd.ExecuteNonQueryAsync();
                            }

                            // REVERSE LEDGER ENTRY (Out movement)
                            string ledgerSql = @"
                                INSERT INTO FG_Stock_Ledger (BranchId, ItemId, TransactionType, ReferenceId, OutQty, TransactionDate)
                                SELECT BranchId, @iid, 'FGReturn', @rid, @qty, CURRENT_TIMESTAMP
                                FROM FG_Return_Header WHERE ReturnId = @rid";

                            using (var cmd = new NpgsqlCommand(ledgerSql, conn, trans))
                            {
                                cmd.Parameters.AddWithValue("iid", item.ItemId);
                                cmd.Parameters.AddWithValue("rid", returnId);
                                cmd.Parameters.AddWithValue("qty", item.ReturnQty);
                                await cmd.ExecuteNonQueryAsync();
                            }
                        }

                        await trans.CommitAsync();
                        TempData["Message"] = $"Return {returnNo} processed successfully!";
                        return RedirectToPage();
                    }
                    catch (Exception ex)
                    {
                        await trans.RollbackAsync();
                        _logger.LogError(ex, "Error processing FG Return");
                        ModelState.AddModelError("", "Transaction failed: " + ex.Message);
                        return Page();
                    }
                }
            }
        }

        // --- Helpers ---
        public class DispatchInfo
        {
            public string BranchName { get; set; }
            public string DispatchNo { get; set; }
            public string IndentNo { get; set; }
        }

        public class ReturnItemDetail
        {
            public int ItemId { get; set; }
            public string Category { get; set; }
            public string Name { get; set; }
            public string Uom { get; set; }
            public decimal ReceivedQty { get; set; }
            public decimal AvailableStock { get; set; }
            public decimal ReturnQty { get; set; }
            public string Reason { get; set; }
            public string Remarks { get; set; }
        }
    }
}
