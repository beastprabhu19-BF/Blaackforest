using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using BigBakeryERP.Api.Services;

namespace BigBakeryERP.Services.ERP
{
    public class OcpPlanningService
    {
        private readonly string _connectionString;
        private readonly AuditService _audit;
        private readonly ILogger<OcpPlanningService> _logger;
        private readonly ITenantAccessor _tenantAccessor;

        public OcpPlanningService(IConfiguration configuration, AuditService audit, ILogger<OcpPlanningService> logger, ITenantAccessor tenantAccessor)
        {
            _connectionString = configuration.GetConnectionString("MainDb");
            _audit = audit;
            _logger = logger;
            _tenantAccessor = tenantAccessor;
        }

        public string GetConnectionString() => _connectionString;

        // ── Schema Init ───────────────────────────────────────────────────────────

        public async Task InitializeSchemaAsync()
        {
            try
            {
                _logger.LogInformation("Checking OCP Stock Availability table schema...");
                using var conn = new NpgsqlConnection(_connectionString);
                await conn.OpenAsync();

                // 1. OCP_StockAvailability initialization
                var sqlFile = System.IO.Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "OCP_StockAvailability_Init.sql");
                if (System.IO.File.Exists(sqlFile))
                {
                    var sql = await System.IO.File.ReadAllTextAsync(sqlFile);
                    using var cmd = new NpgsqlCommand(sql, conn);
                    await cmd.ExecuteNonQueryAsync();
                    _logger.LogInformation("OCP Stock Availability schema verified.");
                }

                // 2. Purchase Recommendation table
                const string recTableSql = @"
                    CREATE TABLE IF NOT EXISTS public.tbl_ocp_purchase_recommendations (
                        id SERIAL PRIMARY KEY,
                        company_id UUID NOT NULL,
                        store_id UUID NOT NULL,
                        request_date DATE NOT NULL,
                        production_id UUID,
                        supplier_id INTEGER,
                        item_id INTEGER NOT NULL,
                        item_name TEXT NOT NULL,
                        shortage_qty NUMERIC(19,4) NOT NULL,
                        uom TEXT,
                        last_pur_rate NUMERIC(19,4),
                        created_date TIMESTAMP DEFAULT CURRENT_TIMESTAMP
                    );";
                using var cmdRec = new NpgsqlCommand(recTableSql, conn);
                await cmdRec.ExecuteNonQueryAsync();
                _logger.LogInformation("Purchase Recommendation schema verified.");

                // 3. Purchase Table BillNo Migration (to string)
                const string alterBillNoSql = @"
                    DO $$ 
                    BEGIN 
                        IF EXISTS (SELECT 1 FROM information_schema.columns 
                                   WHERE table_name='tblkitchenpurchase_prodcntrl' 
                                   AND column_name='BillNo' 
                                   AND data_type='integer') THEN
                            ALTER TABLE public.tblkitchenpurchase_prodcntrl 
                            ALTER COLUMN ""BillNo"" TYPE VARCHAR(50) USING ""BillNo""::VARCHAR(50);
                        END IF;
                    END $$;";
                using var cmdAlter = new NpgsqlCommand(alterBillNoSql, conn);
                await cmdAlter.ExecuteNonQueryAsync();

                // 4. Remove duplicate plan constraint to allow re-generation
                const string dropUniqueSql = @"ALTER TABLE public.""OCP_ProductionPlan_Header"" DROP CONSTRAINT IF EXISTS ""UQ_OCP_Plan_DeliveryDate"";";
                using var cmdDrop = new NpgsqlCommand(dropUniqueSql, conn);
                await cmdDrop.ExecuteNonQueryAsync();

                _logger.LogInformation("OCP Schema migration: Unique constraint dropped.");

                // 5. Partial production plan — add PlannedQty and PendingQty columns
                const string partialPlanSql = @"
                    ALTER TABLE public.""OCP_ProductionPlan_Detail""
                        ADD COLUMN IF NOT EXISTS ""PlannedQty"" DECIMAL(12,2) DEFAULT 0,
                        ADD COLUMN IF NOT EXISTS ""PendingQty"" DECIMAL(12,2) DEFAULT 0;";
                using var cmdPartial = new NpgsqlCommand(partialPlanSql, conn);
                await cmdPartial.ExecuteNonQueryAsync();

                _logger.LogInformation("OCP Schema migration: PlannedQty and PendingQty columns ensured.");

                // 6. Support for Damage Qty and Missing Qty in goods received entry screens
                const string erpReceiveColumnsSql = @"
                    -- Store to Store Detail columns
                    ALTER TABLE public.tbltransstoretransfer ADD COLUMN IF NOT EXISTS received_qty NUMERIC(18,2) DEFAULT 0;
                    ALTER TABLE public.tbltransstoretransfer ADD COLUMN IF NOT EXISTS damage_qty NUMERIC(18,2) DEFAULT 0;
                    ALTER TABLE public.tbltransstoretransfer ADD COLUMN IF NOT EXISTS missing_qty NUMERIC(18,2) DEFAULT 0;

                    -- Production to Icing Detail columns
                    ALTER TABLE public.tbltransicinggoodsreceived ADD COLUMN IF NOT EXISTS damage_qty NUMERIC(18,3) DEFAULT 0;
                    ALTER TABLE public.tbltransicinggoodsreceived ADD COLUMN IF NOT EXISTS missing_qty NUMERIC(18,3) DEFAULT 0;

                    -- Production to Production Detail columns
                    ALTER TABLE public.tbltransproductiontransfer ADD COLUMN IF NOT EXISTS received_qty NUMERIC(18,2) DEFAULT 0;
                    ALTER TABLE public.tbltransproductiontransfer ADD COLUMN IF NOT EXISTS damage_qty NUMERIC(18,2) DEFAULT 0;
                    ALTER TABLE public.tbltransproductiontransfer ADD COLUMN IF NOT EXISTS missing_qty NUMERIC(18,2) DEFAULT 0;

                    ALTER TABLE public.tbltransproductionproductiontransfer ADD COLUMN IF NOT EXISTS received_qty NUMERIC(18,2) DEFAULT 0;
                    ALTER TABLE public.tbltransproductionproductiontransfer ADD COLUMN IF NOT EXISTS damage_qty NUMERIC(18,2) DEFAULT 0;
                    ALTER TABLE public.tbltransproductionproductiontransfer ADD COLUMN IF NOT EXISTS missing_qty NUMERIC(18,2) DEFAULT 0;";
                using var cmdColumns = new NpgsqlCommand(erpReceiveColumnsSql, conn);
                await cmdColumns.ExecuteNonQueryAsync();

                _logger.LogInformation("OCP Schema migration: Goods received entry columns ensured.");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Schema init script skipped or encountered an error.");
            }
        }

        // ── Purchase Recommendations Persistence ──────────────────────────────────

