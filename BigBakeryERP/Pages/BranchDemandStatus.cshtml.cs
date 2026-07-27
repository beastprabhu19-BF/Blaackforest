using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class BranchDemandStatusModel : PageModel
    {
        private readonly ILogger<BranchDemandStatusModel> _logger;
        private readonly IConfiguration _configuration;
        private readonly string _connectionString;

        public BranchDemandStatusModel(ILogger<BranchDemandStatusModel> logger, IConfiguration configuration)
        {
            _logger = logger;
            _configuration = configuration;
            _connectionString = _configuration.GetConnectionString("MainDb");
        }

        // --- View Models ---
        public DemandStatusSummary Summary { get; set; } = new DemandStatusSummary();
        public List<ProductStatusDetail> ProductDetails { get; set; } = new List<ProductStatusDetail>();
        public List<LifecycleEvent> Timeline { get; set; } = new List<LifecycleEvent>();
        public List<DispatchHistory> MockDispatchDrawer { get; set; } = new List<DispatchHistory>();

        // Filter Bindings
        [BindProperty(SupportsGet = true)]
        public string FilterIndentDateRange { get; set; }
        
        [BindProperty(SupportsGet = true)]
        public string FilterStatus { get; set; }

        public async System.Threading.Tasks.Task OnGetAsync(int? id)
        {
            // If no ID is passed, we fetch the latest for the branch (Mocking branchId 1 for now)
            int demandId = id ?? 0;

            using (var conn = new Npgsql.NpgsqlConnection(_connectionString))
            {
                await conn.OpenAsync();

                // 1. Fetch Header Summary
                string headerSql = @"
                    SELECT h.DemandId, h.IndentNo, h.DemandDate, h.DeliveryDate, h.Status, 
                           t.TemplateName, t.VersionNo as TemplateVersion, b.""BranchName""
                    FROM BranchDemand_Header h
                    JOIN DemandTemplate_Header t ON h.TemplateId = t.TemplateId
                    JOIN tblbranchmaster b ON h.BranchId = b.""TenantId""
                    WHERE (@id = 0 OR h.DemandId = @id)
                    ORDER BY h.CreatedDate DESC LIMIT 1";

                using (var cmd = new Npgsql.NpgsqlCommand(headerSql, conn))
                {
                    cmd.Parameters.AddWithValue("id", demandId);
                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        if (await reader.ReadAsync())
                        {
                            demandId = reader.GetInt32(reader.GetOrdinal("DemandId"));
                            Summary = new DemandStatusSummary
                            {
                                BranchName = reader.GetString(reader.GetOrdinal("BranchName")),
                                IndentNumber = reader.GetString(reader.GetOrdinal("IndentNo")),
                                IndentDate = reader.GetDateTime(reader.GetOrdinal("DemandDate")),
                                RequiredDeliveryDate = reader.GetDateTime(reader.GetOrdinal("DeliveryDate")),
                                TemplateVersion = reader.GetValue(reader.GetOrdinal("TemplateVersion")).ToString(),
                                CurrentStatus = reader.GetString(reader.GetOrdinal("Status"))
                            };
                        }
                    }
                }

                if (demandId > 0)
                {
                    // 2. Fetch Product Details (Joined with Dispatch and Receipt totals)
                    string detailSql = @"
                        SELECT 
                            d.ItemId, i.itemname, c.""category"" as CategoryName, i.uom,
                            d.DefaultQty, d.AdjustedQty as RequestedQty, d.ApprovedQty,
                            COALESCE(disp.TotalDispatched, 0) as DispatchedQty,
                            COALESCE(recv.TotalReceived, 0) as ReceivedQty,
                            d.Remarks, d.Status
                        FROM BranchDemand_Detail d
                        JOIN tblitems i ON d.ItemId = i.itemid
                        JOIN tblcategory c ON i.categoryid = c.""categoryid""
                        LEFT JOIN (
                            SELECT DemandId, ItemId, SUM(DispatchedQty) as TotalDispatched
                            FROM BranchDemand_Dispatch_Map
                            GROUP BY DemandId, ItemId
                        ) disp ON d.DemandId = disp.DemandId AND d.ItemId = disp.ItemId
                        LEFT JOIN (
                            SELECT h.DemandId, det.ItemId, SUM(det.ReceivedQty) as TotalReceived
                            FROM StockIn_Confirmation_Detail det
                            JOIN StockIn_Confirmation_Header h ON det.StockInId = h.StockInId
                            GROUP BY h.DemandId, det.ItemId
                        ) recv ON d.DemandId = recv.DemandId AND d.ItemId = recv.ItemId
                        WHERE d.DemandId = @id";

                    using (var cmd = new Npgsql.NpgsqlCommand(detailSql, conn))
                    {
                        cmd.Parameters.AddWithValue("id", demandId);
                        using (var reader = await cmd.ExecuteReaderAsync())
                        {
                            while (await reader.ReadAsync())
                            {
                                ProductDetails.Add(new ProductStatusDetail
                                {
                                    Id = reader.GetInt32(reader.GetOrdinal("ItemId")),
                                    Category = reader.IsDBNull(reader.GetOrdinal("CategoryName")) ? "General" : reader.GetString(reader.GetOrdinal("CategoryName")),
                                    Name = reader.GetString(reader.GetOrdinal("itemname")),
                                    Uom = reader.IsDBNull(reader.GetOrdinal("uom")) ? "Pcs" : reader.GetString(reader.GetOrdinal("uom")),
                                    RequestedQty = reader.GetDecimal(reader.GetOrdinal("RequestedQty")),
                                    ApprovedQty = reader.GetDecimal(reader.GetOrdinal("ApprovedQty")),
                                    DispatchedQty = reader.GetDecimal(reader.GetOrdinal("DispatchedQty")),
                                    ReceivedQty = reader.GetDecimal(reader.GetOrdinal("ReceivedQty")),
                                    Status = reader.IsDBNull(reader.GetOrdinal("Status")) ? "Pending" : reader.GetString(reader.GetOrdinal("Status")),
                                    Remarks = reader.IsDBNull(reader.GetOrdinal("Remarks")) ? "" : reader.GetString(reader.GetOrdinal("Remarks"))
                                });
                            }
                        }
                    }

                    // 3. Update Summary Totals
                    Summary.TotalRequested = ProductDetails.Sum(p => p.RequestedQty);
                    Summary.TotalApproved = ProductDetails.Sum(p => p.ApprovedQty);
                    Summary.TotalDispatched = ProductDetails.Sum(p => p.DispatchedQty);
                    Summary.TotalReceived = ProductDetails.Sum(p => p.ReceivedQty);

                    // 4. Fetch Timeline (Using AuditTrail for status changes)
                    string timelineSql = @"
                        SELECT ActionDate as CreatedDate, ActionName as Event, UserName, Remarks
                        FROM AuditTrail
                        WHERE RecordId = @id::text AND ModuleName = 'BranchDemand_Header'
                        ORDER BY ActionDate ASC";

                    using (var cmd = new Npgsql.NpgsqlCommand(timelineSql, conn))
                    {
                        cmd.Parameters.AddWithValue("id", demandId);
                        using (var reader = await cmd.ExecuteReaderAsync())
                        {
                            int stageId = 1;
                            while (await reader.ReadAsync())
                            {
                                Timeline.Add(new LifecycleEvent
                                {
                                    StageId = stageId++,
                                    StageName = reader.GetString(reader.GetOrdinal("Event")),
                                    Date = reader.GetDateTime(reader.GetOrdinal("CreatedDate")),
                                    User = reader.GetString(reader.GetOrdinal("UserName")),
                                    Remarks = reader.IsDBNull(reader.GetOrdinal("Remarks")) ? "" : reader.GetString(reader.GetOrdinal("Remarks")),
                                    IsCompleted = true,
                                    IsActive = false
                                });
                            }
                        }
                    }
                    
                    if (Timeline.Any()) Timeline.Last().IsActive = true;

                    // 5. Fetch Dispatch Drawer Detail (Mocking dispatch header join for now)
                    string dispatchSql = @"
                        SELECT DISTINCT m.DispatchId, h.DispatchNo, h.VehicleNo, h.CreatedDate as DispatchDate, h.Status
                        FROM BranchDemand_Dispatch_Map m
                        JOIN Dispatch_Header h ON m.DispatchId = h.DispatchId
                        WHERE m.DemandId = @id";

                    using (var cmd = new NpgsqlCommand(dispatchSql, conn))
                    {
                        cmd.Parameters.AddWithValue("id", demandId);
                        using (var reader = await cmd.ExecuteReaderAsync())
                        {
                            while (await reader.ReadAsync())
                            {
                                MockDispatchDrawer.Add(new DispatchHistory
                                {
                                    DispatchNo = reader.GetString(reader.GetOrdinal("DispatchNo")),
                                    VehicleNo = reader.GetString(reader.GetOrdinal("VehicleNo")),
                                    DispatchDate = reader.GetDateTime(reader.GetOrdinal("DispatchDate")),
                                    Status = reader.GetString(reader.GetOrdinal("Status")),
                                    DriverName = "Logistics Team",
                                    DispatchedItemsCount = 0 // Aggregate if needed
                                });
                            }
                        }
                    }
                }
            }
        }

        // --- Model Classes ---

        public class DemandStatusSummary
        {
            public string BranchName { get; set; }
            public string IndentNumber { get; set; }
            public DateTime IndentDate { get; set; }
            public DateTime RequiredDeliveryDate { get; set; }
            public string TemplateVersion { get; set; }
            public string CurrentStatus { get; set; } // Pending, Approved, In Production, Ready, Dispatched, Completed, Rejected
            public decimal TotalRequested { get; set; }
            public decimal TotalApproved { get; set; }
            public decimal TotalDispatched { get; set; }
            public decimal TotalReceived { get; set; }
            public decimal TotalPending => TotalApproved > TotalDispatched ? TotalApproved - TotalDispatched : 0;
            
            // Percentage for Progress Bar
            public int ProgressPercentage 
            {
                get 
                {
                    if (TotalApproved == 0) return 0;
                    if (CurrentStatus == "Completed") return 100;
                    return (int)((TotalDispatched / TotalApproved) * 80); // Quick math for visual rep
                }
            }
        }

        public class ProductStatusDetail
        {
            public int Id { get; set; }
            public string Category { get; set; }
            public string Name { get; set; }
            public string Uom { get; set; }
            public decimal RequestedQty { get; set; }
            public decimal ApprovedQty { get; set; }
            public decimal DispatchedQty { get; set; }
            public decimal ReceivedQty { get; set; }
            
            public decimal BalanceQty 
            {
                get 
                {
                    if (ApprovedQty > DispatchedQty) return ApprovedQty - DispatchedQty;
                    if (DispatchedQty > ReceivedQty) return DispatchedQty - ReceivedQty;
                    return 0;
                }
            }
            
            public string Status { get; set; } // Pending, Approved, Dispatched, Completed, Rejected, Discrepancy
            public string Remarks { get; set; }
            
            // Logic Properties for UI colors
            public bool IsRejected => ApprovedQty == 0 && RequestedQty > 0;
            public bool IsPendingDispatch => DispatchedQty < ApprovedQty && ApprovedQty > 0;
            public bool HasDiscrepancy => ReceivedQty < DispatchedQty && Status != "In Transit";
            public bool IsReducedApproval => ApprovedQty < RequestedQty && ApprovedQty > 0;
            public bool IsOverDispatched => DispatchedQty > ApprovedQty;
            public bool IsCompleted => ReceivedQty == DispatchedQty && DispatchedQty == ApprovedQty && ApprovedQty > 0;
        }

        public class LifecycleEvent
        {
            public int StageId { get; set; }
            public string StageName { get; set; }
            public DateTime? Date { get; set; }
            public string User { get; set; }
            public string Remarks { get; set; }
            public bool IsCompleted { get; set; }
            public bool IsActive { get; set; }
        }

        public class DispatchHistory
        {
            public string DispatchNo { get; set; }
            public string VehicleNo { get; set; }
            public DateTime DispatchDate { get; set; }
            public string DriverName { get; set; }
            public int DispatchedItemsCount { get; set; }
            public string Status { get; set; }
        }
    }
}
