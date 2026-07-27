using BigBakeryERP.Api.Services;
using BigBakeryERP.Services.ERP;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using BigBakeryERP.Services;
using Microsoft.AspNetCore.Mvc.Rendering;
using Npgsql;
using ClosedXML.Excel;
using System.IO;

namespace BigBakeryERP.Pages
{
    [Authorize]
    public class OcpStockAvailabilityModel : PageModel
    {
        private readonly ILogger<OcpStockAvailabilityModel> _logger;
        private readonly OcpPlanningService _ocpService;
        private readonly IPermissionService _permissionService;
        private readonly ITenantAccessor _tenantAccessor;

        public OcpStockAvailabilityModel(
            ILogger<OcpStockAvailabilityModel> logger,
            OcpPlanningService ocpService,
            IPermissionService permissionService,
            ITenantAccessor tenantAccessor)
        {
            _logger            = logger;
            _ocpService        = ocpService;
            _permissionService = permissionService;
            _tenantAccessor    = tenantAccessor;
        }

        private Guid? GetCompanyId() => _tenantAccessor.Current?.CompanyId;
        private Guid? GetTenantId() => _tenantAccessor.Current?.Id;

        // ── Filter Inputs ─────────────────────────────────────────────────────────
        [BindProperty] public OcpFilterInput Filter { get; set; } = new();

        public List<SelectListItem> ProductionUnits { get; set; } = new();
        public List<SelectListItem> Branches { get; set; } = new();

        // ── Page State ────────────────────────────────────────────────────────────
        [BindProperty] public List<StockAvailabilityRow> StockRows { get; set; } = new();
        public bool   DataLoaded         { get; set; }
        public bool   CalculationDone    { get; set; }
        public bool   PlanGenerated      { get; set; }
        public int?   GeneratedPlanId    { get; set; }
        public int?   ExistingPlanId     { get; set; }
        public bool   IsPlanModified     { get; set; }
        public string AlertMessage       { get; set; }
        public string AlertType          { get; set; } = "info"; // info | success | danger | warning

        // ── Summary KPI ───────────────────────────────────────────────────────────
        public int     TotalDemandLines       { get; set; }
        public decimal TotalFgAvailable       { get; set; }
        public int     LinesNeedingProduction { get; set; }
        public int     LinesCovered           { get; set; }

        // ── Role Check ────────────────────────────────────────────────────────────
        public bool CanGenerate { get; set; }

        // ─────────────────────────────────────────────────────────────────────────

        public async Task<IActionResult> OnGetAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/OCP_StockAvailability"))
            {
                return RedirectToPage("/AccessDenied");
            }

            _logger.LogInformation("OCP Stock Availability - Page Load triggered.");
            await _ocpService.InitializeSchemaAsync();
            await SetRoleAsync();
            await LoadProductionUnitsAsync();
            await LoadBranchesAsync();
            return Page();
        }

        // Load consolidated demand from Stage 2
        public async Task<IActionResult> OnPostLoadDemandAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/OCP_StockAvailability"))
            {
                return RedirectToPage("/AccessDenied");
            }

            _logger.LogInformation("Load Demand triggered with DeliveryDate={DeliveryDate}, Category={Category}", 
                Filter.DeliveryDate, Filter.Category);

            await _ocpService.InitializeSchemaAsync();
            await SetRoleAsync();
            await LoadProductionUnitsAsync();
            await LoadBranchesAsync();

            if (!Filter.DeliveryDate.HasValue)
            {
                _logger.LogWarning("Load Demand blocked: DeliveryDate is null.");
                AlertMessage = "Please select a Delivery Date to load consolidated demand.";
                AlertType    = "warning";
                return Page();
            }

            Guid? prodId = Filter.ProductionId;
            Guid? icingId = Filter.ProductionId;
            if (!prodId.HasValue)
            {
                var units = await GetLoggedUserUnitsAsync();
                prodId = units.ProductionId;
                icingId = units.IcingId;
            }

            var lines = await _ocpService.LoadConsolidatedDemandAsync(
                Filter.DeliveryDate.Value, Filter.Category, GetCompanyId(), prodId, icingId, Filter.BranchId);

            StockRows.Clear();
            foreach (var l in lines)
            {
                StockRows.Add(new StockAvailabilityRow
                {
                    ItemId          = l.ItemId,
                    ItemName        = l.ItemName,
                    Category        = l.Category,
                    Uom             = l.Uom,
                    ProdBranch      = l.ProdBranch,
                    ConsolidatedQty = l.ConsolidatedQty
                });
            }

            DataLoaded = true;
            RefreshKpi();

            if (!StockRows.Any())
            {
                AlertMessage = "No consolidated demand found for the selected delivery date. Ensure Stage 2 consolidation is complete.";
                AlertType    = "warning";
            }