        public async Task SavePurchaseRecommendationsAsync(
            Guid companyId,
            Guid storeId,
            DateTime requestDate,
            Guid? productionId,
            List<PurchaseRecommendationLine> recommendations)
        {
            _logger.LogInformation("Saving {Count} recommendations for Store: {StoreId}, Date: {Date}", recommendations.Count, storeId, requestDate);
            using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();
            using var trans = await conn.BeginTransactionAsync();

            try
            {
                // Clear existing for the same criteria
                const string deleteSql = @"
                    DELETE FROM public.tbl_ocp_purchase_recommendations 
                    WHERE company_id = @company_id 
                      AND store_id = @store_id 
                      AND request_date = @request_date
                      AND (@production_id IS NULL OR production_id = @production_id)";
                
                using (var cmdDel = new NpgsqlCommand(deleteSql, conn, trans))
                {
                    cmdDel.Parameters.AddWithValue("company_id", companyId);
                    cmdDel.Parameters.AddWithValue("store_id", storeId);
                    cmdDel.Parameters.AddWithValue("request_date", requestDate.Date);
                    cmdDel.Parameters.Add(new NpgsqlParameter("production_id", NpgsqlTypes.NpgsqlDbType.Uuid)
                    {
                        Value = (object?)productionId ?? DBNull.Value
                    });
                    await cmdDel.ExecuteNonQueryAsync();
                }

                if (recommendations.Any())
                {
                    const string insertSql = @"
                        INSERT INTO public.tbl_ocp_purchase_recommendations 
                        (company_id, store_id, request_date, production_id, supplier_id, item_id, item_name, shortage_qty, uom, last_pur_rate)
                        VALUES (@cid, @sid, @rdate, @pid, @supid, @itemid, @iname, @sqty, @uom, @lpr)";

                    using var cmdIns = new NpgsqlCommand(insertSql, conn, trans);
                    var pCid = cmdIns.Parameters.Add("cid", NpgsqlTypes.NpgsqlDbType.Uuid);
                    var pSid = cmdIns.Parameters.Add("sid", NpgsqlTypes.NpgsqlDbType.Uuid);
                    var pRdate = cmdIns.Parameters.Add("rdate", NpgsqlTypes.NpgsqlDbType.Date);
                    var pPid = cmdIns.Parameters.Add("pid", NpgsqlTypes.NpgsqlDbType.Uuid);
                    var pSupid = cmdIns.Parameters.Add("supid", NpgsqlTypes.NpgsqlDbType.Integer);
                    var pItemid = cmdIns.Parameters.Add("itemid", NpgsqlTypes.NpgsqlDbType.Integer);
                    var pIname = cmdIns.Parameters.Add("iname", NpgsqlTypes.NpgsqlDbType.Text);
                    var pSqty = cmdIns.Parameters.Add("sqty", NpgsqlTypes.NpgsqlDbType.Numeric);
                    var pUom = cmdIns.Parameters.Add("uom", NpgsqlTypes.NpgsqlDbType.Text);
                    var pLpr = cmdIns.Parameters.Add("lpr", NpgsqlTypes.NpgsqlDbType.Numeric);

                    await cmdIns.PrepareAsync();

                    foreach (var rec in recommendations)
                    {
                        pCid.Value = companyId;
                        pSid.Value = storeId;
                        pRdate.Value = requestDate.Date;
                        pPid.Value = (object?)productionId ?? DBNull.Value;
                        pSupid.Value = (object?)rec.SupplierId ?? DBNull.Value;
                        pItemid.Value = rec.ItemId;
                        pIname.Value = rec.ItemName;
                        pSqty.Value = rec.ShortageQty;
                        pUom.Value = (object?)rec.Uom ?? DBNull.Value;
                        pLpr.Value = rec.LastPurRate;
                        await cmdIns.ExecuteNonQueryAsync();
                    }
                }

                await trans.CommitAsync();
            }
            catch (Exception ex)
            {
                await trans.RollbackAsync();
                _logger.LogError(ex, "Failed to save purchase recommendations.");
                throw;
            }
        }

        public async Task<List<PurchaseRecommendationLine>> GetPurchaseRecommendationsAsync(
            Guid companyId,
            Guid storeId,
            DateTime requestDate,
            Guid? productionId)
        {
            var result = new List<PurchaseRecommendationLine>();
            try
            {
                using var conn = new NpgsqlConnection(_connectionString);
                await conn.OpenAsync();

                const string sql = @"
                    SELECT item_id, item_name, shortage_qty, uom, last_pur_rate, supplier_id
                    FROM public.tbl_ocp_purchase_recommendations
                    WHERE company_id = @cid AND store_id = @sid AND request_date = @rdate
                      AND (@pid IS NULL OR production_id = @pid)
                    ORDER BY item_name";

                using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("cid", companyId);
                cmd.Parameters.AddWithValue("sid", storeId);
                cmd.Parameters.AddWithValue("rdate", requestDate.Date);
                cmd.Parameters.Add(new NpgsqlParameter("pid", NpgsqlTypes.NpgsqlDbType.Uuid)
                {
                    Value = (object?)productionId ?? DBNull.Value
                });

                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    result.Add(new PurchaseRecommendationLine
                    {
                        ItemId = reader.GetInt32(0),
                        ItemName = reader.GetString(1),
                        ShortageQty = reader.GetDecimal(2),
                        Uom = reader.IsDBNull(3) ? null : reader.GetString(3),
                        LastPurRate = reader.IsDBNull(4) ? 0 : reader.GetDecimal(4),
                        SupplierId = reader.IsDBNull(5) ? null : reader.GetInt32(5)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to fetch purchase recommendations.");
            }
            return result;
        }

        public class PurchaseRecommendationLine
        {
            public int ItemId { get; set; }
            public string ItemName { get; set; }
            public decimal ShortageQty { get; set; }
            public string Uom { get; set; }
            public decimal LastPurRate { get; set; }
            public int? SupplierId { get; set; }
        }

        // ── Load Consolidated Demand from OCP (tblpurchaserequest / tbltranspurchaserequest) ──

        public async Task<List<ConsolidatedDemandLine>> LoadConsolidatedDemandAsync(DateTime deliveryDate, string categoryFilter = null, Guid? companyId = null, Guid? productionId = null, Guid? icingId = null, Guid? branchId = null)
        {
            _logger.LogInformation("Loading OCP consolidated demand for RequestDate: {Date:yyyy-MM-dd}, Category: {Category}", deliveryDate, categoryFilter ?? "All");
            var result = new List<ConsolidatedDemandLine>();
            try
            {
                using var conn = new NpgsqlConnection(_connectionString);
                await conn.OpenAsync();

                var loggedTenantId = _tenantAccessor.Current?.Id;

                // Consolidate: SUM(order_qty) across branches, icing-to-production, production-to-production, and orderform orders
                var sql = @"
                    WITH raw_requests AS (
                        -- 1. Branch Requests
                        SELECT
                            t.itemid,
                            t.order_qty,
                            r.prodbranch,
                            r.""CompanyId"",
                            r.productionid AS target_unit_id,
                            r.""TenantId"" AS request_tenant_id
                        FROM public.tbltranspurchaserequest t
                        JOIN public.tblpurchaserequest r     ON t.requestid = r.requestno
                                                            AND t.""TenantId"" = r.""TenantId""
                                                            AND t.""CompanyId"" = r.""CompanyId""
                        WHERE r.requestdate::date = @ddate
                          AND r.prodbranch IN ('P', 'I')

                        UNION ALL

                        -- 2. Icing to Production Requests
                        SELECT
                            t.itemid,
                            t.order_qty,
                            'P' AS prodbranch,
                            r.""CompanyId"",
                            r.productionid AS target_unit_id,
                            b.""TenantId"" AS request_tenant_id
                        FROM public.tbltransicingproductionrequest t
                        JOIN public.tblicingproductionrequest r ON t.requestid = r.requestno
                                                               AND t.""CompanyId"" = r.""CompanyId""
                                                               AND t.icingid = r.icingid
                        LEFT JOIN public.tblbranchmaster b   ON r.icingid = b.icingid 
                                                             AND r.""CompanyId"" = b.""CompanyId""
                                                             AND b.""TenantId"" = @loggedTenantId
                        WHERE r.requestdate::date = @ddate

                        UNION ALL

                        -- 3. Production to Production Requests
                        SELECT
                            t.itemid,
                            t.order_qty,
                            'P' AS prodbranch,
                            r.""CompanyId"",
                            r.toproductionid AS target_unit_id,
                            b.""TenantId"" AS request_tenant_id
                        FROM public.tbltransproductionproductionrequest t
                        JOIN public.tblproductionproductionrequest r ON t.requestid = r.requestno
                                                               AND t.""CompanyId"" = r.""CompanyId""
                                                               AND t.fromproductionid = r.fromproductionid
                        LEFT JOIN public.tblbranchmaster b   ON r.fromproductionid = b.productionid 
                                                             AND r.""CompanyId"" = b.""CompanyId""
                                                             AND b.""TenantId"" = @loggedTenantId
                        WHERE r.requestdate::date = @ddate

                        UNION ALL

                        -- 4. Orderform Orders
                        SELECT
                            i.itemid,
                            t.qty AS order_qty,
                            o.pbranch AS prodbranch,
                            o.""CompanyId"",
                            COALESCE(os.productionid, CASE WHEN o.pbranch = 'P' THEN bm.productionid ELSE bm.icingid END) AS target_unit_id,
                            o.""TenantId"" AS request_tenant_id
                        FROM public.tbltransorder t
                        JOIN public.tblorder o               ON t.orderid = o.orderid
                        LEFT JOIN public.tblordersummary os  ON o.orderid = os.orderid
                        LEFT JOIN public.tblbranchmaster bm  ON o.""TenantId"" = bm.""TenantId""
                        JOIN public.tblitems i               ON LOWER(TRIM(i.itemname)) = LOWER(TRIM(COALESCE(t.setnarration, t.itemtype)))
                                                            AND i.""CompanyId"" = o.""CompanyId""
                        WHERE o.deliverydate::date = @ddate
                          AND o.pbranch IN ('P', 'I')
                          AND (o.iscancel IS NULL OR o.iscancel != 1)
                    )
                    SELECT
                        i.itemid,
                        i.itemname,
                        COALESCE(c.category, 'General') AS category_name,
                        COALESCE(u.""UomName"", i.uom, 'PCS') AS uom_name,
                        COALESCE(i.minimumqty, 0)        AS production_buffer,
                        COALESCE(i.prodminqty, 0)        AS prod_min_qty,
                        COALESCE(SUM(r.order_qty), 0)    AS consolidated_qty,
                        r.prodbranch
                    FROM raw_requests r
                    JOIN public.tblitems i               ON r.itemid = i.itemid
                    LEFT JOIN public.tblcategory c       ON i.categoryid = c.categoryid
                    LEFT JOIN public.tbluom u            ON i.uom ~ '^[0-9]+$' AND i.uom::integer = u.""UnitId""
                    WHERE (@companyId IS NULL OR r.""CompanyId"" = @companyId)
                      AND (
                           (@productionId IS NULL AND @icingId IS NULL) OR
                           (@productionId IS NOT NULL AND r.prodbranch = 'P' AND r.target_unit_id = @productionId) OR
                           (@icingId IS NOT NULL AND r.prodbranch = 'I' AND r.target_unit_id = @icingId)
                          )
                      AND (@branchId IS NULL OR r.request_tenant_id = @branchId)
                      AND (@cat IS NULL OR c.category ILIKE @cat)
                    GROUP BY i.itemid, i.itemname, c.category, i.uom, u.""UomName"", i.minimumqty, i.prodminqty, r.prodbranch
                    ORDER BY c.category, i.itemname";

                using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("ddate", deliveryDate.Date);
                cmd.Parameters.Add(new NpgsqlParameter("companyId", NpgsqlTypes.NpgsqlDbType.Uuid)
                {
                    Value = companyId.HasValue ? companyId.Value : DBNull.Value
                });
                cmd.Parameters.Add(new NpgsqlParameter("productionId", NpgsqlTypes.NpgsqlDbType.Uuid)
                {
                    Value = productionId.HasValue ? productionId.Value : DBNull.Value
                });
                cmd.Parameters.Add(new NpgsqlParameter("icingId", NpgsqlTypes.NpgsqlDbType.Uuid)
                {
                    Value = icingId.HasValue ? icingId.Value : DBNull.Value
                });
                cmd.Parameters.Add(new NpgsqlParameter("branchId", NpgsqlTypes.NpgsqlDbType.Uuid)
                {
                    Value = branchId.HasValue ? branchId.Value : DBNull.Value
                });
                cmd.Parameters.Add(new NpgsqlParameter("loggedTenantId", NpgsqlTypes.NpgsqlDbType.Uuid)
                {
                    Value = loggedTenantId.HasValue ? loggedTenantId.Value : DBNull.Value
                });
                cmd.Parameters.Add(new NpgsqlParameter("cat", NpgsqlTypes.NpgsqlDbType.Text)
                {
                    Value = string.IsNullOrWhiteSpace(categoryFilter) ? DBNull.Value : (object)categoryFilter
                });

                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    result.Add(new ConsolidatedDemandLine
                    {
                        ItemId          = reader.GetInt32(0),
                        ItemName        = reader.GetString(1),
                        Category        = reader.GetString(2),
                        Uom             = reader.GetString(3),
                        ProductionBuffer= reader.GetDecimal(4),
                        ProdMinQty      = reader.GetDecimal(5),
                        ConsolidatedQty = reader.GetDecimal(6),
                        ProdBranch      = reader.GetString(7)
                    });
                }

                _logger.LogInformation("OCP demand loaded: {Count} item lines consolidated from branch and unit requests.", result.Count);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load OCP consolidated demand for date: {Date}", deliveryDate);
            }
            return result;
        }

        // ── FG Stock Lookup (from tblproductionqty — same source as ProductionStock_Report) ──

        public async Task<Dictionary<int, decimal>> GetAvailableFgStockAsync(List<int> itemIds, Guid? companyId = null, Guid? productionId = null)
        {
            var result = new Dictionary<int, decimal>();
            if (itemIds == null || itemIds.Count == 0)
            {
                _logger.LogInformation("GetAvailableFgStockAsync called with empty item list. Skipping DB query.");
                return result;
            }

            _logger.LogInformation("Fetching FG Stock from tblproductionqty for {Count} items. CompanyId={CompanyId}", itemIds.Count, companyId);
            try
            {
                using var conn = new NpgsqlConnection(_connectionString);
                await conn.OpenAsync();

                // Same query pattern as ProductionStock_Report.OnGetGenerateReportAsync
                // prod_qty in tblproductionqty holds the current in-hand stock quantity
                var sql = @"
                    SELECT p.itemid, COALESCE(MAX(p.prod_qty), 0) AS available_qty
                    FROM public.tblproductionqty p
                    JOIN public.tblitems i ON p.itemid = i.itemid
                    WHERE p.itemid = ANY(@ids)
                      AND (@companyId IS NULL OR i.""CompanyId"" = @companyId)
                      AND (@productionId IS NULL OR p.productionid = @productionId)
                    GROUP BY p.itemid";

                using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("ids", itemIds.ToArray());
                cmd.Parameters.Add(new NpgsqlParameter("companyId", NpgsqlTypes.NpgsqlDbType.Uuid)
                {
                    Value = companyId.HasValue ? companyId.Value : DBNull.Value
                });
                cmd.Parameters.Add(new NpgsqlParameter("productionId", NpgsqlTypes.NpgsqlDbType.Uuid)
                {
                    Value = productionId.HasValue ? productionId.Value : DBNull.Value
                });

                using var reader = await cmd.ExecuteReaderAsync();
                int matchCount = 0;
                while (await reader.ReadAsync())
                {
                    int itemId   = reader.GetInt32(0);
                    decimal qty  = reader.GetDecimal(1);
                    result[itemId] = qty < 0 ? 0 : qty;
                    matchCount++;
                }
                _logger.LogInformation("tblproductionqty query done. Found stock for {MatchCount}/{Total} items.", matchCount, itemIds.Count);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to fetch FG stock from tblproductionqty.");
            }
            return result;
        }

        public async Task<Dictionary<int, decimal>> GetAvailableIcingStockAsync(List<int> itemIds, Guid? companyId = null, Guid? icingId = null)
        {
            var result = new Dictionary<int, decimal>();
            if (itemIds == null || itemIds.Count == 0) return result;

            _logger.LogInformation("Fetching Icing Stock from tblicingstock for {Count} items.", itemIds.Count);
            try
            {
                using var conn = new NpgsqlConnection(_connectionString);
                await conn.OpenAsync();

                var sql = @"
                    SELECT s.itemid, COALESCE(MAX(s.icing_stock), 0) AS available_qty
                    FROM public.tblicingstock s
                    WHERE s.itemid = ANY(@ids)
                      AND (@companyId IS NULL OR s.""CompanyId"" = @companyId)
                      AND (@icingId IS NULL OR s.icingid = @icingId)
                    GROUP BY s.itemid";

                using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("ids", itemIds.ToArray());
                cmd.Parameters.Add(new NpgsqlParameter("companyId", NpgsqlTypes.NpgsqlDbType.Uuid)
                {
                    Value = companyId.HasValue ? companyId.Value : DBNull.Value
                });
                cmd.Parameters.Add(new NpgsqlParameter("icingId", NpgsqlTypes.NpgsqlDbType.Uuid)
                {
                    Value = icingId.HasValue ? icingId.Value : DBNull.Value
                });

                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    int itemId = reader.GetInt32(0);
                    decimal qty = reader.GetDecimal(1);
                    result[itemId] = qty < 0 ? 0 : qty;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to fetch Icing stock from tblicingstock.");
            }
            return result;
        }

        public async Task<Dictionary<int, FrozenStockInfo>> GetAvailableFrozenStockAsync(List<int> fgItemIds, Guid? companyId = null, Guid? unitId = null)
        {
            var result = new Dictionary<int, FrozenStockInfo>();
            if (fgItemIds == null || fgItemIds.Count == 0) return result;

            _logger.LogInformation("Fetching Frozen Stock from tblicingstock for {Count} FG items.", fgItemIds.Count);
            try
            {
                using var conn = new NpgsqlConnection(_connectionString);
                await conn.OpenAsync();

                // Frozen items are now checked in tblicingstock as per user request
                var sql = @"
                    SELECT m.""FGItemId"", 
                           fi.itemname as frozen_item_name,
                           COALESCE(s.icing_stock, 0) / NULLIF(m.""Quantity"", 0) as available_from_this
                    FROM public.tblfrozenfgmapping m
                    JOIN public.tblitems fi ON m.""FrozenItemId"" = fi.itemid
                    LEFT JOIN public.tblicingstock s ON m.""FrozenItemId"" = s.itemid 
                        AND (@unitId IS NULL OR s.icingid = @unitId)
                    WHERE m.""FGItemId"" = ANY(@ids)
                      AND (@companyId IS NULL OR m.""CompanyId"" = @companyId)
                      AND m.""IsActive"" = TRUE
                    ORDER BY m.""FGItemId""";

                using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("ids", fgItemIds.ToArray());
                cmd.Parameters.Add(new NpgsqlParameter("companyId", NpgsqlTypes.NpgsqlDbType.Uuid)
                {
                    Value = companyId.HasValue ? companyId.Value : DBNull.Value
                });
                cmd.Parameters.Add(new NpgsqlParameter("unitId", NpgsqlTypes.NpgsqlDbType.Uuid)
                {
                    Value = unitId.HasValue ? unitId.Value : DBNull.Value
                });

                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    int fgId = reader.GetInt32(0);
                    if (!result.ContainsKey(fgId)) result[fgId] = new FrozenStockInfo();
                    
                    var qty = reader.GetDecimal(2);
                    result[fgId].TotalQty += qty;
                    result[fgId].Breakdown.Add(new FrozenStockLine {
                        ItemName = reader.GetString(1),
                        AvailableQty = qty
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to fetch frozen stock mappings from tblicingstock.");
            }
            return result;
        }

        public class FrozenStockInfo
        {
            public decimal TotalQty { get; set; }
            public List<FrozenStockLine> Breakdown { get; set; } = new();
        }

        public class FrozenStockLine
        {
            public string ItemName { get; set; }
            public decimal AvailableQty { get; set; }
        }

        // ── Duplicate Plan Check ──────────────────────────────────────────────────

        public async Task<int?> CheckExistingPlanAsync(DateTime deliveryDate)
        {
            _logger.LogInformation("Checking for existing plan for DeliveryDate: {DeliveryDate:yyyy-MM-dd}", deliveryDate);
            try
            {
                using var conn = new NpgsqlConnection(_connectionString);
                await conn.OpenAsync();

                var sql = @"SELECT ""PlanId"" FROM ""OCP_ProductionPlan_Header"" WHERE ""DeliveryDate"" = @ddate LIMIT 1";
                using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("ddate", deliveryDate.Date);

                var res = await cmd.ExecuteScalarAsync();
                if (res != null && res != DBNull.Value)
                {
                    _logger.LogWarning("Existing production plan found! PlanId = {PlanId}", res);
                    return Convert.ToInt32(res);
                }
                
                _logger.LogInformation("No existing plan found. Safe to generate.");
                return null;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error checking for existing plan.");
                return null;
            }
        }

        public async Task<int?> CheckExistingPlanForUnitAsync(DateTime deliveryDate, Guid? productionId)
        {
            _logger.LogInformation("Checking for existing plan for DeliveryDate: {DeliveryDate:yyyy-MM-dd} and ProductionId: {ProdId}", deliveryDate, productionId);
            try
            {
                using var conn = new NpgsqlConnection(_connectionString);
                await conn.OpenAsync();

                var sql = @"
                    SELECT ""PlanId"" 
                    FROM ""OCP_ProductionPlan_Header"" 
                    WHERE ""DeliveryDate"" = @ddate 
                      AND (""ProductionId"" = @productionId OR (""ProductionId"" IS NULL AND @productionId IS NULL))
                    LIMIT 1";
                using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("ddate", deliveryDate.Date);
                cmd.Parameters.AddWithValue("productionId", productionId.HasValue ? (object)productionId.Value : DBNull.Value);

                var res = await cmd.ExecuteScalarAsync();
                if (res != null && res != DBNull.Value)
                {
                    _logger.LogWarning("Existing production plan found for unit! PlanId = {PlanId}", res);
                    return Convert.ToInt32(res);
                }
                
                _logger.LogInformation("No existing plan found for unit. Safe to generate.");
                return null;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error checking for existing plan by unit.");
                return null;
            }
        }

        // ── Generate Production Plan ──────────────────────────────────────────────

        public async Task<int> GenerateProductionPlanAsync(
            DateTime deliveryDate,
            DateTime planDate,
            Guid userId,
            Guid? productionId,
            List<ProductionPlanLine> lines)
        {
            _logger.LogInformation("Generating Production Plan for DeliveryDate: {DeliveryDate:yyyy-MM-dd}. {Count} items to plan.", deliveryDate, lines.Count);
            using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();

            using var trans = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            try
            {
                // 0. (Removed) We no longer delete existing plans.
                // We now support incremental step-by-step planning (multiple plans per day).

                // 1. Insert header
                _logger.LogInformation("Inserting Plan Header...");
                var headerSql = @"
                    INSERT INTO ""OCP_ProductionPlan_Header""
                        (""PlanDate"", ""DeliveryDate"", ""CreatedBy"", ""CreatedDate"", ""Status"", ""ProductionId"")
                    VALUES (@planDate, @delivDate, @uid, CURRENT_TIMESTAMP, 'Planned', @productionId)
                    RETURNING ""PlanId""";

                int planId;
                using (var cmd = new NpgsqlCommand(headerSql, conn, trans))
                {
                    cmd.Parameters.AddWithValue("planDate",  planDate.Date);
                    cmd.Parameters.AddWithValue("delivDate", deliveryDate.Date);
                    cmd.Parameters.AddWithValue("uid", userId == Guid.Empty ? (object)DBNull.Value : userId);
                    cmd.Parameters.AddWithValue("productionId", productionId.HasValue ? (object)productionId.Value : DBNull.Value);
                    planId = Convert.ToInt32(await cmd.ExecuteScalarAsync());
                }
                _logger.LogInformation("Plan Header inserted successfully. PlanId = {PlanId}", planId);

                // 2. Insert detail rows
                _logger.LogInformation("Inserting {Count} Detail Lines...", lines.Count);
                var detailSql = @"
                    INSERT INTO ""OCP_ProductionPlan_Detail""
                        (""PlanId"", ""ItemId"", ""DemandQty"", ""AvailableQty"", ""ProductionQty"", ""PlannedQty"", ""PendingQty"")
                    VALUES (@planId, @itemId, @demandQty, @availQty, @prodQty, @plannedQty, @pendingQty)";

                using var cmdDet = new NpgsqlCommand(detailSql, conn, trans);
                var pPlanId    = cmdDet.Parameters.Add("planId",     NpgsqlTypes.NpgsqlDbType.Integer);
                var pItemId    = cmdDet.Parameters.Add("itemId",     NpgsqlTypes.NpgsqlDbType.Integer);
                var pDemandQty = cmdDet.Parameters.Add("demandQty",  NpgsqlTypes.NpgsqlDbType.Numeric);
                var pAvailQty  = cmdDet.Parameters.Add("availQty",   NpgsqlTypes.NpgsqlDbType.Numeric);
                var pProdQty   = cmdDet.Parameters.Add("prodQty",    NpgsqlTypes.NpgsqlDbType.Numeric);
                var pPlannedQty = cmdDet.Parameters.Add("plannedQty", NpgsqlTypes.NpgsqlDbType.Numeric);
                var pPendingQty = cmdDet.Parameters.Add("pendingQty", NpgsqlTypes.NpgsqlDbType.Numeric);

                await cmdDet.PrepareAsync();
                foreach (var line in lines)
                {
                    pPlanId.Value     = planId;
                    pItemId.Value     = line.ItemId;
                    pDemandQty.Value  = line.DemandQty;
                    pAvailQty.Value   = line.AvailableQty;
                    pProdQty.Value    = line.ProductionQty;
                    pPlannedQty.Value = line.PlannedQty;
                    pPendingQty.Value = line.PendingQty;
                    await cmdDet.ExecuteNonQueryAsync();
                }

                // 3. Audit log
                _logger.LogInformation("Logging Audit Trail...");
                await _audit.LogAuditTrailAsync(conn, trans, "OCP_ProductionPlan", "GENERATE", planId, userId,
                    null, $"Production Plan generated for DeliveryDate={deliveryDate:yyyy-MM-dd}");

                await trans.CommitAsync();
                _logger.LogInformation("Production Plan Unit of Work committed successfully. PlanId = {PlanId}", planId);
                return planId;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Transaction rolled back due to error during Production Plan generation.");
                await trans.RollbackAsync();
                await _audit.InsertSystemErrorLogAsync("OCP_ProductionPlan", userId, ex);
                throw;
            }
        }

        public async Task<string> GenerateAutoStockRequestAsync(int planId, Guid userId)
        {
            var companyId = _tenantAccessor.Current?.CompanyId ?? Guid.Empty;
            var tenantId = _tenantAccessor.Current?.Id ?? Guid.Empty;

            _logger.LogInformation("Attempting auto stock request for PlanId: {PlanId}", planId);

            var requirement = await GetMaterialRequirementAsync(planId);
            var shortages = requirement.RawMaterials.Where(r => r.Shortage > 0).ToList();

            if (!shortages.Any())
            {
                _logger.LogInformation("No shortages found for PlanId: {PlanId}. Skipping stock request.", planId);
                return null;
            }

            using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();
            using var trans = await conn.BeginTransactionAsync();

            try
            {
                // 1. Get next Request No
                const string seqSql = @"
                    SELECT COALESCE(MAX(CAST(""RequestNo"" AS INTEGER)), 0) + 1
                    FROM public.tblproductionstockrequest
                    WHERE ""TenantId"" = @TenantId AND ""CompanyId"" = @CompanyId";
                
                string requestNo;
                using (var cmd = new NpgsqlCommand(seqSql, conn, trans))
                {
                    cmd.Parameters.AddWithValue("@TenantId", tenantId);
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    requestNo = (await cmd.ExecuteScalarAsync())?.ToString() ?? "1";
                }

                // 2. Get Branch Details
                string branchCode = "Unknown";
                string prodBranchName = "Production";
                Guid? storeId = null;

                const string branchSql = @"
                    SELECT b.""BranchCode"", b.storeid, p.productionname 
                    FROM public.tblbranchmaster b
                    LEFT JOIN public.tblproduction p ON b.productionid = p.productionid
                    WHERE b.""TenantId"" = @TenantId
                    LIMIT 1";

                using (var cmd = new NpgsqlCommand(branchSql, conn, trans))
                {
                    cmd.Parameters.AddWithValue("@TenantId", tenantId);
                    using var reader = await cmd.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        branchCode = reader.IsDBNull(0) ? "Unknown" : reader.GetString(0);
                        if (!reader.IsDBNull(1)) storeId = reader.GetGuid(1);
                        prodBranchName = reader.IsDBNull(2) ? "Production" : reader.GetString(2);
                    }
                }

                // 3. Get User Name for RequestBy
                string userName = "OCP Auto System";
                const string userSql = @"SELECT ""UserName"" FROM public.""Users"" WHERE ""UserId"" = @uid";
                using (var cmdUser = new NpgsqlCommand(userSql, conn, trans))
                {
                    cmdUser.Parameters.AddWithValue("uid", userId);
                    var res = await cmdUser.ExecuteScalarAsync();
                    if (res != null && res != DBNull.Value) userName = res.ToString();
                }

                // 4. Insert Header
                decimal totalQty = shortages.Sum(s => s.Shortage);
                DateTime now = DateTime.Now;

                const string headerSql = @"
                    INSERT INTO public.tblproductionstockrequest
                    (
                        ""RequestNo"", ""RequestDate"", ""TotalQty"", ""Status"", ""IsCancel"", ""IsAccepted"",
                        ""CompanyId"", ""TenantId"", ""RequestBy"", ""ProdBranch"", ""EntryTime"",
                        ""RequestEntryTime"", ""Branch"", ""StoreId"", ""Department""
                    )
                    VALUES
                    (
                        @RequestNo, @RequestDate, @TotalQty, 'request sent', 0, 0,
                        @CompanyId, @TenantId, @RequestBy, @ProdBranch, NOW(),
                        @EntryTimeStr, @Branch, @StoreId, 'OCP Auto'
                    )";

                using (var cmd = new NpgsqlCommand(headerSql, conn, trans))
                {
                    cmd.Parameters.AddWithValue("@RequestNo", requestNo);
                    cmd.Parameters.AddWithValue("@RequestDate", now.Date);
                    cmd.Parameters.AddWithValue("@TotalQty", totalQty);
                    cmd.Parameters.AddWithValue("@CompanyId", companyId);
                    cmd.Parameters.AddWithValue("@TenantId", tenantId);
                    cmd.Parameters.AddWithValue("@RequestBy", userName);
                    cmd.Parameters.AddWithValue("@ProdBranch", prodBranchName);
                    cmd.Parameters.AddWithValue("@EntryTimeStr", now.ToString("hh:mm tt"));
                    cmd.Parameters.AddWithValue("@Branch", branchCode);
                    cmd.Parameters.AddWithValue("@StoreId", (object?)storeId ?? DBNull.Value);
                    await cmd.ExecuteNonQueryAsync();
                }

                // 5. Insert Details
                const string detailSql = @"
                    INSERT INTO public.tbltransproductionstockrequest
                    (
                        ""RequestId"", ""CategoryId"", ""ItemId"", ""Units"",
                        ""Received_Qty"", ""Order_Qty"", ""TenantId"",
                        ""IsTransfer"", ""OrderDate"", ""DelayDate"", ""CompanyId""
                    )
                    VALUES
                    (
                        @RequestId, @CategoryId, @ItemId, @Units,
                        0, @OrderQty, @TenantId,
                        0, @OrderDate, @DelayDate, @CompanyId
                    )";

                using (var cmdDet = new NpgsqlCommand(detailSql, conn, trans))
                {
                    var pRid = cmdDet.Parameters.Add("RequestId", NpgsqlTypes.NpgsqlDbType.Varchar);
                    var pCid = cmdDet.Parameters.Add("CategoryId", NpgsqlTypes.NpgsqlDbType.Integer);
                    var pIid = cmdDet.Parameters.Add("ItemId", NpgsqlTypes.NpgsqlDbType.Integer);
                    var pUnits = cmdDet.Parameters.Add("Units", NpgsqlTypes.NpgsqlDbType.Varchar);
                    var pOqty = cmdDet.Parameters.Add("OrderQty", NpgsqlTypes.NpgsqlDbType.Numeric);
                    var pTid = cmdDet.Parameters.Add("TenantId", NpgsqlTypes.NpgsqlDbType.Uuid);
                    var pOdate = cmdDet.Parameters.Add("OrderDate", NpgsqlTypes.NpgsqlDbType.Date);
                    var pDdate = cmdDet.Parameters.Add("DelayDate", NpgsqlTypes.NpgsqlDbType.Date);
                    var pCompId = cmdDet.Parameters.Add("CompanyId", NpgsqlTypes.NpgsqlDbType.Uuid);

                    await cmdDet.PrepareAsync();

                    foreach (var s in shortages)
                    {
                        pRid.Value = requestNo;
                        pCid.Value = s.CategoryId;
                        pIid.Value = s.IngredientId;
                        pUnits.Value = s.Uom ?? "Nos";
                        pOqty.Value = s.Shortage;
                        pTid.Value = tenantId;
                        pOdate.Value = now.Date;
                        pDdate.Value = now.Date; // Auto request usually means immediate need
                        pCompId.Value = companyId;
                        await cmdDet.ExecuteNonQueryAsync();
                    }
                }

                await trans.CommitAsync();
                _logger.LogInformation("Auto Stock Request {RequestNo} created for Plan {PlanId}", requestNo, planId);
                return requestNo;
            }
            catch (Exception ex)
            {
                await trans.RollbackAsync();
                _logger.LogError(ex, "Failed to generate auto stock request for plan {PlanId}", planId);
                return null;
            }
        }