            ExistingPlanId = await _ocpService.CheckExistingPlanForUnitAsync(Filter.DeliveryDate.Value, prodId);
            return Page();
        }

        // Load demand + FG stock and calculate production requirement
        public async Task<IActionResult> OnPostCalculateAsync()
        {
            if (!await _permissionService.CanViewAsync(User, "/OCP_StockAvailability"))
                return RedirectToPage("/AccessDenied");

            _logger.LogInformation("Calculate Availability triggered. DeliveryDate={Date}, Category={Cat}, Buffer={Buf}%, ShortageOnly={Shrt}", 
                Filter.DeliveryDate, Filter.Category, Filter.BufferPercent, Filter.ShowOnlyShortage);

            await RunCalculationInternalAsync();
            return Page();
        }

        private async Task<bool> RunCalculationInternalAsync()
        {
            if (!Filter.DeliveryDate.HasValue)
            {
                AlertMessage = "Please select a Delivery Date before calculating.";
                AlertType    = "warning";
                return false;
            }

            await _ocpService.InitializeSchemaAsync();
            await SetRoleAsync();
            await LoadProductionUnitsAsync();
            await LoadBranchesAsync();

            Guid? prodId = Filter.ProductionId;
            Guid? icingId = Filter.ProductionId;
            if (!prodId.HasValue)
            {
                var units = await GetLoggedUserUnitsAsync();
                prodId = units.ProductionId;
                icingId = units.IcingId;
            }

            var lines = await _ocpService.LoadConsolidatedDemandAsync(
                Filter.DeliveryDate.Value, Filter.Category, GetCompanyId(), prodId, icingId, Filter.BranchId);

            if (!lines.Any())
            {
                AlertMessage = "No consolidated demand found. Please run Stage 2 consolidation first.";
                AlertType    = "danger";
                return false;
            }

            var itemIds = lines.Select(l => l.ItemId).Distinct().ToList();
            
            // Fetch separate stock values for Production units and Icing units
            var prodStock     = await _ocpService.GetAvailableFgStockAsync(itemIds, GetCompanyId(), Filter.ProductionId);
            var icingStock    = await _ocpService.GetAvailableIcingStockAsync(itemIds, GetCompanyId(), Filter.ProductionId);
            var frozenStock   = await _ocpService.GetAvailableFrozenStockAsync(itemIds, GetCompanyId(), Filter.ProductionId);

            ExistingPlanId = await _ocpService.CheckExistingPlanForUnitAsync(Filter.DeliveryDate.Value, prodId);
            var cumulativePlanned = await _ocpService.GetCumulativePlannedQuantitiesAsync(Filter.DeliveryDate.Value);

            StockRows.Clear();
            foreach (var l in lines)
            {
                // Decide which stock to use based on the Request type (P or I)
                decimal available = (l.ProdBranch == "I") 
                    ? icingStock.GetValueOrDefault(l.ItemId, 0) + prodStock.GetValueOrDefault(l.ItemId, 0)
                    : prodStock.GetValueOrDefault(l.ItemId, 0);

                var fInfo = frozenStock.GetValueOrDefault(l.ItemId, new OcpPlanningService.FrozenStockInfo());
                decimal frozenAvailable = fInfo.TotalQty;
                decimal buffer    = Filter.BufferPercent > 0
                    ? l.ConsolidatedQty * (Filter.BufferPercent / 100m)
                    : 0;
                decimal required = l.ConsolidatedQty - available - frozenAvailable + buffer;
                decimal appliedProdBuffer = 0;
                if ((available + frozenAvailable) <= l.ProdMinQty)
                {
                    appliedProdBuffer = l.ProductionBuffer;
                    required += l.ProductionBuffer;
                }
                required = Math.Max(0, required);

                // If a plan already exists, and this item was fully planned (PlannedQty >= recalculated required),
                // we skip it from the grid so only shortages or partially planned items are shown.
                if (cumulativePlanned.TryGetValue(l.ItemId, out var cpQty) && cpQty >= required)
                {
                    continue;
                }

                string status;
                if (required <= 0)
                {
                    status = "No Production Needed";
                }
                else if ((available + frozenAvailable) > 0 && (available + frozenAvailable) < (l.ConsolidatedQty + buffer + l.ProductionBuffer))
                    status = "Low Stock Alert";
                else
                    status = "Production Needed";

                // Always show the freshly recalculated required qty in the input.
                // If a prior plan exists, track that planned qty so the Pending label can
                // show: OriginalRequired − previouslyPlanned.
                decimal previouslyPlanned = cumulativePlanned.TryGetValue(l.ItemId, out var cpQty2) ? cpQty2 : 0;

                // PendingQty = how much of the freshly-calculated requirement is still
                // unplanned from the last plan generation.
                decimal pendingQty = required - previouslyPlanned;

                StockRows.Add(new StockAvailabilityRow
                {
                    ItemId              = l.ItemId,
                    ItemName            = l.ItemName,
                    Category            = l.Category,
                    Uom                 = l.Uom,
                    ProdBranch          = l.ProdBranch,
                    ConsolidatedQty     = l.ConsolidatedQty,
                    AvailableFgStock    = available,
                    AvailableFrozenStock = frozenAvailable,
                    FrozenStockBreakdown = fInfo.Breakdown,
                    BufferPercent       = Filter.BufferPercent,
                    ProductionBuffer    = appliedProdBuffer,
                    ProdMinQty          = l.ProdMinQty,
                    OriginalRequired    = required,
                    PreviouslyPlanned   = previouslyPlanned,
                    PendingQty          = pendingQty,
                    ProductionRequired  = pendingQty,   // display pending qty so they can plan remaining
                    Status              = status
                });
            }

            if (Filter.ShowOnlyShortage)
                StockRows = StockRows.Where(r => r.ProductionRequired > 0).ToList();

            DataLoaded      = true;
            CalculationDone = true;
            RefreshKpi();
            
            if (ExistingPlanId.HasValue)
            {
                await DetectPlanModifications(ExistingPlanId.Value);
            }

            return true;
        }

        public async Task<IActionResult> OnPostGeneratePlanAsync()
        {
             _logger.LogInformation("Generate Plan triggered. Delivery={DelDate}, Prod={ProdDate}", Filter.DeliveryDate, Filter.ProductionDate);

            await _ocpService.InitializeSchemaAsync();
            await SetRoleAsync();
            await LoadProductionUnitsAsync();
            await LoadBranchesAsync();

            Guid? prodId = Filter.ProductionId;
            Guid? icingId = Filter.ProductionId;
            if (!prodId.HasValue)
            {
                var units = await GetLoggedUserUnitsAsync();
                prodId = units.ProductionId;
                icingId = units.IcingId;
            }

            if (!CanGenerate)
            {
                _logger.LogWarning("Plan generation blocked: User lacks permission.");
                AlertMessage = "You do not have permission to generate a production plan.";
                AlertType    = "danger";
                return Page();
            }

            if (!Filter.DeliveryDate.HasValue)
            {
                _logger.LogWarning("Plan generation blocked: No delivery date provided.");
                AlertMessage = "Delivery Date is required to generate a production plan.";
                AlertType    = "warning";
                return Page();
            }

            // Duplicate guard for this production unit specifically
            var existing = await _ocpService.CheckExistingPlanForUnitAsync(Filter.DeliveryDate.Value, prodId);
            
            var cumulativePlanned = await _ocpService.GetCumulativePlannedQuantitiesAsync(Filter.DeliveryDate.Value);

            // Prepare planLines (from posted StockRows if available, otherwise recalculate)
            List<OcpPlanningService.ProductionPlanLine> planLines;
            if (StockRows != null && StockRows.Any())
            {
                _logger.LogInformation("Using {Count} posted StockRows for plan generation.", StockRows.Count);
                planLines = StockRows.Where(r => r.ProductionRequired > 0).Select(r =>
                {
                    decimal previouslyPlanned = cumulativePlanned.TryGetValue(r.ItemId, out var cp) ? cp : 0;
                    decimal totalPlanned = previouslyPlanned + r.ProductionRequired;
                    return new OcpPlanningService.ProductionPlanLine
                    {
                        ItemId        = r.ItemId,
                        DemandQty     = r.ConsolidatedQty,
                        AvailableQty  = r.AvailableFgStock,
                        ProductionQty = r.ProductionRequired, // Incremental step amount
                        PlannedQty    = r.ProductionRequired, // Incremental step amount
                        PendingQty    = Math.Max(0, r.OriginalRequired - totalPlanned)
                    };
                }).ToList();
            }
            else
            {
                _logger.LogInformation("No posted StockRows found. Recalculating demand lines for plan generation.");
                var lines = await _ocpService.LoadConsolidatedDemandAsync(Filter.DeliveryDate.Value, null, GetCompanyId(), prodId, icingId, Filter.BranchId);
                var itemIds = lines.Select(l => l.ItemId).ToList();
                var prodStock = await _ocpService.GetAvailableFgStockAsync(itemIds, GetCompanyId(), prodId);
                var icingStock = await _ocpService.GetAvailableIcingStockAsync(itemIds, GetCompanyId(), prodId);
                var frozenStock = await _ocpService.GetAvailableFrozenStockAsync(itemIds, GetCompanyId(), prodId);

                planLines = lines.Select(l =>
                {
                    decimal available = (l.ProdBranch == "I") 
                        ? icingStock.GetValueOrDefault(l.ItemId, 0) + prodStock.GetValueOrDefault(l.ItemId, 0)
                        : prodStock.GetValueOrDefault(l.ItemId, 0);

                    var fInfo = frozenStock.GetValueOrDefault(l.ItemId, new OcpPlanningService.FrozenStockInfo());
                    decimal frozenAvailable = fInfo.TotalQty;
                    decimal buffer    = Filter.BufferPercent > 0 ? l.ConsolidatedQty * (Filter.BufferPercent / 100m) : 0;
                    decimal required = l.ConsolidatedQty - available - frozenAvailable + buffer;
                    if ((available + frozenAvailable) <= l.ProdMinQty)
                    {
                        required += l.ProductionBuffer;
                    }
                    required = Math.Max(0, required);
                    
                    decimal previouslyPlanned = cumulativePlanned.TryGetValue(l.ItemId, out var cp) ? cp : 0;
                    decimal pendingQty = required - previouslyPlanned;

                    return new OcpPlanningService.ProductionPlanLine
                    {
                        ItemId        = l.ItemId,
                        DemandQty     = l.ConsolidatedQty,
                        AvailableQty  = available,
                        ProductionQty = pendingQty, // incremental amount
                        PlannedQty    = pendingQty, // incremental amount
                        PendingQty    = 0
                    };
                }).Where(p => p.ProductionQty > 0).ToList();
            }

            if (existing.HasValue)
            {
                var savedDetails = await _ocpService.GetProductionPlanDetailsAsync(existing.Value);
                // (Removed) Merging logic is no longer needed since we aren't overwriting the existing plan.

                bool isAnyDifference = false;

                if (planLines.Count != savedDetails.Count)
                {
                    isAnyDifference = true;
                }
                else
                {
                    foreach (var pl in planLines)
                    {
                        var saved = savedDetails.FirstOrDefault(d => d.ItemId == pl.ItemId);
                        if (saved == null ||
                            Math.Round(saved.ProductionQty, 2) != Math.Round(pl.ProductionQty, 2) ||
                            Math.Round(saved.DemandQty, 2) != Math.Round(pl.DemandQty, 2))
                        {
                            isAnyDifference = true;
                            break;
                        }
                    }
                }

                if (!isAnyDifference)
                {
                    ExistingPlanId = existing;
                    AlertMessage   = $"A production plan (Plan #{existing.Value}) already exists for this date with identical quantities. No manual changes or demand updates detected.";
                    AlertType      = "info";
                    await RunCalculationInternalAsync();
                    return Page();
                }
            }

            if (!planLines.Any())
            {
                AlertMessage = "Cannot generate a production plan — no demand lines found.";
                AlertType    = "danger";
                return Page();
            }

            Guid userId = Guid.TryParse(User.FindFirst("UserId")?.Value, out var uid) ? uid : Guid.Empty;
            DateTime planDate = Filter.ProductionDate ?? DateTime.Today;

            int planId = await _ocpService.GenerateProductionPlanAsync(
                Filter.DeliveryDate.Value, planDate, userId, prodId, planLines);

            // AUTO-SUBMIT STOCK REQUEST
            string autoRequestNo = await _ocpService.GenerateAutoStockRequestAsync(planId, userId);

            GeneratedPlanId = planId;
            PlanGenerated   = true;

            // Partial count: items where production planned is partial (there is pending qty)
            int partialCount = planLines.Count(l => l.PendingQty > 0);

            if (!string.IsNullOrEmpty(autoRequestNo))
            {
                AlertMessage = partialCount > 0
                    ? $"Production Plan #{planId} generated ({partialCount} item(s) partially planned — pending qty recorded). " +
                      $"Automated Store Request #{autoRequestNo} sent for ingredient shortages."
                    : $"Production Plan #{planId} generated successfully. Automated Store Request #{autoRequestNo} has been sent for ingredient shortages.";
                AlertType = "success";
            }
            else
            {
                AlertMessage = partialCount > 0
                    ? $"Production Plan #{planId} generated. {partialCount} item(s) partially planned — pending qty recorded for reference. No ingredient shortages detected."
                    : $"Production Plan #{planId} generated successfully. No ingredient shortages were detected for auto-request.";
                AlertType = "success";
            }

            if (!string.IsNullOrEmpty(autoRequestNo))
            {
                AlertMessage = partialCount > 0
                    ? $"Production Plan #{planId} generated ({partialCount} item(s) partially planned — pending qty recorded). " +
                      $"Automated Store Request #{autoRequestNo} sent for ingredient shortages."
                    : $"Production Plan #{planId} generated successfully. Automated Store Request #{autoRequestNo} has been sent for ingredient shortages.";
                AlertType = "success";
            }
            else
            {
                AlertMessage = partialCount > 0
                    ? $"Production Plan #{planId} generated. {partialCount} item(s) partially planned — pending qty recorded for reference. No ingredient shortages detected."
                    : $"Production Plan #{planId} generated successfully. No ingredient shortages were detected for auto-request.";
                AlertType = "success";
            }

            return Page();
        }

        public async Task<IActionResult> OnGetDownloadPlanAsync(int planId)
        {
            var headerList = await _ocpService.GetProductionPlanListAsync();
            var header = headerList.FirstOrDefault(h => h.PlanId == planId);
            var details = await _ocpService.GetProductionPlanDetailsAsync(planId);
            
            // Get Item Names lookup
            var itemNames = new Dictionary<int, string>();
            try {
                using var conn = new Npgsql.NpgsqlConnection(_ocpService.GetConnectionString());
                await conn.OpenAsync();
                var sqlItems = "SELECT itemid, itemname FROM public.tblitems WHERE itemid = ANY(@ids)";
                using var cmdItems = new Npgsql.NpgsqlCommand(sqlItems, conn);
                cmdItems.Parameters.AddWithValue("ids", details.Select(d => d.ItemId).ToArray());
                using var reader = await cmdItems.ExecuteReaderAsync();
                while (await reader.ReadAsync()) itemNames[reader.GetInt32(0)] = reader.GetString(1);
            } catch { }

            using var workbook = new XLWorkbook();
            var worksheet = workbook.Worksheets.Add("Production Plan");

            // Header styling
            worksheet.Cell(1, 1).Value = "PRODUCTION PLAN REPORT";
            worksheet.Cell(1, 1).Style.Font.SetBold().Font.SetFontSize(16);
            worksheet.Range(1, 1, 1, 5).Merge().Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Left);

            worksheet.Cell(3, 1).Value = "Plan ID:";
            worksheet.Cell(3, 2).Value = $"#{planId}";
            worksheet.Cell(4, 1).Value = "Delivery Date:";
            worksheet.Cell(4, 2).Value = header?.DeliveryDate.ToString("dd MMM yyyy") ?? "—";
            worksheet.Cell(5, 1).Value = "Production Unit:";
            worksheet.Cell(5, 2).Value = header?.ProductionName ?? "Global (All)";

            // Table Headers
            var row = 7;
            worksheet.Cell(row, 1).Value = "Item ID";
            worksheet.Cell(row, 2).Value = "Item Name";
            worksheet.Cell(row, 3).Value = "Demand Qty";
            worksheet.Cell(row, 4).Value = "Available FG";
            worksheet.Cell(row, 5).Value = "Production Required";

            var range = worksheet.Range(row, 1, row, 5);
            range.Style.Font.SetBold().Fill.SetBackgroundColor(XLColor.LightGray).Border.SetOutsideBorder(XLBorderStyleValues.Thin);

            row++;
            foreach (var d in details)
            {
                worksheet.Cell(row, 1).Value = d.ItemId;
                worksheet.Cell(row, 2).Value = itemNames.GetValueOrDefault(d.ItemId, "Unknown Item");
                worksheet.Cell(row, 3).Value = d.DemandQty;
                worksheet.Cell(row, 4).Value = d.AvailableQty;
                worksheet.Cell(row, 5).Value = d.ProductionQty; 
                row++;
            }

            worksheet.Columns().AdjustToContents();

            using var stream = new MemoryStream();
            workbook.SaveAs(stream);
            var content = stream.ToArray();
            
            return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"ProductionPlan_{planId}.xlsx");
        }

        private async Task DetectPlanModifications(int planId)
        {
            var savedDetails = await _ocpService.GetProductionPlanDetailsAsync(planId);
            
            if (savedDetails.Count != StockRows.Count)
            {
                IsPlanModified = true;
                return;
            }

            foreach (var row in StockRows)
            {
                var saved = savedDetails.FirstOrDefault(d => d.ItemId == row.ItemId);
                if (saved == null)
                {
                    IsPlanModified = true;
                    return;
                }

                if (Math.Round(saved.ProductionQty, 2) != Math.Round(row.ProductionRequired, 2) || 
                    Math.Round(saved.DemandQty, 2) != Math.Round(row.ConsolidatedQty, 2))
                {
                    IsPlanModified = true;
                    return;
                }
            }
        }

        // ── Helpers ───────────────────────────────────────────────────────────────

        private async Task<(Guid? ProductionId, Guid? IcingId)> GetLoggedUserUnitsAsync()
        {
            var tenantId = _tenantAccessor.Current?.Id;
            if (tenantId == null || tenantId == Guid.Empty) return (null, null);

            try
            {
                using var conn = new NpgsqlConnection(_ocpService.GetConnectionString());
                await conn.OpenAsync();
                const string sql = @"SELECT productionid, icingid FROM public.tblbranchmaster WHERE ""TenantId"" = @Tid LIMIT 1;";
                using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("Tid", tenantId.Value);
                using var reader = await cmd.ExecuteReaderAsync();
                if (await reader.ReadAsync())
                {
                    Guid? prodId = reader.IsDBNull(0) ? null : reader.GetGuid(0);
                    Guid? icingId = reader.IsDBNull(1) ? null : reader.GetGuid(1);
                    return (prodId, icingId);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting logged user units from tblbranchmaster");
            }
            return (null, null);
        }

        private async Task LoadProductionUnitsAsync()
        {
            ProductionUnits.Clear();
            var companyId = GetCompanyId();
            if (companyId == null) return;

            try
            {
                using var conn = new NpgsqlConnection(_ocpService.GetConnectionString());
                await conn.OpenAsync();
                var sql = @"
                    SELECT productionid, productionname, 'Production' as unit_type FROM public.tblproduction WHERE companyid = @cid
                    UNION ALL
                    SELECT icingid, icingname, 'Icing' as unit_type FROM public.tblicing WHERE companyid = @cid
                    ORDER BY productionname";
                using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("cid", companyId.Value);
                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    string type = reader.GetString(2);
                    ProductionUnits.Add(new SelectListItem 
                    { 
                        Value = reader.GetGuid(0).ToString(), 
                        Text = $"{reader.GetString(1)} ({type})" 
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load production units.");
            }
        }

        private async Task LoadBranchesAsync()
        {
            Branches.Clear();
            var companyId = GetCompanyId();
            if (companyId == null) return;

            try
            {
                using var conn = new NpgsqlConnection(_ocpService.GetConnectionString());
                await conn.OpenAsync();
                var sql = @"SELECT ""TenantId"", ""BranchName"" FROM public.tblbranchmaster WHERE ""CompanyId"" = @cid ORDER BY ""BranchName""";
                using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("cid", companyId.Value);
                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    Branches.Add(new SelectListItem 
                    { 
                        Value = reader.GetGuid(0).ToString(), 
                        Text = reader.GetString(1) 
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load branches.");
            }
        }

        private async Task SetRoleAsync()
        {
            var roles = User.FindAll(ClaimTypes.Role).Select(c => c.Value).ToList();
            bool isSuperAdmin = string.Equals(User.FindFirst("IsSuperAdmin")?.Value, "true", StringComparison.OrdinalIgnoreCase);
            bool isCoreAdmin  = roles.Any(r => string.Equals(r, "Admin", StringComparison.OrdinalIgnoreCase));

            bool isProdManager = roles.Any(r => 
                r.Contains("Production Manager", StringComparison.OrdinalIgnoreCase) || 
                r.Contains("ProductionManager", StringComparison.OrdinalIgnoreCase) ||
                r.Contains("OCP Head", StringComparison.OrdinalIgnoreCase));

            // If it's an employee (common for production staff), resolve their specific role from tblrole
            var empRoleIdStr = User.FindFirst("EmpRoleId")?.Value;
            if (!isProdManager && !string.IsNullOrEmpty(empRoleIdStr) && int.TryParse(empRoleIdStr, out int empRoleId))
            {
                try 
                {
                    using var conn = new NpgsqlConnection(_ocpService.GetConnectionString());
                    await conn.OpenAsync();
                    var sql = "SELECT rolename FROM tblrole WHERE roleid = @rid";
                    using var cmd = new NpgsqlCommand(sql, conn);
                    cmd.Parameters.AddWithValue("rid", empRoleId);
                    var res = await cmd.ExecuteScalarAsync();
                    if (res != null && res != DBNull.Value)
                    {
                        string resolvedRole = res.ToString();
                        _logger.LogInformation("Resolved EmpRoleId {Id} to RoleName: '{Role}'", empRoleId, resolvedRole);
                        if (resolvedRole.Contains("Production Manager", StringComparison.OrdinalIgnoreCase) ||
                            resolvedRole.Contains("ProductionManager", StringComparison.OrdinalIgnoreCase) ||
                            resolvedRole.Contains("OCP Head", StringComparison.OrdinalIgnoreCase) ||
                            resolvedRole.Contains("Admin", StringComparison.OrdinalIgnoreCase))
                        {
                            isProdManager = true;
                        }
                    }
                } 
                catch (Exception ex) 
                {
                    _logger.LogError(ex, "Failed to resolve role for EmpRoleId: {Id}", empRoleId);
                }
            }

            CanGenerate = isSuperAdmin || isCoreAdmin || isProdManager;

            if (!CanGenerate)
            {
                var claims = User.Claims.Select(c => $"{c.Type}: {c.Value}").ToList();
                _logger.LogWarning("Access Denied. User: {User}, Roles: [{Roles}], Claims: {Claims}", 
                    User.Identity?.Name, string.Join(", ", roles), string.Join(" | ", claims));
            }
            else
            {
                _logger.LogInformation("Access Granted. User: {User}, Roles: [{Roles}], isSuper: {isSuper}, isCoreAdmin: {isCoreAdmin}, isProdManager: {isProdManager}", 
                    User.Identity?.Name, string.Join(", ", roles), isSuperAdmin, isCoreAdmin, isProdManager);
            }
        }

        private void RefreshKpi()
        {
            TotalDemandLines       = StockRows.Count;
            TotalFgAvailable       = StockRows.Sum(r => r.AvailableFgStock);
            LinesNeedingProduction = StockRows.Count(r => r.ProductionRequired > 0);
            LinesCovered           = StockRows.Count(r => r.ProductionRequired <= 0);
        }

        public async Task<JsonResult> OnGetBranchStockDetailsAsync(int itemId, string deliveryDate, Guid? branchId)
        {
            var companyId = GetCompanyId();
            var result = new List<object>();

            if (companyId == null || !DateTime.TryParse(deliveryDate, out var delivDate))
            {
                return new JsonResult(result);
            }

            try
            {
                var units = await GetLoggedUserUnitsAsync();
                var prodId = units.ProductionId;
                var icingId = units.IcingId;

                using var conn = new NpgsqlConnection(_ocpService.GetConnectionString());
                await conn.OpenAsync();

                const string sql = @"
                    WITH combined_requests AS (
                        -- 1. Branch Requests
                        SELECT 
                            bm.""BranchName"" AS requester_name,
                            t.order_qty AS requested_qty,
                            COALESCE(CASE WHEN s.quantity IS NOT NULL AND s.quantity ~ '^[0-9.-]+$' THEN s.quantity::numeric ELSE 0 END, 0) AS current_stock
                        FROM public.tbltranspurchaserequest t
                        JOIN public.tblpurchaserequest r     ON t.requestid = r.requestno
                                                            AND t.""TenantId"" = r.""TenantId""
                                                            AND t.""CompanyId"" = r.""CompanyId""
                        JOIN public.tblbranchmaster bm       ON r.""TenantId"" = bm.""TenantId"" 
                                                            AND r.""CompanyId"" = bm.""CompanyId""
                        LEFT JOIN public.tblstock s          ON t.itemid = s.itemid 
                                                            AND r.""TenantId"" = s.""TenantId""
                        WHERE r.requestdate::date = @ddate
                          AND t.itemid = @itemId
                          AND r.prodbranch IN ('P', 'I')
                          AND t.order_qty > 0
                          AND r.""CompanyId"" = @companyId
                          AND (@branchId IS NULL OR r.""TenantId"" = @branchId)
                          AND (
                               (@prodId IS NULL AND @icingId IS NULL) OR
                               (@prodId IS NOT NULL AND r.prodbranch = 'P' AND r.productionid = @prodId) OR
                               (@icingId IS NOT NULL AND r.prodbranch = 'I' AND r.productionid = @icingId)
                              )

                        UNION ALL

                        -- 2. Icing to Production Requests
                        SELECT 
                            ic.icingname AS requester_name,
                            t.order_qty AS requested_qty,
                            COALESCE(s.icing_stock, 0) AS current_stock
                        FROM public.tbltransicingproductionrequest t
                        JOIN public.tblicingproductionrequest r ON t.requestid = r.requestno
                                                               AND t.""CompanyId"" = r.""CompanyId""
                                                               AND t.icingid = r.icingid
                        JOIN public.tblicing ic                 ON r.icingid = ic.icingid
                        LEFT JOIN public.tblbranchmaster bm     ON r.icingid = bm.icingid 
                                                               AND r.""CompanyId"" = bm.""CompanyId""
                                                               AND bm.""TenantId"" = @loggedTenantId
                        LEFT JOIN public.tblicingstock s        ON t.itemid = s.itemid 
                                                            AND r.icingid = s.icingid
                        WHERE r.requestdate::date = @ddate
                          AND t.itemid = @itemId
                          AND t.order_qty > 0
                          AND r.""CompanyId"" = @companyId
                          AND (@branchId IS NULL OR bm.""TenantId"" = @branchId)
                          AND (
                               (@prodId IS NULL AND @icingId IS NULL) OR
                               (@prodId IS NOT NULL AND r.productionid = @prodId)
                              )

                        UNION ALL

                        -- 3. Production to Production Requests
                        SELECT 
                            p.productionname AS requester_name,
                            t.order_qty AS requested_qty,
                            COALESCE(s.prod_qty, 0) AS current_stock
                        FROM public.tbltransproductionproductionrequest t
                        JOIN public.tblproductionproductionrequest r ON t.requestid = r.requestno
                                                               AND t.""CompanyId"" = r.""CompanyId""
                                                               AND t.fromproductionid = r.fromproductionid
                        JOIN public.tblproduction p ON r.fromproductionid = p.productionid
                        LEFT JOIN public.tblbranchmaster bm ON r.fromproductionid = bm.productionid
                                                               AND r.""CompanyId"" = bm.""CompanyId""
                                                               AND bm.""TenantId"" = @loggedTenantId
                        LEFT JOIN public.tblproductionqty s ON t.itemid = s.itemid 
                                                            AND r.fromproductionid = s.productionid
                        WHERE r.requestdate::date = @ddate
                          AND t.itemid = @itemId
                          AND t.order_qty > 0
                          AND r.""CompanyId"" = @companyId
                          AND (@branchId IS NULL OR bm.""TenantId"" = @branchId)
                          AND (
                               (@prodId IS NULL AND @icingId IS NULL) OR
                               (@prodId IS NOT NULL AND r.toproductionid = @prodId)
                              )

                        UNION ALL

                        -- 4. Orderform Orders
                        SELECT 
                            COALESCE(bm.""BranchName"", 'Branch') || ' (Orderform)' AS requester_name,
                            t.qty AS requested_qty,
                            COALESCE(CASE WHEN s.quantity IS NOT NULL AND s.quantity ~ '^[0-9.-]+$' THEN s.quantity::numeric ELSE 0 END, 0) AS current_stock
                        FROM public.tbltransorder t
                        JOIN public.tblorder o               ON t.orderid = o.orderid
                        LEFT JOIN public.tblordersummary os  ON o.orderid = os.orderid
                        LEFT JOIN public.tblbranchmaster bm  ON o.""TenantId"" = bm.""TenantId""
                        JOIN public.tblitems i               ON LOWER(TRIM(i.itemname)) = LOWER(TRIM(COALESCE(t.setnarration, t.itemtype)))
                                                            AND i.""CompanyId"" = o.""CompanyId""
                        LEFT JOIN public.tblstock s          ON i.itemid = s.itemid 
                                                            AND o.""TenantId"" = s.""TenantId""
                        WHERE o.deliverydate::date = @ddate
                          AND i.itemid = @itemId
                          AND o.pbranch IN ('P', 'I')
                          AND t.qty > 0
                          AND o.""CompanyId"" = @companyId
                          AND (@branchId IS NULL OR o.""TenantId"" = @branchId)
                          AND (
                               (@prodId IS NULL AND @icingId IS NULL) OR
                               (@prodId IS NOT NULL AND o.pbranch = 'P' AND COALESCE(os.productionid, bm.productionid) = @prodId) OR
                               (@icingId IS NOT NULL AND o.pbranch = 'I' AND COALESCE(os.productionid, bm.icingid) = @icingId)
                              )
                          AND (o.iscancel IS NULL OR o.iscancel != 1)
                    )
                    SELECT 
                        requester_name,
                        SUM(requested_qty) AS requested_qty,
                        MAX(current_stock) AS current_stock
                    FROM combined_requests
                    GROUP BY requester_name
                    ORDER BY requester_name";

                using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("ddate", delivDate.Date);
                cmd.Parameters.AddWithValue("itemId", itemId);
                cmd.Parameters.AddWithValue("companyId", companyId.Value);
                cmd.Parameters.AddWithValue("loggedTenantId", GetTenantId() ?? (object)DBNull.Value);
                cmd.Parameters.Add(new NpgsqlParameter("branchId", NpgsqlTypes.NpgsqlDbType.Uuid)
                {
                    Value = branchId.HasValue ? branchId.Value : DBNull.Value
                });
                cmd.Parameters.Add(new NpgsqlParameter("prodId", NpgsqlTypes.NpgsqlDbType.Uuid)
                {
                    Value = prodId.HasValue ? prodId.Value : DBNull.Value
                });
                cmd.Parameters.Add(new NpgsqlParameter("icingId", NpgsqlTypes.NpgsqlDbType.Uuid)
                {
                    Value = icingId.HasValue ? icingId.Value : DBNull.Value
                });

                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var branchName = reader.GetString(0);
                    var reqQty = reader.GetDecimal(1);
                    var curStock = reader.GetDecimal(2);

                    result.Add(new
                    {
                        branchName = branchName,
                        requestedQty = reqQty,
                        currentStock = curStock
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching branch stock details for itemId {ItemId}", itemId);
            }

            return new JsonResult(result);
        }

        // ── Inner Model Classes ───────────────────────────────────────────────────

        public class StockAvailabilityRow
        {
            public int     ItemId             { get; set; }
            public string  Category           { get; set; }
            public string  ItemName           { get; set; }
            public string  Uom                { get; set; }
            public string  ProdBranch         { get; set; }
            public decimal ConsolidatedQty    { get; set; }
            public decimal AvailableFgStock   { get; set; }
            public decimal AvailableFrozenStock { get; set; }
            public List<OcpPlanningService.FrozenStockLine> FrozenStockBreakdown { get; set; } = new();
            public decimal BufferPercent      { get; set; }
            public decimal ProductionBuffer    { get; set; }
            public decimal ProdMinQty          { get; set; }
            public decimal ProductionRequired { get; set; }
            public decimal OriginalRequired   { get; set; }
            public decimal PreviouslyPlanned   { get; set; }
            public decimal PendingQty          { get; set; }
            public string  Status             { get; set; } = "—";
        }

        public class OcpFilterInput
        {
            public DateTime? DeliveryDate    { get; set; }
            public DateTime? ProductionDate  { get; set; }
            public Guid?     ProductionId    { get; set; }
            public Guid?     BranchId        { get; set; }
            public string    Category        { get; set; }
            public bool      ShowOnlyShortage { get; set; }
            public decimal   BufferPercent   { get; set; }
        }
    }
}