        public async Task<List<ProductionPlanLine>> GetProductionPlanDetailsAsync(int planId)
        {
            var lines = new List<ProductionPlanLine>();
            try
            {
                using var conn = new NpgsqlConnection(_connectionString);
                await conn.OpenAsync();
                const string sql = @"
                    SELECT ""ItemId"", ""DemandQty"", ""AvailableQty"", ""ProductionQty"",
                           COALESCE(""PlannedQty"", ""ProductionQty""),
                           COALESCE(""PendingQty"", 0)
                    FROM   ""OCP_ProductionPlan_Detail""
                    WHERE  ""PlanId"" = @pid";
                using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("pid", planId);
                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    lines.Add(new ProductionPlanLine
                    {
                        ItemId        = reader.GetInt32(0),
                        DemandQty     = reader.GetDecimal(1),
                        AvailableQty  = reader.GetDecimal(2),
                        ProductionQty = reader.GetDecimal(3),
                        PlannedQty    = reader.GetDecimal(4),
                        PendingQty    = reader.GetDecimal(5)
                    });
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error fetching plan details for plan {Id}", planId); }
            return lines;
        }

        public async Task<Dictionary<int, decimal>> GetCumulativePlannedQuantitiesAsync(DateTime deliveryDate)
        {
            var result = new Dictionary<int, decimal>();
            try
            {
                using var conn = new NpgsqlConnection(_connectionString);
                await conn.OpenAsync();
                const string sql = @"
                    SELECT d.""ItemId"", SUM(COALESCE(d.""PlannedQty"", d.""ProductionQty""))
                    FROM   public.""OCP_ProductionPlan_Detail"" d
                    JOIN   public.""OCP_ProductionPlan_Header"" h ON d.""PlanId"" = h.""PlanId""
                    WHERE  h.""DeliveryDate"" = @ddate
                    GROUP BY d.""ItemId""";
                using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("ddate", deliveryDate.Date);
                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    result[reader.GetInt32(0)] = reader.GetDecimal(1);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting cumulative planned quantities for {Date:yyyy-MM-dd}", deliveryDate);
            }
            return result;
        }

        // ── Data Transfer Objects ─────────────────────────────────────────────────

        public class ConsolidatedDemandLine
        {
            public int     ItemId          { get; set; }
            public string  ItemName        { get; set; }
            public string  Category        { get; set; }
            public string  Uom             { get; set; }
            public decimal ProductionBuffer { get; set; }
            public decimal ProdMinQty      { get; set; }
            public decimal ConsolidatedQty { get; set; }
            public string  ProdBranch      { get; set; }
        }

        public class ProductionPlanLine
        {
            public int     ItemId         { get; set; }
            public decimal DemandQty      { get; set; }
            public decimal AvailableQty   { get; set; }
            public decimal ProductionQty  { get; set; }
            /// <summary>Qty OCP committed to produce in this plan run. 0 = default (treated as full).</summary>
            public decimal PlannedQty     { get; set; }
            /// <summary>Unproduced remainder stored for reference: ProductionQty − PlannedQty.</summary>
            public decimal PendingQty     { get; set; }
        }

        /// <summary>
        /// Represents a single line in the material requirement breakdown.
        /// </summary>
        public class MaterialRequirementLine
        {
            public int IngredientId { get; set; }
            public int CategoryId { get; set; }
            public string IngredientName { get; set; } = string.Empty;
            public decimal RequiredQty { get; set; }
            public decimal CurrentStock { get; set; }
            public decimal Shortage => Math.Max(0, RequiredQty - CurrentStock);
            public string Uom { get; set; } = "Nos";
            public decimal LastPurchaseRate { get; set; }
            public decimal EstimatedCost => RequiredQty * LastPurchaseRate;
        }

        /// <summary>
        /// Represents a header record in the production plan list.
        /// </summary>
        public class ProductionPlanHeader
        {
            public int PlanId { get; set; }
            public DateTime PlanDate { get; set; }
            public DateTime DeliveryDate { get; set; }
            public string Status { get; set; } = string.Empty;
            public int ItemCount { get; set; }
            public string CreatedBy { get; set; } = string.Empty;
            public Guid? ProductionId { get; set; }
            public string ProductionName { get; set; } = "Global (All)";
        }

        /// <summary>
        /// Fetches a list of production plans for the current company.
        /// </summary>
        public async Task<List<ProductionPlanHeader>> GetProductionPlanListAsync(DateTime? fromDate = null, DateTime? toDate = null)
        {
            var plans = new List<ProductionPlanHeader>();
            
            try
            {
                await using var con = new NpgsqlConnection(_connectionString);
                await con.OpenAsync();

                const string sql = @"
                    SELECT 
                        h.""PlanId"", 
                        h.""PlanDate"", 
                        h.""DeliveryDate"", 
                        h.""Status"",
                        (SELECT COUNT(*) FROM ""OCP_ProductionPlan_Detail"" d WHERE d.""PlanId"" = h.""PlanId"") AS ItemCount,
                        h.""ProductionId"",
                        p.productionname
                    FROM ""OCP_ProductionPlan_Header"" h
                    LEFT JOIN public.tblproduction p ON h.""ProductionId"" = p.productionid
                    WHERE (@FromDate IS NULL OR h.""PlanDate""::date >= @FromDate)
                      AND (@ToDate IS NULL OR h.""PlanDate""::date <= @ToDate)
                    ORDER BY h.""PlanDate"" DESC, h.""PlanId"" DESC
                    LIMIT 100;";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.Add(new NpgsqlParameter("@FromDate", NpgsqlTypes.NpgsqlDbType.Date) { Value = fromDate.HasValue ? (object)fromDate.Value.Date : DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("@ToDate", NpgsqlTypes.NpgsqlDbType.Date) { Value = toDate.HasValue ? (object)toDate.Value.Date : DBNull.Value });

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    plans.Add(new ProductionPlanHeader
                    {
                        PlanId = reader.GetInt32(0),
                        PlanDate = reader.GetDateTime(1),
                        DeliveryDate = reader.GetDateTime(2),
                        Status = reader.GetString(3),
                        ItemCount = reader.GetInt32(4),
                        ProductionId = reader.IsDBNull(5) ? (Guid?)null : reader.GetGuid(5),
                        ProductionName = reader.IsDBNull(6) ? "Global (All)" : reader.GetString(6)
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching Production Plan list.");
            }
            return plans;
        }

        /// <summary>
        /// Represents a planned finished good item.
        /// </summary>
        public class PlannedItemLine
        {
            public int ItemId { get; set; }
            public string ItemName { get; set; } = string.Empty;
            public decimal PlannedQty { get; set; }
            public string Uom { get; set; } = "Nos";
        }

        /// <summary>
        /// Represents a group of material requirements for a specific finished good category.
        /// </summary>
        public class CategoryRequirementGroup
        {
            public string CategoryName { get; set; } = string.Empty;
            public List<MaterialRequirementLine> RawMaterials { get; set; } = new();
            public decimal TotalEstimatedCost => RawMaterials.Sum(r => r.EstimatedCost);
        }

        /// <summary>
        /// Represents the complete material requirement result, including planned items and categorized raw materials.
        /// </summary>
        public class MaterialRequirementResult
        {
            public List<PlannedItemLine> PlannedItems { get; set; } = new List<PlannedItemLine>();
            public List<CategoryRequirementGroup> CategoryGroups { get; set; } = new List<CategoryRequirementGroup>();
            public List<MaterialRequirementLine> RawMaterials { get; set; } = new List<MaterialRequirementLine>(); // Consolidated list
        }

        /// <summary>
        /// Calculates the raw materials needed for a specific production plan.
        /// Performs a BOM explosion by joining details with recipes.
        /// </summary>
        public async Task<MaterialRequirementResult> GetMaterialRequirementAsync(int planId)
        {
            var result = new MaterialRequirementResult();
            var companyId = _tenantAccessor.Current?.CompanyId ?? Guid.Empty;

            if (planId <= 0 || companyId == Guid.Empty) return result;

            try
            {
                await using var con = new NpgsqlConnection(_connectionString);
                await con.OpenAsync();

                // 1. Fetch Planned Items (Finished Goods)
                const string plannedSql = @"
                    SELECT 
                        d.""ItemId"", 
                        i.""itemname"", 
                        d.""ProductionQty"",
                        COALESCE(u.""UomName"", 'Nos')
                    FROM public.""OCP_ProductionPlan_Detail"" d
                    JOIN public.tblitems i ON d.""ItemId"" = i.itemid
                    LEFT JOIN public.tbluom u ON (CASE WHEN i.uom ~ '^[0-9]+$' THEN CAST(i.uom AS INTEGER) ELSE NULL END) = u.""UnitId""
                    WHERE d.""PlanId"" = @PlanId
                    ORDER BY i.""itemname"";";

                await using (var cmdPlanned = new NpgsqlCommand(plannedSql, con))
                {
                    cmdPlanned.Parameters.AddWithValue("@PlanId", planId);
                    await using var readerPlanned = await cmdPlanned.ExecuteReaderAsync();
                    while (await readerPlanned.ReadAsync())
                    {
                        result.PlannedItems.Add(new PlannedItemLine
                        {
                            ItemId = readerPlanned.GetInt32(0),
                            ItemName = readerPlanned.GetString(1),
                            PlannedQty = readerPlanned.GetDecimal(2),
                            Uom = readerPlanned.IsDBNull(3) ? "Nos" : readerPlanned.GetString(3)
                        });
                    }
                }

                // 0. Fetch Header to get ProductionId
                Guid? productionId = null;
                const string headerSql = @"SELECT ""ProductionId"" FROM ""OCP_ProductionPlan_Header"" WHERE ""PlanId"" = @PlanId";
                await using (var cmdH = new NpgsqlCommand(headerSql, con))
                {
                    cmdH.Parameters.AddWithValue("@PlanId", planId);
                    var hRes = await cmdH.ExecuteScalarAsync();
                    if (hRes != null && hRes != DBNull.Value) productionId = (Guid)hRes;
                }

                // 2. Fetch Exploded BOM (Raw Materials) grouped by Category
                const string rmSql = @"
                    WITH PlanItems AS (
                        SELECT d.""ItemId"", d.""ProductionQty"" AS planned_qty, COALESCE(c.category, 'General') as category_name
                        FROM public.""OCP_ProductionPlan_Detail"" d
                        JOIN public.tblitems i ON d.""ItemId"" = i.itemid
                        LEFT JOIN public.tblcategory c ON i.categoryid = c.categoryid
                        WHERE d.""PlanId"" = @PlanId
                    ),
                    MappedProduction AS (
                        -- If FG is linked to frozen items, we explode materials for the Frozen items
                        SELECT 
                            pi.category_name,
                            m.""FrozenItemId"" AS effective_item_id,
                            pi.planned_qty * m.""Quantity"" AS effective_qty
                        FROM PlanItems pi
                        JOIN public.tblfrozenfgmapping m ON pi.""ItemId"" = m.""FGItemId"" AND m.""IsActive"" = TRUE
                        
                        UNION ALL
                        
                        -- If FG has no frozen mapping, we explode materials for the FG itself
                        SELECT 
                            pi.category_name,
                            pi.""ItemId"" AS effective_item_id,
                            pi.planned_qty AS effective_qty
                        FROM PlanItems pi
                        WHERE NOT EXISTS (SELECT 1 FROM public.tblfrozenfgmapping m WHERE m.""FGItemId"" = pi.""ItemId"" AND m.""IsActive"" = TRUE)
                    ),
                    ExplodedBOM AS (
                        SELECT 
                            mp.category_name,
                            trs.semiitemid AS IngredientId,
                            COALESCE(SUM(
                                (CAST(mp.effective_qty AS numeric) / 
                                 CASE WHEN rs.totalqty > 0 THEN CAST(rs.totalqty AS numeric) ELSE 1 END) 
                                * CAST(trs.recqty AS numeric)
                            ), 0) AS TotalRequired
                        FROM MappedProduction mp
                        JOIN public.tblrecipesetting rs ON mp.effective_item_id = rs.itemid
                        JOIN public.tbltransrecipesetting trs ON rs.recipesettingid = trs.recipesettingid
                        GROUP BY mp.category_name, trs.semiitemid
                    )
                    SELECT 
                        eb.category_name,
                        eb.IngredientId,
                        ing.""IngredientName"",
                        eb.TotalRequired,
                        COALESCE(ps.quantity, 0) AS CurrentStock,
                        COALESCE(u.""UomName"", 'Nos') AS Uom,
                        COALESCE(ing.""LastPurRate"", 0) AS LastPurRate,
                        COALESCE(ing.""IngCatID"", 0) AS CategoryId
                    FROM ExplodedBOM eb
                    JOIN public.tblingridents ing ON eb.IngredientId = ing.""IngridID""
                    LEFT JOIN public.tbluom u ON (CASE WHEN ing.""Units"" ~ '^[0-9]+$' THEN CAST(ing.""Units"" AS INTEGER) ELSE NULL END) = u.""UnitId""
                    LEFT JOIN (
                        SELECT itemid, SUM(quantity) AS quantity
                        FROM public.tblproductionstoreqty
                        WHERE ""CompanyId"" = @CompanyId
                          AND (@ProductionId IS NULL OR productionid = @ProductionId)
                        GROUP BY itemid
                    ) ps ON eb.IngredientId = ps.itemid 
                    ORDER BY eb.category_name, ing.""IngredientName"";";

                await using (var cmdRm = new NpgsqlCommand(rmSql, con))
                {
                    cmdRm.Parameters.AddWithValue("@PlanId", planId);
                    cmdRm.Parameters.AddWithValue("@CompanyId", companyId);
                    cmdRm.Parameters.Add(new NpgsqlParameter("@ProductionId", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = (object?)productionId ?? DBNull.Value });

                    await using var readerRm = await cmdRm.ExecuteReaderAsync();
                    CategoryRequirementGroup currentGroup = null;

                    while (await readerRm.ReadAsync())
                    {
                        string catName = readerRm.GetString(0);
                        var line = new MaterialRequirementLine
                        {
                            IngredientId = readerRm.GetInt32(1),
                            IngredientName = readerRm.GetString(2),
                            RequiredQty = readerRm.GetDecimal(3),
                            CurrentStock = readerRm.GetDecimal(4),
                            Uom = readerRm.GetString(5),
                            LastPurchaseRate = readerRm.GetDecimal(6),
                            CategoryId = readerRm.GetInt32(7)
                        };

                        // Add to consolidated list for dashboard
                        var existingConsolidated = result.RawMaterials.FirstOrDefault(r => r.IngredientId == line.IngredientId);
                        if (existingConsolidated == null)
                        {
                            result.RawMaterials.Add(new MaterialRequirementLine
                            {
                                IngredientId = line.IngredientId,
                                CategoryId = line.CategoryId,
                                IngredientName = line.IngredientName,
                                RequiredQty = line.RequiredQty,
                                CurrentStock = line.CurrentStock,
                                Uom = line.Uom,
                                LastPurchaseRate = line.LastPurchaseRate
                            });
                        }
                        else
                        {
                            existingConsolidated.RequiredQty += line.RequiredQty;
                        }

                        // Add to categorized groups
                        if (currentGroup == null || currentGroup.CategoryName != catName)
                        {
                            currentGroup = new CategoryRequirementGroup { CategoryName = catName };
                            result.CategoryGroups.Add(currentGroup);
                        }
                        currentGroup.RawMaterials.Add(line);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching material requirements for Plan: {PlanId}", planId);
            }

            return result;
        }
        /// <summary>
        /// Represents the material requirement breakdown for a specific branch.
        /// </summary>
        public class BranchMaterialRequirement
        {
            public string BranchName { get; set; } = string.Empty;
            public List<BranchItemRequirement> Items { get; set; } = new();
        }

        public class BranchItemRequirement
        {
            public string ItemName { get; set; } = string.Empty;
            public decimal Quantity { get; set; }
            public List<MaterialRequirementLine> Ingredients { get; set; } = new();
        }

        public class DetailedMaterialRequirementResult
        {
            public List<BranchMaterialRequirement> BranchRequirements { get; set; } = new();
        }

        public async Task<DetailedMaterialRequirementResult> GetDetailedMaterialRequirementAsync(int planId)
        {
            var result = new DetailedMaterialRequirementResult();
            var companyId = _tenantAccessor.Current?.CompanyId ?? Guid.Empty;

            if (planId <= 0 || companyId == Guid.Empty) return result;

            try
            {
                await using var con = new NpgsqlConnection(_connectionString);
                await con.OpenAsync();

                // First, get the plan header info to know the date and production center
                DateTime deliveryDate;
                Guid? productionId = null;
                const string headerInfoSql = @"SELECT ""DeliveryDate"", ""ProductionId"" FROM ""OCP_ProductionPlan_Header"" WHERE ""PlanId"" = @PlanId";
                await using (var cmdHeader = new NpgsqlCommand(headerInfoSql, con))
                {
                    cmdHeader.Parameters.AddWithValue("@PlanId", planId);
                    await using var readerHeader = await cmdHeader.ExecuteReaderAsync();
                    if (await readerHeader.ReadAsync())
                    {
                        deliveryDate = readerHeader.GetDateTime(0);
                        productionId = readerHeader.IsDBNull(1) ? null : readerHeader.GetGuid(1);
                    }
                    else return result;
                }

                const string sql = @"
                    WITH EffectiveProduction AS (
                        -- Use mapped frozen items if they exist
                        SELECT 
                            b.""BranchName"",
                            i.itemid as OriginalFGId,
                            i.itemname as OriginalFGName,
                            m.""FrozenItemId"" as ProduceItemId,
                            fi.itemname as ProduceItemName,
                            t.order_qty * m.""Quantity"" as ProduceQty
                        FROM public.""OCP_ProductionPlan_Header"" h
                        JOIN public.""OCP_ProductionPlan_Detail"" d ON h.""PlanId"" = d.""PlanId""
                        JOIN public.tblitems i ON d.""ItemId"" = i.itemid
                        JOIN public.tbltranspurchaserequest t ON i.itemid = t.itemid
                        JOIN public.tblpurchaserequest r ON t.requestid = r.requestno AND t.""CompanyId"" = r.""CompanyId""
                        JOIN public.tblbranchmaster b ON r.""TenantId"" = b.""TenantId"" AND r.""CompanyId"" = b.""CompanyId""
                        JOIN public.tblfrozenfgmapping m ON i.itemid = m.""FGItemId"" AND m.""IsActive"" = TRUE
                        JOIN public.tblitems fi ON m.""FrozenItemId"" = fi.itemid
                        WHERE h.""PlanId"" = @PlanId
                          AND r.requestdate::date = h.""DeliveryDate""
                          AND r.prodbranch IN ('P', 'I')
                          AND r.""CompanyId"" = @CompanyId
                          AND (@ProductionId IS NULL OR b.productionid = @ProductionId OR b.icingid = @ProductionId)

                        UNION ALL

                        -- Use FG itself if no frozen mapping exists
                        SELECT 
                            b.""BranchName"",
                            i.itemid as OriginalFGId,
                            i.itemname as OriginalFGName,
                            i.itemid as ProduceItemId,
                            i.itemname as ProduceItemName,
                            t.order_qty as ProduceQty
                        FROM public.""OCP_ProductionPlan_Header"" h
                        JOIN public.""OCP_ProductionPlan_Detail"" d ON h.""PlanId"" = d.""PlanId""
                        JOIN public.tblitems i ON d.""ItemId"" = i.itemid
                        JOIN public.tbltranspurchaserequest t ON i.itemid = t.itemid
                        JOIN public.tblpurchaserequest r ON t.requestid = r.requestno AND t.""CompanyId"" = r.""CompanyId""
                        JOIN public.tblbranchmaster b ON r.""TenantId"" = b.""TenantId"" AND r.""CompanyId"" = b.""CompanyId""
                        WHERE h.""PlanId"" = @PlanId
                          AND r.requestdate::date = h.""DeliveryDate""
                          AND r.prodbranch IN ('P', 'I')
                          AND r.""CompanyId"" = @CompanyId
                          AND (@ProductionId IS NULL OR b.productionid = @ProductionId OR b.icingid = @ProductionId)
                          AND NOT EXISTS (SELECT 1 FROM public.tblfrozenfgmapping m WHERE m.""FGItemId"" = i.itemid AND m.""IsActive"" = TRUE)
                    )
                    SELECT 
                        ep.""BranchName"",
                        ep.ProduceItemName as ItemName,
                        ep.ProduceQty as Quantity,
                        ing.""IngredientName"",
                        trs.recqty,
                        rs.totalqty as RecipeTotalQty,
                        ing.""IngridID"",
                        COALESCE(u.""UomName"", 'Nos') as Uom
                    FROM EffectiveProduction ep
                    JOIN public.tblrecipesetting rs ON ep.ProduceItemId = rs.itemid
                    JOIN public.tbltransrecipesetting trs ON rs.recipesettingid = trs.recipesettingid
                    JOIN public.tblingridents ing ON trs.semiitemid = ing.""IngridID""
                    LEFT JOIN public.tbluom u ON (CASE WHEN ing.""Units"" ~ '^[0-9]+$' THEN CAST(ing.""Units"" AS INTEGER) ELSE NULL END) = u.""UnitId""
                    ORDER BY ep.""BranchName"", ep.ProduceItemName, ing.""IngredientName"";";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@PlanId", planId);
                cmd.Parameters.AddWithValue("@CompanyId", companyId);
                cmd.Parameters.Add(new NpgsqlParameter("@ProductionId", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = (object?)productionId ?? DBNull.Value });

                await using var reader = await cmd.ExecuteReaderAsync();
                BranchMaterialRequirement currentBranch = null;
                BranchItemRequirement currentItem = null;

                while (await reader.ReadAsync())
                {
                    string branchName = reader.GetString(0);
                    string fgName = reader.GetString(1);
                    decimal fgQty = reader.GetDecimal(2);
                    
                    string ingName = reader.IsDBNull(3) ? string.Empty : reader.GetString(3);
                    decimal recQty = reader.IsDBNull(4) ? 0 : reader.GetDecimal(4);
                    decimal recipeTotalQty = reader.IsDBNull(5) ? 0 : reader.GetDecimal(5);
                    int ingId = reader.IsDBNull(6) ? 0 : reader.GetInt32(6);
                    string uom = reader.IsDBNull(7) ? "Nos" : reader.GetString(7);

                    if (currentBranch == null || currentBranch.BranchName != branchName)
                    {
                        currentBranch = new BranchMaterialRequirement { BranchName = branchName };
                        result.BranchRequirements.Add(currentBranch);
                        currentItem = null;
                    }

                    if (currentItem == null || currentItem.ItemName != fgName)
                    {
                        currentItem = new BranchItemRequirement { ItemName = fgName, Quantity = fgQty };
                        currentBranch.Items.Add(currentItem);
                    }

                    if (!string.IsNullOrEmpty(ingName))
                    {
                        decimal requiredIngQty = (fgQty / (recipeTotalQty > 0 ? recipeTotalQty : 1)) * recQty;

                        currentItem.Ingredients.Add(new MaterialRequirementLine
                        {
                            IngredientId = ingId,
                            IngredientName = ingName,
                            RequiredQty = requiredIngQty,
                            Uom = uom
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching detailed material requirements for Plan: {PlanId}", planId);
            }

            return result;
        }
    }
}
