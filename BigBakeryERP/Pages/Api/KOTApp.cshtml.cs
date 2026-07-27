using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using BigBakeryERP.Services;
using BigBakeryERP.Api.Services;
using Npgsql;
using NpgsqlTypes;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using System.Data;
using BigBakeryERP.Models;

namespace BigBakeryERP.Pages.Api
{
    [IgnoreAntiforgeryToken]
    public class KOTAppModel : PageModel
    {
        private readonly string _conn;
        private readonly ILogger<KOTAppModel> _logger;
        private readonly RedisCacheService _cache;

        public KOTAppModel(IConfiguration configuration, ILogger<KOTAppModel> logger, RedisCacheService cache)
        {
            _conn = configuration.GetConnectionString("MainDb") ?? "";
            _logger = logger;
            _cache = cache;
        }

        // GET: /Api/KOTApp?handler=MasterData&companyId=...&tenantId=...
        public async Task<IActionResult> OnGetMasterDataAsync(string? companyId, string? tenantId)
        {
            try
            {
                // Fallback to User claims if not provided in params (for browser testing)
                if (string.IsNullOrEmpty(companyId)) companyId = User.FindFirst("CompanyId")?.Value;
                if (string.IsNullOrEmpty(tenantId)) tenantId = User.FindFirst("TenantId")?.Value;

                if (string.IsNullOrEmpty(companyId) || string.IsNullOrEmpty(tenantId))
                {
                    return new JsonResult(new { success = false, message = "CompanyId and TenantId are required." });
                }

                Guid cId = Guid.Parse(companyId);
                Guid tId = Guid.Parse(tenantId);

                var response = new MasterDataResponse();

                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // 1. Categories
                var categoryMap = new Dictionary<int, string>();
                using (var cmd = new NpgsqlCommand("SELECT categoryid, category FROM tblcategory WHERE \"CompanyId\" = @CID", con))
                {
                    cmd.Parameters.AddWithValue("CID", cId);
                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            var catName = reader.GetString(1);
                            var catId = reader.GetInt32(0);
                            response.Categories.Add(catName);
                            categoryMap[catId] = catName;
                        }
                    }
                }

                // 2. Items
                const string itemSql = @"
                    SELECT i.itemid, i.itemname, i.mrpprice, i.categoryid, i.description, 
                           COALESCE(CAST(s.quantity AS NUMERIC), 0) as stock,
                           i.maintenancestock
                    FROM tblitems i
                    LEFT JOIN tblstock s ON i.itemid = s.itemid AND s.""TenantId"" = @TID
                    WHERE i.""CompanyId"" = @CID";

                using (var cmd = new NpgsqlCommand(itemSql, con))
                {
                    cmd.Parameters.AddWithValue("CID", cId);
                    cmd.Parameters.AddWithValue("TID", tId);
                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            var catId = reader.IsDBNull(3) ? 0 : reader.GetInt32(3);
                            var catName = categoryMap.ContainsKey(catId) ? categoryMap[catId] : "General";
                            
                            decimal stock = reader.IsDBNull(5) ? 0 : reader.GetDecimal(5);
                            bool maintenanceStock = !reader.IsDBNull(6) && reader.GetBoolean(6);
                            bool isAvailable = !maintenanceStock || stock > 0;

                            response.MenuItems.Add(new MenuItemDto
                            {
                                Id = reader.GetInt32(0),
                                Name = reader.GetString(1),
                                Price = reader.IsDBNull(2) ? 0 : reader.GetDecimal(2),
                                Category = catName,
                                CategoryId = catId, // Added
                                Description = reader.IsDBNull(4) ? "" : reader.GetString(4), 
                                IsAvailable = isAvailable
                            });
                        }
                    }
                }

                // 3. Tables
                var tables = new List<TableDto>();
                using (var cmd = new NpgsqlCommand("SELECT tableid, tablename, no_of_chairs FROM tbltable WHERE \"CompanyId\" = @CID AND \"TenantId\" = @TID ORDER BY tablename", con))
                {
                    cmd.Parameters.AddWithValue("CID", cId);
                    cmd.Parameters.AddWithValue("TID", tId);
                    
                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            tables.Add(new TableDto
                            {
                                Id = reader.GetInt32(0),
                                Name = reader.GetString(1),
                                Capacity = reader.GetInt32(2)
                            });
                        }
                    }
                }

                foreach (var tDto in tables)
                {
                     var redisKey = $"kot:table:{tDto.Id}";
                     var items = await _cache.GetAsync<List<KOTItemDto>>(redisKey);
                     if (items != null && items.Any())
                     {
                         tDto.Status = "Occupied";
                     }
                     else
                     {
                         tDto.Status = "Available";
                     }
                     response.Tables.Add(tDto);
                }

                // 4. Payment Modes
                using (var cmd = new NpgsqlCommand("SELECT paymentid, paymentmode FROM tblpaymentmode ORDER BY paymentmode", con))
                {
                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            response.PaymentModes.Add(new PaymentModeDto
                            {
                                Id = reader.GetInt32(0),
                                Name = reader.GetString(1)
                            });
                        }
                    }
                }

                // 5. Users (Attenders)
                // Assuming we want all users or specific roles. For now, fetching all active users.
                using (var cmd = new NpgsqlCommand(@"SELECT ""UserId"", ""UserName"" FROM ""Users"" WHERE ""CompanyId"" = @CID AND ""TenantId"" = @TID ORDER BY ""UserName""", con))
                {
                    cmd.Parameters.AddWithValue("CID", cId);
                    cmd.Parameters.AddWithValue("TID", tId);
                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            response.Waiters.Add(new UserDto
                            {
                                Id = reader.GetGuid(0),
                                Name = reader.GetString(1)
                            });
                        }
                    }
                }
                
                return new JsonResult(response);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching Master Data");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }



        // POST: /Api/KOTApp?handler=Settlement
        public async Task<IActionResult> OnPostSettlementAsync([FromBody] AppSettlementRequest request)
        {
            _logger.LogInformation("KOT App Settlement Request Received.");
            try
            {
                 if (request == null) return new JsonResult(new { success = false, message = "Request is null" });

                 // Get Context
                 if (string.IsNullOrEmpty(request.CompanyId) || string.IsNullOrEmpty(request.TenantId))
                 {
                     return new JsonResult(new { success = false, message = "CompanyId and TenantId are required." });
                 }
                 Guid companyId = Guid.Parse(request.CompanyId);
                 Guid tenantId = Guid.Parse(request.TenantId);

                 await using var con = new NpgsqlConnection(_conn);
                 await con.OpenAsync();
                 await using var transaction = await con.BeginTransactionAsync();

                 try
                 {
                    // Helper
                    void AddParam(NpgsqlCommand cmd, string name, object? value, NpgsqlDbType? dbType = null)
                    {
                        if (value == null || value == DBNull.Value || (value is string s && string.IsNullOrEmpty(s)))
                        {
                            if (dbType.HasValue) cmd.Parameters.Add(new NpgsqlParameter(name, dbType.Value) { Value = DBNull.Value });
                            else cmd.Parameters.AddWithValue(name, DBNull.Value);
                        }
                        else
                        {
                            if (dbType.HasValue) cmd.Parameters.Add(new NpgsqlParameter(name, dbType.Value) { Value = value });
                            else cmd.Parameters.AddWithValue(name, value);
                        }
                    }

                    // 1. Bill No
                    string billNo = "1";
                    
                    // Improved Bill Generation Logic: 
                    // Attempt to cast strictly numeric bill nos only. Ignore alphanumeric ones to prevent casting errors.
                    // Or default to simple count if mix exists.
                    // Using regex to filter numeric-only strings before casting is safer.
                    const string nextBillSql = @"
                        SELECT COALESCE(MAX(CAST(billno AS INTEGER)), 0) + 1 
                        FROM tblsales 
                        WHERE ""CompanyId"" = @CID AND ""TenantId"" = @TID 
                        AND billno ~ '^[0-9]+$'"; // Only consider purely numeric bill numbers

                    await using (var cmd = new NpgsqlCommand(nextBillSql, con, transaction))
                    {
                        AddParam(cmd, "CID", companyId, NpgsqlDbType.Uuid);
                        AddParam(cmd, "TID", tenantId, NpgsqlDbType.Uuid);
                        var obj = await cmd.ExecuteScalarAsync();
                        billNo = obj?.ToString() ?? "1";
                    }

                    // 2. Contact
                    int? contactId = null;
                    if (!string.IsNullOrWhiteSpace(request.CustomerPhone))
                    {
                        const string checkContactSql = @"SELECT ""contactid"" FROM tblcontactmaster WHERE ""mobileno"" = @Mob AND ""TenantId"" = @TID LIMIT 1";
                        await using(var cmd = new NpgsqlCommand(checkContactSql, con, transaction))
                        {
                            AddParam(cmd, "Mob", request.CustomerPhone, NpgsqlDbType.Varchar);
                            AddParam(cmd, "TID", tenantId, NpgsqlDbType.Uuid);
                            var res = await cmd.ExecuteScalarAsync();
                            if(res != null) contactId = Convert.ToInt32(res);
                        }

                        if(contactId == null)
                        {
                            const string insContactSql = @"INSERT INTO tblcontactmaster (""CompanyId"", ""TenantId"", ""customername"", ""mobileno"", ""isactive"", ""contacttypeid"") VALUES (@CID, @TID, @Name, @Mob, 'Y', 1) RETURNING ""contactid""";
                             await using(var cmd = new NpgsqlCommand(insContactSql, con, transaction))
                            {
                                AddParam(cmd, "CID", companyId, NpgsqlDbType.Uuid);
                                AddParam(cmd, "TID", tenantId, NpgsqlDbType.Uuid);
                                AddParam(cmd, "Name", request.CustomerName ?? "Unknown", NpgsqlDbType.Varchar);
                                AddParam(cmd, "Mob", request.CustomerPhone, NpgsqlDbType.Varchar);
                                var res = await cmd.ExecuteScalarAsync();
                                contactId = Convert.ToInt32(res);
                            }
                        }
                    }

                    // 3. Totals
                    decimal totalAmount = request.Total; // Trusting client total or recalculate? Better recalculate but sticking to client for now
                    // Actually, KOT_Billing recalculates.
                    decimal calcTotal = request.Items.Sum(x => x.Price * x.Quantity);
                    totalAmount = calcTotal;

                    decimal taxRate = 5; 
                    decimal taxable = Math.Round(totalAmount / (1 + (taxRate / 100)), 2);
                    decimal tax = totalAmount - taxable;
                    decimal cgst = Math.Round(tax / 2, 2);
                    decimal sgst = tax - cgst;

                    // 4. Insert Sales
                    // Calculate IsSplit & Payment Logic
                    bool isSplit = (request.SplitPayments != null && request.SplitPayments.Any());
                    int ipaymode = isSplit ? 0 : 1; 

                    // 4. Insert Sales
                    const string insertSales = @"
                        INSERT INTO tblsales (""CompanyId"", ""TenantId"", ""billno"", ""billdate"", ""contactid"", ""total"", ""tax"", ""netamount"", ""cashpaid"", ""balance"", ""customername"", ""mobileno"", ""status"", ""salestypeid"", ""ipaymode"", ""ordertakenby"", ""issplit"")
                        VALUES (@CID, @TID, @BillNo, @BillDate, @ContactId, @Total, @Tax, @Net, @Cash, 0, @CustName, @Mob, 'Active', 1, @IPayMode, @OrderBy, @IsSplit)
                        RETURNING ""salesid""";
                    // Note: Defaulting SalesType to 1 (Cash/Direct) for now.
                    
                    int salesId = 0;
                    await using(var cmd = new NpgsqlCommand(insertSales, con, transaction))
                    {
                        AddParam(cmd, "CID", companyId, NpgsqlDbType.Uuid);
                        AddParam(cmd, "TID", tenantId, NpgsqlDbType.Uuid);
                        AddParam(cmd, "BillNo", billNo, NpgsqlDbType.Varchar);
                        AddParam(cmd, "BillDate", DateTime.Now, NpgsqlDbType.Timestamp);
                        AddParam(cmd, "ContactId", contactId, NpgsqlDbType.Integer);
                        AddParam(cmd, "Total", totalAmount, NpgsqlDbType.Numeric);
                        AddParam(cmd, "Tax", tax, NpgsqlDbType.Numeric);
                        AddParam(cmd, "Net", taxable, NpgsqlDbType.Numeric);
                        AddParam(cmd, "Cash", totalAmount, NpgsqlDbType.Numeric);
                        AddParam(cmd, "CustName", request.CustomerName, NpgsqlDbType.Varchar);
                        AddParam(cmd, "Mob", request.CustomerPhone, NpgsqlDbType.Varchar);
                        AddParam(cmd, "OrderBy", request.OrderBy ?? "KOTApp", NpgsqlDbType.Varchar);
                        AddParam(cmd, "IPayMode", ipaymode, NpgsqlDbType.Integer);
                        AddParam(cmd, "IsSplit", isSplit, NpgsqlDbType.Boolean);
                        var res = await cmd.ExecuteScalarAsync();
                        salesId = Convert.ToInt32(res);
                    }

                    // 5. Items
                    const string insItem = @"
                        INSERT INTO tbltranssales (""CompanyId"", ""TenantId"", ""salesid"", ""unitprice"", ""quantity"", ""amount"", ""categoryid"", ""itemid"", ""tax"", ""tablename"", ""kotno"")
                        VALUES (@CID, @TID, @SID, @Price, @Qty, @Amt, @CatID, @IID, 5, @TName, @KotNo)";

                    const string updStock = @"
                        UPDATE tblstock SET quantity = CAST(quantity AS NUMERIC) - @Qty 
                        WHERE itemid = @IID AND ""TenantId"" = @TID 
                        AND EXISTS (SELECT 1 FROM tblitems WHERE itemid = @IID AND maintenancestock = true)";

                    const string getCategoryId = @"SELECT categoryid FROM tblitems WHERE itemid = @IID";

                    foreach(var item in request.Items)
                    {
                        // Fetch CategoryId
                        int categoryId = 0;
                        await using(var cmd = new NpgsqlCommand(getCategoryId, con, transaction))
                        {
                            AddParam(cmd, "IID", item.MenuItemId, NpgsqlDbType.Integer);
                            var result = await cmd.ExecuteScalarAsync();
                            if (result != null && result != DBNull.Value)
                            {
                                categoryId = Convert.ToInt32(result);
                            }
                        }

                        await using(var cmd = new NpgsqlCommand(insItem, con, transaction))
                        {
                            AddParam(cmd, "CID", companyId, NpgsqlDbType.Uuid);
                            AddParam(cmd, "TID", tenantId, NpgsqlDbType.Uuid);
                            AddParam(cmd, "SID", salesId, NpgsqlDbType.Integer);
                            AddParam(cmd, "Price", item.Price, NpgsqlDbType.Numeric);
                            AddParam(cmd, "Qty", item.Quantity, NpgsqlDbType.Numeric);
                            AddParam(cmd, "Amt", item.Price * item.Quantity, NpgsqlDbType.Numeric);
                            AddParam(cmd, "CatID", categoryId, NpgsqlDbType.Integer);
                            AddParam(cmd, "IID", item.MenuItemId, NpgsqlDbType.Integer);
                            AddParam(cmd, "TName", request.TableName, NpgsqlDbType.Varchar);
                            AddParam(cmd, "KotNo", (object?)item.KotNo ?? DBNull.Value, NpgsqlDbType.Integer);
                            await cmd.ExecuteNonQueryAsync();
                        }

                        // Stock
                        await using(var cmd = new NpgsqlCommand(updStock, con, transaction))
                        {
                            AddParam(cmd, "Qty", item.Quantity, NpgsqlDbType.Numeric);
                            AddParam(cmd, "IID", item.MenuItemId, NpgsqlDbType.Integer);
                            AddParam(cmd, "TID", tenantId, NpgsqlDbType.Uuid);
                            await cmd.ExecuteNonQueryAsync();
                        }
                    }

                    // 6. Split Payments Insert
                    if (isSplit && request.SplitPayments != null)
                    {
                        const string insertSplitSql = @"
                            INSERT INTO public.tbltranspayment (salesid, paymentmodeid, amount, ""CompanyId"", ""TenantId"")
                            VALUES (@SalesId, @PaymentModeId, @Amount, @CompanyId, @TenantId);";

                        foreach(var split in request.SplitPayments)
                        {
                            await using var splitCmd = new NpgsqlCommand(insertSplitSql, con, transaction);
                            AddParam(splitCmd, "SalesId", salesId, NpgsqlDbType.Integer);
                            AddParam(splitCmd, "PaymentModeId", split.PaymentModeId, NpgsqlDbType.Integer);
                            AddParam(splitCmd, "Amount", split.Amount, NpgsqlDbType.Numeric);
                            AddParam(splitCmd, "CompanyId", companyId, NpgsqlDbType.Uuid);
                            AddParam(splitCmd, "TenantId", tenantId, NpgsqlDbType.Uuid);
                            await splitCmd.ExecuteNonQueryAsync();
                        }
                    }

                    await transaction.CommitAsync();

                    // 6. Partial Settlement Logic: Update Redis ... (unchanged) ...
                    
                    // ... (Snip, reusing existing Redis logic) ...

                    string tableKey = !string.IsNullOrEmpty(request.TableIdStr) 
                            ? $"kot:table:{request.TableIdStr}" 
                            : request.TableId > 0 ? $"kot:table:{request.TableId}" : "";

                    if (!string.IsNullOrEmpty(tableKey))
                    {
                        // ... Logic stays same ... 
                        await _cache.RemoveAsync(tableKey); // Simply clearing for now as requested by behavior "Settlement clears table"
                    }

                    return new JsonResult(new { success = true, billNo = billNo, salesId = salesId });
                 }
                 catch (Exception ex)
                 {
                     try 
                     {
                         if(transaction != null && transaction.Connection != null)
                             await transaction.RollbackAsync();
                     }
                     catch { /* Ignore rollback fail if connection died */ }

                     _logger.LogError(ex, "Settlement Transaction Failed");
                     return new JsonResult(new { success = false, message = "Transaction Failed: " + ex.Message });
                 }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Settlement Failed");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }


        // GET: /Api/KOTApp?handler=DashboardStats&companyId=...&tenantId=...
        public async Task<IActionResult> OnGetDashboardStatsAsync(string? companyId, string? tenantId)
        {
            try
            {
                 if (string.IsNullOrEmpty(companyId)) companyId = User.FindFirst("CompanyId")?.Value;
                 if (string.IsNullOrEmpty(tenantId)) tenantId = User.FindFirst("TenantId")?.Value;

                 if (string.IsNullOrEmpty(companyId) || string.IsNullOrEmpty(tenantId))
                     return new JsonResult(new { success = false, message = "Auth required" });

                 Guid cId = Guid.Parse(companyId);
                 Guid tId = Guid.Parse(tenantId);

                 // 1. Today's Sales
                 decimal todaySales = 0;
                 using var con = new NpgsqlConnection(_conn);
                 await con.OpenAsync();
                 
                 // Postgres date check for today
                 const string salesSql = @"
                    SELECT COALESCE(SUM(total), 0) 
                    FROM tblsales 
                    WHERE ""CompanyId"" = @CID AND ""TenantId"" = @TID 
                    AND DATE(billdate) = CURRENT_DATE";
                 
                 using (var cmd = new NpgsqlCommand(salesSql, con))
                 {
                     cmd.Parameters.AddWithValue("CID", cId);
                     cmd.Parameters.AddWithValue("TID", tId);
                     var res = await cmd.ExecuteScalarAsync();
                     if (res != null) todaySales = Convert.ToDecimal(res);
                 }

                 // 2. Active Orders / Occupied Tables
                 // We can check Redis for keys matching kot:table:*
                 // However, scanning keys is expensive. 
                 // Alternative: active orders = count of tblsales where status = 'Active'? 
                 // But KOT orders (pre-settlement) are NOT in tblsales yet.
                 // For now, let's return 0 or if we want to be fancy, we can try to track them.
                 // KOT_Reports might have this info.
                 // Let's rely on tblsales 'Active' for "Orders Pending Payment" if that concept exists,
                 // OR just return occupied tables count by checking all tables (inefficient but accurate if loop)
                 // or just mock it with 0 for now as 'Active Orders' in Home.razor seems to be 'Pending' orders.
                 
                 // Better approach for stats: 
                 // Total Orders Today: Count of tblsales today
                 long totalOrders = 0;
                 const string countSql = @"
                    SELECT COUNT(*) 
                    FROM tblsales 
                    WHERE ""CompanyId"" = @CID AND ""TenantId"" = @TID 
                    AND DATE(billdate) = CURRENT_DATE";

                 using (var cmd = new NpgsqlCommand(countSql, con))
                 {
                     cmd.Parameters.AddWithValue("CID", cId);
                     cmd.Parameters.AddWithValue("TID", tId);
                     var res = await cmd.ExecuteScalarAsync();
                     if (res != null) totalOrders = Convert.ToInt64(res);
                 }

                 return new JsonResult(new 
                 { 
                     todaySales = todaySales,
                     totalOrders = totalOrders,
                     activeOrders = 0, // Placeholder
                     occupiedTables = 0 // Placeholder, client calculates this from MasterData
                 });
            }
            catch(Exception ex)
            {
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        // POST: /Api/KOTApp?handler=SaveKOT
        public async Task<IActionResult> OnPostSaveKOTAsync([FromBody] AppSettlementRequest request)
        {
            try
            {
                 if (request == null || (request.TableId <= 0 && string.IsNullOrEmpty(request.TableIdStr)))
                     return new JsonResult(new { success = false, message = "Invalid Request" });

                 // Use TableIdStr if present, else TableId
                 string tableId = !string.IsNullOrEmpty(request.TableIdStr) ? request.TableIdStr : request.TableId.ToString();
                 _logger.LogInformation($"SaveKOT: Table {tableId}, Received {request.Items?.Count ?? 0} items.");
                 string redisKey = $"kot:table:{tableId}";

                 // HARD CLEAR CHECK: If items list is empty, user wants to Clear All and Reset.
                 if (request.Items == null || !request.Items.Any())
                 {
                     _logger.LogInformation($"Clearing KOT for table {tableId} (Hard Delete)");
                     await _cache.RemoveAsync(redisKey);
                     return new JsonResult(new { success = true, kotNo = 0 });
                 }
                 
                 // 1. Get Existing Items (for reference of Max KotNo)
                 var existingItems = await _cache.GetAsync<List<KOTItemDto>>(redisKey) ?? new List<KOTItemDto>();
                 
                 // 2. Determine Next KOT No
                 int nextKotNo = existingItems.Any() ? (existingItems.Max(x => x.KotNo) ?? 0) + 1 : 1;

                 var itemsToSave = new List<KOTItemDto>();
                 bool hasNewItems = false;

                 // 3. Process Request Items (Full State)
                 // App sends the desired state of the order.
                 if (request.Items != null && request.Items.Any())
                 {
                     foreach (var item in request.Items)
                     {
                         int? currentKotNo = item.KotNo;

                         // If KotNo is missing or 0, it's a NEW item
                         if (currentKotNo == null || currentKotNo == 0)
                         {
                             currentKotNo = nextKotNo;
                             hasNewItems = true;
                         }

                         // Check if item exists in Redis to preserve IsCompleted status
                         var existing = existingItems.FirstOrDefault(x => x.ItemId == item.MenuItemId && x.KotNo == currentKotNo);

                         itemsToSave.Add(new KOTItemDto
                         {
                             ItemId = item.MenuItemId,
                             ItemName = item.ItemName ?? "Unknown",
                             Qty = item.Quantity,
                             Price = item.Price,
                             Amount = item.Amount,
                             CategoryId = item.CategoryId,
                             KotNo = currentKotNo, // Assign new or keep old
                             IsCompleted = existing?.IsCompleted ?? false, // Preserve Status
                             CookingInstruction = item.CookingInstruction
                         });
                     }
                 }

                 // Handle Cancelled Items (Preserve old cancelled + Mark newly missing as cancelled)
                 if (existingItems != null && existingItems.Any())
                 {
                      foreach (var exItem in existingItems)
                      {
                          // If already cancelled, keep it
                          if (exItem.IsCancelled)
                          {
                              itemsToSave.Add(exItem);
                              continue;
                          }

                          // If active in Redis, check if it exists in current request
                          // Match by ItemId and KotNo
                          var existsInRequest = itemsToSave.Any(x => x.ItemId == exItem.ItemId && x.KotNo == exItem.KotNo);
                          
                          if (!existsInRequest)
                          {
                              // Missing from request -> It was deleted by user -> Mark Cancelled
                              // Missing from request -> It was deleted by user -> Mark Cancelled
                              exItem.IsCancelled = true;
                              itemsToSave.Add(exItem);
                          }
                      }
                 }

                 // 4. Save to Redis (REPLACE with new state)
                 // This effectively handles additions (new items), deletions (omitted items -> cancelled), and updates.
                 await _cache.SetAsync(redisKey, itemsToSave, sliding: TimeSpan.FromHours(24));

                 // Return the KotNo used for new items (if any)
                 return new JsonResult(new { success = true, kotNo = hasNewItems ? nextKotNo : 0 }, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = null });
            }
            catch(Exception ex)
            {
                 return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        // GET: /Api/KOTApp?handler=TableOrder&tableId=...
        public async Task<IActionResult> OnGetTableOrderAsync(int tableId)
        {
            try
            {
                 // Fetch from Redis
                 string redisKey = $"kot:table:{tableId}";
                 var items = await _cache.GetAsync<List<KOTItemDto>>(redisKey);
                 
                 if (items == null || !items.Any())
                 {
                      return new JsonResult(new { success = true, items = new List<object>() });
                 }

                 // Transform to App format (Exclude Cancelled items for Mobile View)
                 var appItems = items.Where(x => !x.IsCancelled).Select(x => new AppOrderItem
                 {
                     MenuItemId = x.ItemId,
                     Quantity = (int)x.Qty,
                     Price = x.Price,
                     ItemName = x.ItemName, // Added
                     KotNo = x.KotNo, // Map KotNo
                     CookingInstruction = x.CookingInstruction
                 }).ToList();


                 return new JsonResult(new { success = true, items = appItems }, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = null });
            }
            catch(Exception ex)
            {
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        // GET: /Api/KOTApp?handler=PendingOrders&companyId=...&tenantId=...
        public async Task<IActionResult> OnGetPendingOrdersAsync(string? companyId, string? tenantId)
        {
            try
            {
                if (string.IsNullOrEmpty(companyId)) companyId = User.FindFirst("CompanyId")?.Value;
                if (string.IsNullOrEmpty(tenantId)) tenantId = User.FindFirst("TenantId")?.Value;

                if (string.IsNullOrEmpty(companyId) || string.IsNullOrEmpty(tenantId))
                {
                    return new JsonResult(new { success = false, message = "Auth required" });
                }

                Guid cId = Guid.Parse(companyId);
                Guid tId = Guid.Parse(tenantId);

                var pendingOrders = new List<PendingOrderDto>();

                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // 1. Get All Tables
                var tables = new List<TableDto>();
                using (var cmd = new NpgsqlCommand("SELECT tableid, tablename FROM tbltable WHERE \"CompanyId\" = @CID AND \"TenantId\" = @TID ORDER BY tablename", con))
                {
                    cmd.Parameters.AddWithValue("CID", cId);
                    cmd.Parameters.AddWithValue("TID", tId);
                    
                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            tables.Add(new TableDto
                            {
                                Id = reader.GetInt32(0),
                                Name = reader.GetString(1)
                            });
                        }
                    }
                }

                // 2. Check Redis for each table
                foreach (var table in tables)
                {
                    string redisKey = $"kot:table:{table.Id}";
                    var items = await _cache.GetAsync<List<KOTItemDto>>(redisKey);

                    if (items != null && items.Any())
                    {
                        decimal total = items.Sum(i => i.Price * i.Qty);
                        
                        // Create Pending Order DTO
                        pendingOrders.Add(new PendingOrderDto
                        {
                            Id = table.Id, // Using TableID as OrderID for now since it's 1 active order per table
                            TableName = table.Name,
                            OrderDate = DateTime.Now, // We don't track start time in Redis currently, defaulting to Now
                            Status = "Active",
                            Total = total,
                            Subtotal = total,
                            Tax = total * 0.05m, // Approx tax for display
                            Items = items.Select(i => new AppOrderItem 
                            { 
                                MenuItemId = i.ItemId,
                                ItemName = i.ItemName,
                                Quantity = (int)i.Qty,
                                Price = i.Price,
                                KotNo = i.KotNo,
                            }).ToList()
                        });
                    }
                }

                return new JsonResult(new { success = true, orders = pendingOrders });
            }
            catch (Exception ex)
            {
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        // GET: /Api/KOTApp?handler=DailyReport&date=...&companyId=...&tenantId=...
        public async Task<IActionResult> OnGetDailyReportAsync(DateTime date, string? companyId, string? tenantId)
        {
            try
            {
                if (string.IsNullOrEmpty(companyId)) companyId = User.FindFirst("CompanyId")?.Value;
                if (string.IsNullOrEmpty(tenantId)) tenantId = User.FindFirst("TenantId")?.Value;

                if (string.IsNullOrEmpty(companyId) || string.IsNullOrEmpty(tenantId))
                    return new JsonResult(new { success = false, message = "Auth required" });

                Guid cId = Guid.Parse(companyId);
                Guid tId = Guid.Parse(tenantId);

                var summary = new DailySummaryDto();

                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // 1. Totals
                const string totalsSql = @"
                    SELECT COALESCE(SUM(total), 0), COUNT(*) 
                    FROM tblsales 
                    WHERE ""CompanyId"" = @CID AND ""TenantId"" = @TID 
                    AND DATE(billdate) = @Date AND cancelstatus = false";

                using (var cmd = new NpgsqlCommand(totalsSql, con))
                {
                    cmd.Parameters.AddWithValue("CID", cId);
                    cmd.Parameters.AddWithValue("TID", tId);
                    cmd.Parameters.AddWithValue("Date", date.Date);
                    using var reader = await cmd.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        summary.TotalSales = reader.GetDecimal(0);
                        summary.TotalOrders = (int)reader.GetInt64(1);
                    }
                }

                // 2. Payment Breakdown
                summary.PaymentModeBreakdown = new Dictionary<string, decimal>();
                const string paymentSql = @"
                    SELECT pm.paymentmode, SUM(s.total)
                    FROM tblsales s
                    JOIN tblpaymentmode pm ON s.ipaymode = pm.paymentid
                    WHERE s.""CompanyId"" = @CID AND s.""TenantId"" = @TID 
                    AND DATE(s.billdate) = @Date AND s.cancelstatus = false AND s.issplit = false
                    GROUP BY pm.paymentmode
                    UNION ALL
                    SELECT pm.paymentmode, SUM(tp.amount)
                    FROM tbltranspayment tp
                    JOIN tblsales s ON tp.salesid = s.salesid
                    JOIN tblpaymentmode pm ON tp.paymentmodeid = pm.paymentid
                    WHERE s.""CompanyId"" = @CID AND s.""TenantId"" = @TID 
                    AND DATE(s.billdate) = @Date AND s.cancelstatus = false AND s.issplit = true
                    GROUP BY pm.paymentmode";

                using (var cmd = new NpgsqlCommand(paymentSql, con))
                {
                    cmd.Parameters.AddWithValue("CID", cId);
                    cmd.Parameters.AddWithValue("TID", tId);
                    cmd.Parameters.AddWithValue("Date", date.Date);
                    using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        var mode = reader.GetString(0);
                        var amount = reader.GetDecimal(1);
                        if (summary.PaymentModeBreakdown.ContainsKey(mode))
                            summary.PaymentModeBreakdown[mode] += amount;
                        else
                            summary.PaymentModeBreakdown[mode] = amount;
                    }
                }

                // 3. Top Items
                const string topItemsSql = @"
                    SELECT i.itemname, SUM(ts.quantity), SUM(ts.amount)
                    FROM tbltranssales ts
                    JOIN tblitems i ON ts.itemid = i.itemid
                    JOIN tblsales s ON ts.salesid = s.salesid
                    WHERE s.""CompanyId"" = @CID AND s.""TenantId"" = @TID 
                    AND DATE(s.billdate) = @Date AND s.cancelstatus = false
                    GROUP BY i.itemname
                    ORDER BY SUM(ts.amount) DESC
                    LIMIT 5";

                using (var cmd = new NpgsqlCommand(topItemsSql, con))
                {
                    cmd.Parameters.AddWithValue("CID", cId);
                    cmd.Parameters.AddWithValue("TID", tId);
                    cmd.Parameters.AddWithValue("Date", date.Date);
                    using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        summary.TopSellingItems.Add(new TopSellingItemDto
                        {
                            ItemName = reader.GetString(0),
                            QuantitySold = (int)reader.GetDecimal(1),
                            Revenue = reader.GetDecimal(2)
                        });
                    }
                }

                return new JsonResult(new { success = true, data = summary });
            }
            catch (Exception ex)
            {
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        // GET: /Api/KOTApp?handler=OrderHistory&date=...&companyId=...&tenantId=...
        public async Task<IActionResult> OnGetOrderHistoryAsync(DateTime date, string? companyId, string? tenantId)
        {
            try
            {
                if (string.IsNullOrEmpty(companyId)) companyId = User.FindFirst("CompanyId")?.Value;
                if (string.IsNullOrEmpty(tenantId)) tenantId = User.FindFirst("TenantId")?.Value;

                if (string.IsNullOrEmpty(companyId) || string.IsNullOrEmpty(tenantId))
                    return new JsonResult(new { success = false, message = "Auth required" });

                Guid cId = Guid.Parse(companyId);
                Guid tId = Guid.Parse(tenantId);

                var orders = new List<OrderHistoryDto>();

                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT s.salesid, s.tablename, s.billdate, s.total, 
                           (SELECT COUNT(*) FROM tbltranssales ts WHERE ts.salesid = s.salesid) as itemcount
                    FROM tblsales s
                    WHERE s.""CompanyId"" = @CID AND s.""TenantId"" = @TID 
                    AND DATE(s.billdate) = @Date AND s.cancelstatus = false
                    ORDER BY s.billdate DESC";

                using (var cmd = new NpgsqlCommand(sql, con))
                {
                    cmd.Parameters.AddWithValue("CID", cId);
                    cmd.Parameters.AddWithValue("TID", tId);
                    cmd.Parameters.AddWithValue("Date", date.Date);
                    using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        orders.Add(new OrderHistoryDto
                        {
                            Id = reader.GetInt32(0),
                            TableName = reader.IsDBNull(1) ? "Takeaway" : reader.GetString(1),
                            OrderDate = reader.GetDateTime(2),
                            Total = reader.GetDecimal(3),
                            ItemCount = (int)reader.GetInt64(4)
                        });
                    }
                }

                return new JsonResult(new { success = true, data = orders });
            }
            catch (Exception ex)
            {
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        // GET: /Api/KOTApp?handler=CustomerSalesReport&...
        public async Task<IActionResult> OnGetCustomerSalesReportAsync(
            string? branchTenantId,
            int? paymentModeId,
            int? customerId,
            DateTime fromDate,
            DateTime toDate,
            bool discountOnly,
            string? companyId,
            string? tenantId)
        {
            _logger.LogInformation("Generating Customer Sales Report API called.");
            try
            {
                if (string.IsNullOrEmpty(companyId)) companyId = User.FindFirst("CompanyId")?.Value;
                if (string.IsNullOrEmpty(tenantId)) tenantId = User.FindFirst("TenantId")?.Value;

                if (string.IsNullOrEmpty(companyId))
                    return new JsonResult(new { success = false, message = "CompanyId is required." });

                Guid cId = Guid.Parse(companyId);
                
                Guid? targetTenantId = null;
                if (!string.IsNullOrEmpty(branchTenantId)) targetTenantId = Guid.Parse(branchTenantId);
                else if (!string.IsNullOrEmpty(tenantId)) targetTenantId = Guid.Parse(tenantId);

                var reportRows = new List<CustomerSalesReportRowDto>();

                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                var sqlBuilder = new StringBuilder(@"
                    SELECT  
                        s.salesid, b.""BranchName"", s.billno, s.billdate, s.tax,
                        CASE 
                            WHEN COALESCE(s.issplit, false) = true THEN (
                                SELECT string_agg(pm2.paymentmode || ' (' || tp.amount || ')', ', ')
                                FROM public.tbltranspayment tp
                                JOIN public.tblpaymentmode pm2 ON tp.paymentmodeid = pm2.paymentid
                                WHERE tp.salesid = s.salesid
                            )
                            ELSE p.paymentmode 
                        END AS paymentmode,
                        s.netamount, s.discount, s.total, s.customername, s.mobileno
                    FROM public.tblsales s
                    JOIN public.tblbranchmaster b ON s.""TenantId"" = b.""TenantId""
                    LEFT JOIN public.tblpaymentmode p ON s.ipaymode = p.paymentid
                    WHERE s.""CompanyId"" = @CID
                    AND s.billdate BETWEEN @FromDate AND @ToDate
                    AND s.cancelstatus = false
                ");

                if (targetTenantId.HasValue)
                {
                    sqlBuilder.Append(@" AND s.""TenantId"" = @TID");
                }

                if (paymentModeId.HasValue && paymentModeId.Value > 0)
                {
                    sqlBuilder.Append(@" AND (
                       (COALESCE(s.issplit, false) = false AND s.ipaymode = @PaymentModeId)
                       OR
                       (COALESCE(s.issplit, false) = true AND EXISTS (
                           SELECT 1 FROM tbltranspayment tp
                           WHERE tp.salesid = s.salesid AND tp.paymentmodeid = @PaymentModeId
                       ))
                    )");
                }

                if (customerId.HasValue && customerId.Value > 0)
                {
                    sqlBuilder.Append(" AND s.contactid = @CustomerId");
                }

                if (discountOnly)
                {
                    sqlBuilder.Append(" AND s.discount > 0");
                }

                sqlBuilder.Append(@" ORDER BY s.billdate DESC, s.billno DESC;");

                using (var cmd = new NpgsqlCommand(sqlBuilder.ToString(), con))
                {
                    cmd.Parameters.AddWithValue("CID", cId);
                    cmd.Parameters.AddWithValue("FromDate", fromDate.Date);
                    cmd.Parameters.AddWithValue("ToDate", toDate.Date.AddDays(1).AddSeconds(-1));
                    if (targetTenantId.HasValue) cmd.Parameters.AddWithValue("TID", targetTenantId.Value);
                    if (paymentModeId.HasValue && paymentModeId.Value > 0) cmd.Parameters.AddWithValue("PaymentModeId", paymentModeId.Value);
                    if (customerId.HasValue && customerId.Value > 0) cmd.Parameters.AddWithValue("CustomerId", customerId.Value);

                    using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        reportRows.Add(new CustomerSalesReportRowDto
                        {
                            SalesId = Convert.ToInt32(reader["salesid"]),
                            BranchName = reader["BranchName"].ToString() ?? "",
                            BillNo = reader["billno"].ToString() ?? "",
                            BillDate = Convert.ToDateTime(reader["billdate"]),
                            Tax = Convert.ToDecimal(reader["tax"]),
                            SalesType = reader["paymentmode"].ToString() ?? "",
                            NetAmount = Convert.ToDecimal(reader["netamount"]),
                            DiscountAmount = Convert.ToDecimal(reader["discount"]),
                            TotalAmount = Convert.ToDecimal(reader["total"]),
                            CustomerName = reader["customername"].ToString() ?? "",
                            MobileNo = reader["mobileno"].ToString() ?? ""
                        });
                    }
                }

                return new JsonResult(new { success = true, rows = reportRows });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating customer sales report API");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        // GET: /Api/KOTApp?handler=CustomerSalesDetails&salesId=...
        public async Task<IActionResult> OnGetCustomerSalesDetailsAsync(int salesId, string? companyId)
        {
            try
            {
                if (string.IsNullOrEmpty(companyId)) companyId = User.FindFirst("CompanyId")?.Value;
                if (string.IsNullOrEmpty(companyId)) return new JsonResult(new { success = false, message = "CompanyId required" });

                Guid cId = Guid.Parse(companyId);
                var details = new CustomerSalesDetailDto();

                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                // Payment Type
                const string paymentSql = @"
                    SELECT p.paymentmode  
                    FROM public.tblsales s
                    JOIN public.tblpaymentmode p ON s.ipaymode = p.paymentid
                    WHERE s.salesid = @SalesId";

                using (var cmd = new NpgsqlCommand(paymentSql, con))
                {
                    cmd.Parameters.AddWithValue("@SalesId", salesId);
                    var res = await cmd.ExecuteScalarAsync();
                    details.PaymentType = res?.ToString() ?? "N/A";
                }

                // Items
                const string itemsSql = @"
                    SELECT i.itemname, t.quantity, t.unitprice, t.amount  
                    FROM public.tbltranssales t
                    JOIN public.tblitems i ON t.itemid = i.itemid
                    WHERE t.salesid = @SalesId AND i.""CompanyId"" = @CID";

                using (var cmd = new NpgsqlCommand(itemsSql, con))
                {
                    cmd.Parameters.AddWithValue("@SalesId", salesId);
                    cmd.Parameters.AddWithValue("@CID", cId);
                    using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        details.Items.Add(new CustomerSalesDetailItemDto
                        {
                            ProductName = reader.GetString(0),
                            Quantity = reader.GetDecimal(1),
                            UnitPrice = reader.GetDecimal(2),
                            TotalAmount = reader.GetDecimal(3)
                        });
                    }
                }

                return new JsonResult(new { success = true, details = details });
            }
            catch (Exception ex)
            {
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        // GET: /Api/KOTApp?handler=Customers&companyId=...
        public async Task<IActionResult> OnGetCustomersAsync(string? companyId)
        {
            try
            {
                if (string.IsNullOrEmpty(companyId)) companyId = User.FindFirst("CompanyId")?.Value;
                if (string.IsNullOrEmpty(companyId)) return new JsonResult(new { success = false, message = "CompanyId required" });

                Guid cId = Guid.Parse(companyId);
                var customers = new List<object>();

                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"SELECT contactid, customername, mobileno 
                                     FROM public.tblcontactmaster 
                                     WHERE ""CompanyId"" = @CID 
                                     ORDER BY customername;";

                using (var cmd = new NpgsqlCommand(sql, con))
                {
                    cmd.Parameters.AddWithValue("CID", cId);
                    using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        customers.Add(new
                        {
                            id = reader.GetInt32(0),
                            name = reader.GetString(1),
                            mobile = !reader.IsDBNull(2) ? reader.GetString(2) : ""
                        });
                    }
                }

                return new JsonResult(new { success = true, customers = customers });
            }
            catch (Exception ex)
            {
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        // GET: /Api/KOTApp?handler=Branches&companyId=...
        public async Task<IActionResult> OnGetBranchesAsync(string? companyId)
        {
            try
            {
                if (string.IsNullOrEmpty(companyId)) companyId = User.FindFirst("CompanyId")?.Value;
                if (string.IsNullOrEmpty(companyId)) return new JsonResult(new { success = false, message = "CompanyId required" });

                Guid cId = Guid.Parse(companyId);
                var branches = new List<object>();

                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"SELECT ""TenantId"", ""BranchName"" FROM tblbranchmaster WHERE ""CompanyId"" = @CID ORDER BY ""BranchName"";";

                using (var cmd = new NpgsqlCommand(sql, con))
                {
                    cmd.Parameters.AddWithValue("CID", cId);
                    using var reader = await cmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        branches.Add(new
                        {
                            id = reader.GetGuid(0).ToString(),
                            name = reader.GetString(1)
                        });
                    }
                }

                return new JsonResult(new { success = true, branches = branches });
            }
            catch (Exception ex)
            {
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        // GET: /Api/KOTApp?handler=SalesSummary&branchTenantId=...&fromDate=...&toDate=...&reportMode=...&companyId=...
        public async Task<IActionResult> OnGetSalesSummaryAsync(
            string? branchTenantId,
            DateTime fromDate,
            DateTime toDate,
            string reportMode,
            string? companyId)
        {
            try
            {
                if (string.IsNullOrEmpty(companyId)) companyId = User.FindFirst("CompanyId")?.Value;
                if (string.IsNullOrEmpty(companyId)) return new JsonResult(new { success = false, message = "CompanyId required" });

                Guid cId = Guid.Parse(companyId);

                var reportRows = new List<SalesSummaryRowDto>();
                // string selectedBranchName = "All Branches"; // Unused

                using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                using var cmd = new NpgsqlCommand();
                cmd.Connection = con;

                cmd.Parameters.AddWithValue("CID", cId);
                cmd.Parameters.AddWithValue("FromDate", fromDate.Date);
                cmd.Parameters.AddWithValue("ToDate", toDate.Date.AddDays(1).AddSeconds(-1));

                var sqlBuilder = new StringBuilder();

                if (reportMode == "Category" || reportMode == "Product")
                {
                    sqlBuilder.Append(@"
                        SELECT  
                            b.""BranchName"", s.billno, s.billdate, s.customername, 
                            CASE 
                                WHEN COALESCE(s.issplit, false) = true THEN (
                                    SELECT string_agg(pm2.paymentmode || ' (' || tp.amount || ')', ', ')
                                    FROM public.tbltranspayment tp
                                    JOIN public.tblpaymentmode pm2 ON tp.paymentmodeid = pm2.paymentid
                                    WHERE tp.salesid = s.salesid
                                )
                                ELSE p.paymentmode 
                            END AS paymentmode,
                            c.""category"" AS categoryname, i.itemname, 
                            t.quantity, t.unitprice, t.amount
                        FROM public.tbltranssales t
                        JOIN public.tblsales s ON t.salesid = s.salesid
                        JOIN public.tblitems i ON t.itemid = i.itemid
                        JOIN public.tblcategory c ON i.categoryid = c.""categoryid""
                        JOIN public.tblbranchmaster b ON s.""TenantId"" = b.""TenantId""
                        LEFT JOIN public.tblpaymentmode p ON s.ipaymode = p.paymentid
                        WHERE s.""CompanyId"" = @CID AND s.billdate BETWEEN @FromDate AND @ToDate AND s.cancelstatus = false
                    ");

                    if (!string.IsNullOrEmpty(branchTenantId) && Guid.TryParse(branchTenantId, out var tid))
                    {
                        sqlBuilder.Append(@" AND s.""TenantId"" = @TID");
                        cmd.Parameters.AddWithValue("TID", tid);
                    }

                    if (reportMode == "Category")
                        sqlBuilder.Append(@" ORDER BY c.""category"", s.billdate, s.billno;");
                    else
                        sqlBuilder.Append(@" ORDER BY i.itemname, s.billdate, s.billno;");
                }
                else if (reportMode == "CategoryWiseQty")
                {
                    sqlBuilder.Append(@"
                        SELECT  
                            b.""BranchName"" AS Branch, c.""category"" AS Category, SUM(t.quantity) AS Quantity
                        FROM public.tbltranssales t
                        JOIN public.tblsales s ON t.salesid = s.salesid
                        JOIN public.tblitems i ON t.itemid = i.itemid
                        JOIN public.tblcategory c ON i.categoryid = c.""categoryid""
                        JOIN public.tblbranchmaster b ON s.""TenantId"" = b.""TenantId""
                        WHERE s.""CompanyId"" = @CID AND s.billdate BETWEEN @FromDate AND @ToDate AND s.cancelstatus = false
                    ");
                    if (!string.IsNullOrEmpty(branchTenantId) && Guid.TryParse(branchTenantId, out var tid))
                    {
                        sqlBuilder.Append(@" AND s.""TenantId"" = @TID");
                        cmd.Parameters.AddWithValue("TID", tid);
                    }
                    sqlBuilder.Append(@" GROUP BY b.""BranchName"", c.""category"" ORDER BY b.""BranchName"", c.""category"";");
                }
                else // Default (ProductWiseQty)
                {
                    sqlBuilder.Append(@"
                        SELECT  
                            i.itemname AS Item, SUM(t.quantity) AS Qty, b.""BranchName"" AS Branch, 0 AS Rec 
                        FROM public.tbltranssales t
                        JOIN public.tblsales s ON t.salesid = s.salesid
                        JOIN public.tblitems i ON t.itemid = i.itemid
                        JOIN public.tblbranchmaster b ON s.""TenantId"" = b.""TenantId""
                        WHERE s.""CompanyId"" = @CID AND s.billdate BETWEEN @FromDate AND @ToDate AND s.cancelstatus = false
                    ");
                    if (!string.IsNullOrEmpty(branchTenantId) && Guid.TryParse(branchTenantId, out var tid))
                    {
                        sqlBuilder.Append(@" AND s.""TenantId"" = @TID");
                        cmd.Parameters.AddWithValue("TID", tid);
                    }
                    sqlBuilder.Append(@" GROUP BY i.itemname, b.""BranchName"" ORDER BY Item;");
                }

                cmd.CommandText = sqlBuilder.ToString();
                using var reader = await cmd.ExecuteReaderAsync();

                if (reportMode == "Category" || reportMode == "Product")
                {
                    string? currentGroupKey = null;
                    decimal subQty = 0, subUnitPrice = 0, subSalesAmount = 0;

                    while (await reader.ReadAsync())
                    {
                        string groupName = (reportMode == "Category")
                            ? reader["categoryname"].ToString() ?? ""
                            : reader["itemname"].ToString() ?? "";

                        if (groupName != currentGroupKey)
                        {
                            if (currentGroupKey != null)
                            {
                                reportRows.Add(new SalesSummaryRowDto
                                {
                                    RowType = "subtotal",
                                    Quantity = subQty,
                                    UnitPrice = subUnitPrice,
                                    SalesAmount = subSalesAmount
                                });
                            }

                            reportRows.Add(new SalesSummaryRowDto
                            {
                                RowType = "header",
                                HeaderText = (reportMode == "Category") ? $"CATEGORY: {groupName}" : $"PRODUCT NAME: {groupName}"
                            });

                            currentGroupKey = groupName;
                            subQty = 0; subUnitPrice = 0; subSalesAmount = 0;
                        }

                        var qty = Convert.ToDecimal(reader["quantity"]);
                        var unitPrice = Convert.ToDecimal(reader["unitprice"]);
                        var salesAmount = Convert.ToDecimal(reader["amount"]);

                        reportRows.Add(new SalesSummaryRowDto
                        {
                            RowType = "data",
                            BranchName = reader["BranchName"].ToString() ?? "",
                            BillNo = reader["billno"].ToString() ?? "",
                            BillDate = Convert.ToDateTime(reader["billdate"]).ToString("dd/MMM/yyyy"),
                            Customer = reader["customername"].ToString() ?? "",
                            PaymentMode = reader["paymentmode"].ToString() ?? "",
                            Category = reader["categoryname"].ToString() ?? "",
                            Item = reader["itemname"].ToString() ?? "",
                            Quantity = qty,
                            UnitPrice = unitPrice,
                            SalesAmount = salesAmount
                        });

                        subQty += qty;
                        subUnitPrice += unitPrice;
                        subSalesAmount += salesAmount;
                    }

                    if (currentGroupKey != null)
                    {
                        reportRows.Add(new SalesSummaryRowDto
                        {
                            RowType = "subtotal",
                            Quantity = subQty,
                            UnitPrice = subUnitPrice,
                            SalesAmount = subSalesAmount
                        });
                    }
                }
                else if (reportMode == "CategoryWiseQty")
                {
                    while (await reader.ReadAsync())
                    {
                        reportRows.Add(new SalesSummaryRowDto
                        {
                            Branch = reader["Branch"].ToString() ?? "",
                            Category = reader["Category"].ToString() ?? "",
                            Qty = Convert.ToDecimal(reader["Quantity"])
                        });
                    }
                }
                else
                {
                    while (await reader.ReadAsync())
                    {
                        reportRows.Add(new SalesSummaryRowDto
                        {
                            Item = reader["Item"].ToString() ?? "",
                            Qty = Convert.ToDecimal(reader["Qty"]),
                            Branch = reader["Branch"].ToString() ?? "",
                            Rec = Convert.ToDecimal(reader["Rec"])
                        });
                    }
                }

                return new JsonResult(new { success = true, reportMode = reportMode, rows = reportRows });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in SalesSummary API");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        // GET: /Api/KOTApp?handler=SalesTypes&companyId=...
        public async Task<JsonResult> OnGetSalesTypesAsync(string? companyId)
        {
            var salesTypes = new List<SalesTypeDto>();
            try
            {
                if (string.IsNullOrEmpty(companyId)) companyId = User.FindFirst("CompanyId")?.Value;
                if (string.IsNullOrEmpty(companyId)) return new JsonResult(new { success = false, message = "CompanyId is required." });
                Guid cId = Guid.Parse(companyId);

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                const string sql = @"SELECT salestypeid, salestype FROM public.tblsalestypemaster ORDER BY salestype;";
                await using var cmd = new NpgsqlCommand(sql, con);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    salesTypes.Add(new SalesTypeDto
                    {
                        Id = reader.GetInt32(0),
                        Name = reader.GetString(1)
                    });
                }
                return new JsonResult(new { success = true, rows = salesTypes });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading sales types.");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        // GET: /Api/KOTApp?handler=SalesTypeReport&branchTenantId=...&paymentModeId=...&salesTypeId=...&fromDate=...&toDate=...&companyId=...
        public async Task<JsonResult> OnGetSalesTypeReportAsync(
            string branchTenantId,
            int paymentModeId,
            int salesTypeId,
            DateTime fromDate,
            DateTime toDate,
            string? companyId)
        {
            var reportRows = new List<SalesTypeReportRow>();
            try
            {
                if (string.IsNullOrEmpty(companyId)) companyId = User.FindFirst("CompanyId")?.Value;
                if (string.IsNullOrEmpty(companyId)) return new JsonResult(new { success = false, message = "CompanyId is required." });
                Guid cId = Guid.Parse(companyId);

                var sqlBuilder = new StringBuilder();
                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();
                await using var cmd = new NpgsqlCommand();

                cmd.Parameters.AddWithValue("@CompanyId", cId);
                cmd.Parameters.AddWithValue("@FromDate", fromDate.Date);
                cmd.Parameters.AddWithValue("@ToDate", toDate.Date.AddDays(1).AddSeconds(-1));

                sqlBuilder.Append(@"
                    SELECT  
                        CASE 
                            WHEN COALESCE(s.issplit, false) = true THEN (
                                SELECT string_agg(pm2.paymentmode || ' (' || tp.amount || ')', ', ')
                                FROM public.tbltranspayment tp
                                JOIN public.tblpaymentmode pm2 ON tp.paymentmodeid = pm2.paymentid
                                WHERE tp.salesid = s.salesid
                            )
                            ELSE p.paymentmode 
                        END AS paymentmode,
                        COALESCE(st.salestype, 'Unknown') AS salestype, 'N/A' AS orderno, s.billno, s.billdate,
                        c.""category"" AS categoryname, i.itemname,
                        t.unitprice, t.quantity, t.amount AS subtotal,
                        COALESCE(t.tax, 0) AS gstpercent, COALESCE(s.tax, 0) AS gstamnt,      
                        0 AS discamnt, t.amount AS totalvalue, 0 AS commpercent, 0 AS commamount,  
                        0 AS commgstpercent, 0 AS commgstamnt, 0 AS gatewaypercent, 0 AS gatewaycharge, 0 AS grandvalue
                    FROM public.tbltranssales t
                    JOIN public.tblsales s ON t.salesid = s.salesid
                    JOIN public.tblitems i ON t.itemid = i.itemid
                    JOIN public.tblcategory c ON i.categoryid = c.""categoryid""
                    JOIN public.tblbranchmaster b ON s.""TenantId"" = b.""TenantId""
                    LEFT JOIN public.tblpaymentmode p ON s.ipaymode = p.paymentid
                    LEFT JOIN public.tblsalestypemaster st ON s.salestypeid = st.salestypeid 
                    WHERE s.""CompanyId"" = @CompanyId
                      AND s.billdate BETWEEN @FromDate AND @ToDate
                      AND s.cancelstatus = false
                ");

                if (!string.IsNullOrEmpty(branchTenantId) && Guid.TryParse(branchTenantId, out var tenantId))
                {
                    sqlBuilder.Append(@" AND s.""TenantId"" = @TenantId");
                    cmd.Parameters.AddWithValue("@TenantId", tenantId);
                }
                if (paymentModeId > 0)
                {
                    sqlBuilder.Append(@" AND (
                       (COALESCE(s.issplit, false) = false AND s.ipaymode = @PaymentModeId)
                       OR
                       (COALESCE(s.issplit, false) = true AND EXISTS (
                           SELECT 1 FROM tbltranspayment tp
                           WHERE tp.salesid = s.salesid AND tp.paymentmodeid = @PaymentModeId
                       ))
                    )");
                    cmd.Parameters.AddWithValue("@PaymentModeId", paymentModeId);
                }
                if (salesTypeId > 0)
                {
                    sqlBuilder.Append(@" AND s.salestypeid = @SalesTypeId");
                    cmd.Parameters.AddWithValue("@SalesTypeId", salesTypeId);
                }

                sqlBuilder.Append(@" ORDER BY s.billdate, s.billno;");

                cmd.Connection = con;
                cmd.CommandText = sqlBuilder.ToString();

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    reportRows.Add(new SalesTypeReportRow
                    {
                        PayMode = reader["paymentmode"]?.ToString() ?? "N/A",
                        SalesType = reader["salestype"]?.ToString() ?? "N/A",
                        OrderNo = reader["orderno"]?.ToString() ?? "N/A",
                        BillNo = reader["billno"]?.ToString() ?? "N/A",
                        BillDate = reader["billdate"] != DBNull.Value ? Convert.ToDateTime(reader["billdate"]).ToString("dd/MMM/yyyy HH:mm") : "N/A",
                        Category = reader["categoryname"]?.ToString() ?? "N/A",
                        Item = reader["itemname"]?.ToString() ?? "N/A",
                        UnitPrice = reader["unitprice"] != DBNull.Value ? Convert.ToDecimal(reader["unitprice"]) : 0,
                        Qty = reader["quantity"] != DBNull.Value ? Convert.ToDecimal(reader["quantity"]) : 0,
                        SubTotal = reader["subtotal"] != DBNull.Value ? Convert.ToDecimal(reader["subtotal"]) : 0,
                        GstPercent = reader["gstpercent"] != DBNull.Value ? Convert.ToDecimal(reader["gstpercent"]) : 0,
                        GstAmnt = reader["gstamnt"] != DBNull.Value ? Convert.ToDecimal(reader["gstamnt"]) : 0,
                        DiscAmnt = reader["discamnt"] != DBNull.Value ? Convert.ToDecimal(reader["discamnt"]) : 0,
                        TotalValue = reader["totalvalue"] != DBNull.Value ? Convert.ToDecimal(reader["totalvalue"]) : 0,
                        CommPercent = reader["commpercent"] != DBNull.Value ? Convert.ToDecimal(reader["commpercent"]) : 0,
                        CommAmount = reader["commamount"] != DBNull.Value ? Convert.ToDecimal(reader["commamount"]) : 0,
                        CommGstPercent = reader["commgstpercent"] != DBNull.Value ? Convert.ToDecimal(reader["commgstpercent"]) : 0,
                        CommGstAmnt = reader["commgstamnt"] != DBNull.Value ? Convert.ToDecimal(reader["commgstamnt"]) : 0,
                        GatewayPercent = reader["gatewaypercent"] != DBNull.Value ? Convert.ToDecimal(reader["gatewaypercent"]) : 0,
                        GatewayCharge = reader["gatewaycharge"] != DBNull.Value ? Convert.ToDecimal(reader["gatewaycharge"]) : 0,
                        GrandValue = reader["grandvalue"] != DBNull.Value ? Convert.ToDecimal(reader["grandvalue"]) : 0
                    });
                }

                return new JsonResult(new { success = true, rows = reportRows });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching Sales Type Report");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        // GET: /Api/KOTApp?handler=SalesOrderReport&branchTenantId=...&paymentModeId=...&fromDate=...&toDate=...&companyId=...
        public async Task<IActionResult> OnGetSalesOrderReportAsync(
            string? branchTenantId,
            int paymentModeId,
            DateTime fromDate,
            DateTime toDate,
            string? companyId)
        {
            try
            {
                Guid cId;
                if (!Guid.TryParse(companyId, out cId))
                {
                    return new JsonResult(new { success = false, message = "Invalid Company ID" });
                }

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                var sqlBuilder = new StringBuilder();
                await using var cmd = new NpgsqlCommand();

                cmd.Parameters.AddWithValue("@CompanyId", cId);
                cmd.Parameters.AddWithValue("@FromDate", fromDate.Date);
                cmd.Parameters.AddWithValue("@ToDate", toDate.Date.AddDays(1).AddSeconds(-1));

                string baseFromAndJoins = $@"
                    FROM public.tblorder o
                    LEFT JOIN public.tblbranchmaster b ON o.""TenantId"" = b.""TenantId""
                    LEFT JOIN public.tblpaymentmode p ON o.ipaymode = p.paymentid
                    WHERE o.""CompanyId"" = @CompanyId
                      AND o.orderdate BETWEEN @FromDate AND @ToDate
                      AND (o.iscancel IS NULL OR o.iscancel != 1) 
                ";

                sqlBuilder.Append($@"
                    SELECT  
                        b.""BranchName"", o.billno, o.orderdate, o.ordertime,
                        o.netamount, 
                        (o.total - o.netamount) AS taxamount, 
                        o.total AS totalamount, 
                        o.total AS payamount,       
                        p.paymentmode AS salestype,     
                        'Orderform' AS billtype,   
                        o.paytype AS paymenttype, 
                        o.bookno, 
                        o.ordertakenby,
                        o.ordercustomername,
                        o.ordermobileno,
                        o.discountamount,
                        o.advance,
                        o.balance,
                        o.status
                    {baseFromAndJoins}
                ");

                if (!string.IsNullOrEmpty(branchTenantId) && Guid.TryParse(branchTenantId, out var tenantId))
                {
                    sqlBuilder.Append(@" AND o.""TenantId"" = @TenantId");
                    cmd.Parameters.AddWithValue("@TenantId", tenantId);
                }
                if (paymentModeId > 0)
                {
                    sqlBuilder.Append(@" AND o.ipaymode = @PaymentModeId");
                    cmd.Parameters.AddWithValue("@PaymentModeId", paymentModeId);
                }

                sqlBuilder.Append(@" ORDER BY o.orderdate, o.billno;");

                cmd.Connection = con;
                cmd.CommandText = sqlBuilder.ToString();

                var rows = new List<SalesOrderReportRow>();
                await using (var reader = await cmd.ExecuteReaderAsync())
                {
                    while (await reader.ReadAsync())
                    {
                        rows.Add(new SalesOrderReportRow
                        {
                            Branch = reader.IsDBNull(reader.GetOrdinal("BranchName")) ? string.Empty : reader.GetString(reader.GetOrdinal("BranchName")),
                            BillNo = reader.IsDBNull(reader.GetOrdinal("billno")) ? 0 : reader.GetInt32(reader.GetOrdinal("billno")),
                            BillDate = reader.IsDBNull(reader.GetOrdinal("orderdate")) ? string.Empty : Convert.ToDateTime(reader["orderdate"]).ToString("dd-MMM-yyyy"),
                            BillTime = reader.IsDBNull(reader.GetOrdinal("ordertime")) ? string.Empty : reader.GetString(reader.GetOrdinal("ordertime")),
                            NetAmount = reader.IsDBNull(reader.GetOrdinal("netamount")) ? 0m : reader.GetDecimal(reader.GetOrdinal("netamount")),
                            TaxAmount = reader.IsDBNull(reader.GetOrdinal("taxamount")) ? 0m : reader.GetDecimal(reader.GetOrdinal("taxamount")),
                            TotalAmount = reader.IsDBNull(reader.GetOrdinal("totalamount")) ? 0m : reader.GetDecimal(reader.GetOrdinal("totalamount")),
                            PayAmount = reader.IsDBNull(reader.GetOrdinal("payamount")) ? 0m : reader.GetDecimal(reader.GetOrdinal("payamount")),
                            SalesType = reader.IsDBNull(reader.GetOrdinal("salestype")) ? string.Empty : reader.GetString(reader.GetOrdinal("salestype")),
                            BillType = reader.IsDBNull(reader.GetOrdinal("billtype")) ? string.Empty : reader.GetString(reader.GetOrdinal("billtype")),
                            PaymentType = reader.IsDBNull(reader.GetOrdinal("paymenttype")) ? string.Empty : reader.GetString(reader.GetOrdinal("paymenttype")),
                            BookNo = reader.IsDBNull(reader.GetOrdinal("bookno")) ? string.Empty : reader.GetString(reader.GetOrdinal("bookno")),
                            OrderEntryBy = reader.IsDBNull(reader.GetOrdinal("ordertakenby")) ? string.Empty : reader.GetString(reader.GetOrdinal("ordertakenby")),
                            CustomerName = reader.IsDBNull(reader.GetOrdinal("ordercustomername")) ? string.Empty : reader.GetString(reader.GetOrdinal("ordercustomername")),
                            MobileNo = reader.IsDBNull(reader.GetOrdinal("ordermobileno")) ? string.Empty : reader.GetString(reader.GetOrdinal("ordermobileno")),
                            DiscountAmount = reader.IsDBNull(reader.GetOrdinal("discountamount")) ? 0m : reader.GetDecimal(reader.GetOrdinal("discountamount")),
                            Advance = reader.IsDBNull(reader.GetOrdinal("advance")) ? 0m : reader.GetDecimal(reader.GetOrdinal("advance")),
                            Balance = reader.IsDBNull(reader.GetOrdinal("balance")) ? 0m : reader.GetDecimal(reader.GetOrdinal("balance")),
                            Status = reader.IsDBNull(reader.GetOrdinal("status")) ? string.Empty : reader.GetString(reader.GetOrdinal("status"))
                        });
                    }
                }

                return new JsonResult(new SalesOrderReportResponse { Success = true, Rows = rows });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching sales order report");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        // POST: /Api/KOTApp?handler=Login
        [Microsoft.AspNetCore.Authorization.AllowAnonymous]
        public async Task<IActionResult> OnPostLoginAsync([FromBody] LoginRequest request)
        {
            try
            {
                if (request == null || string.IsNullOrEmpty(request.Username))
                    return new JsonResult(new { success = false, message = "Invalid request" });

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT ""UserId"", ""PasswordHash"", ""CompanyId"", ""TenantId"", ""Role"" 
                    FROM ""Users"" 
                    WHERE LOWER(""UserName"") = LOWER(@User) 
                    LIMIT 1";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("User", request.Username);

                await using var reader = await cmd.ExecuteReaderAsync();
                if (await reader.ReadAsync())
                {
                    string dbHash = reader.GetString(1);
                    if (BCrypt.Net.BCrypt.Verify(request.Password, dbHash)) 
                    {
                        var response = new LoginResponse
                        {
                            Success = true,
                            UserId = reader.GetGuid(0),
                            CompanyId = reader.GetGuid(2).ToString(),
                            TenantId = reader.IsDBNull(3) ? "" : reader.GetGuid(3).ToString(),
                            Role = reader.IsDBNull(4) ? "User" : reader.GetString(4),
                            Token = Guid.NewGuid().ToString() // Dummy token
                        };
                        return new JsonResult(response);
                    }
                }

                return new JsonResult(new { success = false, message = "Invalid username or password" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Login failed");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }

        // GET: /Api/KOTApp?handler=LookupCustomer&mobile=...&companyId=...&tenantId=...
        public async Task<IActionResult> OnGetLookupCustomerAsync(string mobile, string? companyId, string? tenantId)
        {
            try
            {
                if (string.IsNullOrEmpty(mobile)) return new JsonResult(new { success = false, message = "Mobile number required" });
                
                if (string.IsNullOrEmpty(companyId)) companyId = User.FindFirst("CompanyId")?.Value;
                if (string.IsNullOrEmpty(tenantId)) tenantId = User.FindFirst("TenantId")?.Value;
                
                if (string.IsNullOrEmpty(companyId)) return new JsonResult(new { success = false, message = "CompanyId required" });

                await using var con = new NpgsqlConnection(_conn);
                await con.OpenAsync();

                const string sql = @"
                    SELECT ""customername"" 
                    FROM tblcontactmaster 
                    WHERE ""mobileno"" = @Mob AND ""CompanyId"" = @CID 
                    LIMIT 1";

                await using var cmd = new NpgsqlCommand(sql, con);
                cmd.Parameters.AddWithValue("Mob", mobile);
                cmd.Parameters.AddWithValue("CID", Guid.Parse(companyId));

                var name = await cmd.ExecuteScalarAsync();
                if (name != null && name != DBNull.Value)
                {
                    return new JsonResult(new { success = true, customerName = name.ToString() });
                }

                return new JsonResult(new { success = false, message = "Customer not found" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "LookupCustomer error");
                return new JsonResult(new { success = false, message = ex.Message });
            }
        }
        // DTOs for Redis (matching KOT_Billing)
        public class KOTItemDto
        {
            public int ItemId { get; set; }
            public string ItemName { get; set; } = string.Empty;
            public decimal Qty { get; set; }
            public decimal Price { get; set; }
            public decimal Amount { get; set; }
            public int? CategoryId { get; set; }
            public int? KotNo { get; set; }
            public bool IsCancelled { get; set; }
            public bool IsCompleted { get; set; } // Kitchen status
            public string? CookingInstruction { get; set; }
        }
    }



    // Models matching KOTAPP Structure (Response)
    public class MasterDataResponse
    {
        [JsonPropertyName("tables")]
        public List<TableDto> Tables { get; set; } = new();

        [JsonPropertyName("menuItems")]
        public List<MenuItemDto> MenuItems { get; set; } = new();

        [JsonPropertyName("categories")]
        public List<string> Categories { get; set; } = new();

        [JsonPropertyName("paymentModes")]
        public List<PaymentModeDto> PaymentModes { get; set; } = new();

        [JsonPropertyName("waiters")]
        public List<UserDto> Waiters { get; set; } = new();
    }

    public class UserDto
    {
        [JsonPropertyName("id")]
        public Guid Id { get; set; }
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;
    }

    public class PaymentModeDto
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;
    }

    public class TableDto
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("status")]
        public string Status { get; set; } = "Available";

        [JsonPropertyName("capacity")]
        public int Capacity { get; set; }
        
        // Added for resume
        [JsonPropertyName("currentOrderId")]
        public int? CurrentOrderId { get; set; }
    }

    public class MenuItemDto
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("category")]
        public string Category { get; set; } = string.Empty;

        [JsonPropertyName("price")]
        public decimal Price { get; set; }

        [JsonPropertyName("description")]
        public string Description { get; set; } = string.Empty;

        [JsonPropertyName("imageUrl")]
        public string ImageUrl { get; set; } = string.Empty;

        [JsonPropertyName("categoryId")]
        public int CategoryId { get; set; }

        [JsonPropertyName("isAvailable")]
        public bool IsAvailable { get; set; } = true;
    }

    // Models for Request (Settlement)
    // Matching KOTAPP "Order" Model conceptually
    public class AppSettlementRequest
    {
        public string? CompanyId { get; set; }
        public string? TenantId { get; set; }
        
        public int TableId { get; set; } // int in KOTApp model
        
        public string? TableIdStr => TableId.ToString();

        public string TableName { get; set; } = string.Empty;

        public string? OrderBy { get; set; } // Added

        public string? CustomerName { get; set; }

        public string? CustomerPhone { get; set; }

        public decimal Total { get; set; }

        public List<AppOrderItem> Items { get; set; } = new();
        
        public List<PaymentSplitDto>? SplitPayments { get; set; } = new(); // Added
    }

    public class AppOrderItem
    {
        public int MenuItemId { get; set; }

        public decimal Price { get; set; }

        public int Quantity { get; set; }
        
        [JsonPropertyName("itemName")]
        public string? ItemName { get; set; } // Added

        [JsonPropertyName("cookingInstruction")]
        public string? CookingInstruction { get; set; }

        public decimal Amount => Price * Quantity;
        public int? CategoryId { get; set; } // Optional
        public int? KotNo { get; set; } // Optional
    }
    
    public class PaymentSplitDto
    {
        public int PaymentModeId { get; set; }
        public decimal Amount { get; set; }
    }
    public class LoginRequest
    {
        public string Username { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
    }

    public class LoginResponse
    {
        public bool Success { get; set; }
        public string? Message { get; set; }
        public Guid UserId { get; set; }
        public string CompanyId { get; set; } = string.Empty;
        public string TenantId { get; set; } = string.Empty;
        public string Role { get; set; } = string.Empty;
        public string Token { get; set; } = string.Empty;
    }

    public class PendingOrderDto
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("tableName")]
        public string TableName { get; set; } = string.Empty;

        [JsonPropertyName("orderDate")]
        public DateTime OrderDate { get; set; }

        [JsonPropertyName("status")]
        public string Status { get; set; } = "Active";

        [JsonPropertyName("total")]
        public decimal Total { get; set; }
        
        [JsonPropertyName("subtotal")]
        public decimal Subtotal { get; set; }
        
        [JsonPropertyName("tax")]
        public decimal Tax { get; set; }

        [JsonPropertyName("items")]
        public List<AppOrderItem> Items { get; set; } = new();
    }
    public class DailySummaryDto
    {
        public decimal TotalSales { get; set; }
        public int TotalOrders { get; set; }
        public List<TopSellingItemDto> TopSellingItems { get; set; } = new();
        public Dictionary<string, decimal> PaymentModeBreakdown { get; set; } = new();
    }

    public class TopSellingItemDto
    {
        public string ItemName { get; set; } = string.Empty;
        public int QuantitySold { get; set; }
        public decimal Revenue { get; set; }
    }
    
    public class OrderHistoryDto
    {
        public int Id { get; set; }
        public string TableName { get; set; } = string.Empty;
        public DateTime OrderDate { get; set; }
        public decimal Total { get; set; }
        public string Status { get; set; } = "Completed";
        public int ItemCount { get; set; }
    }

    public class CustomerSalesReportRowDto
    {
        public int SalesId { get; set; }
        public string BranchName { get; set; } = string.Empty;
        public string BillNo { get; set; } = string.Empty;
        public DateTime BillDate { get; set; }
        public decimal Tax { get; set; }
        public string SalesType { get; set; } = string.Empty;
        public decimal NetAmount { get; set; }
        public decimal DiscountAmount { get; set; }
        public decimal TotalAmount { get; set; }
        public string CustomerName { get; set; } = string.Empty;
        public string MobileNo { get; set; } = string.Empty;
    }

    public class CustomerSalesDetailDto
    {
        public string PaymentType { get; set; } = string.Empty;
        public List<CustomerSalesDetailItemDto> Items { get; set; } = new();
    }

    public class CustomerSalesDetailItemDto
    {
        public string ProductName { get; set; } = string.Empty;
        public decimal Quantity { get; set; }
        public decimal UnitPrice { get; set; }
        public decimal TotalAmount { get; set; }
    }

    public class SalesSummaryRowDto
    {
        [JsonPropertyName("rowType")]
        public string? RowType { get; set; } // "header", "data", "subtotal"

        [JsonPropertyName("headerText")]
        public string? HeaderText { get; set; }

        [JsonPropertyName("branchName")]
        public string? BranchName { get; set; }

        [JsonPropertyName("billNo")]
        public string? BillNo { get; set; }

        [JsonPropertyName("billDate")]
        public string? BillDate { get; set; }

        [JsonPropertyName("customer")]
        public string? Customer { get; set; }

        [JsonPropertyName("paymentMode")]
        public string? PaymentMode { get; set; }

        [JsonPropertyName("category")]
        public string? Category { get; set; }

        [JsonPropertyName("item")]
        public string? Item { get; set; }

        [JsonPropertyName("quantity")]
        public decimal Quantity { get; set; }

        [JsonPropertyName("unitPrice")]
        public decimal UnitPrice { get; set; }

        [JsonPropertyName("salesAmount")]
        public decimal SalesAmount { get; set; }

        // For Qty reports
        [JsonPropertyName("branch")]
        public string? Branch { get; set; }

        [JsonPropertyName("qty")]
        public decimal Qty { get; set; }

        [JsonPropertyName("rec")]
        public decimal Rec { get; set; }
    }

    public class SalesTypeDto
    {
        public int Id { get; set; }
        public string Name { get; set; }
    }

    public class SalesTypeReportRow
    {
        [JsonPropertyName("payMode")]
        public string? PayMode { get; set; }
        [JsonPropertyName("salesType")]
        public string? SalesType { get; set; }
        [JsonPropertyName("orderNo")]
        public string? OrderNo { get; set; }
        [JsonPropertyName("billNo")]
        public string? BillNo { get; set; }
        [JsonPropertyName("billDate")]
        public string? BillDate { get; set; }
        [JsonPropertyName("category")]
        public string? Category { get; set; }
        [JsonPropertyName("item")]
        public string? Item { get; set; }
        [JsonPropertyName("unitPrice")]
        public decimal UnitPrice { get; set; }
        [JsonPropertyName("qty")]
        public decimal Qty { get; set; }
        [JsonPropertyName("subTotal")]
        public decimal SubTotal { get; set; }
        [JsonPropertyName("gstPercent")]
        public decimal GstPercent { get; set; }
        [JsonPropertyName("gstAmnt")]
        public decimal GstAmnt { get; set; }
        [JsonPropertyName("discAmnt")]
        public decimal DiscAmnt { get; set; }
        [JsonPropertyName("totalValue")]
        public decimal TotalValue { get; set; }
        [JsonPropertyName("commPercent")]
        public decimal CommPercent { get; set; }
        [JsonPropertyName("commAmount")]
        public decimal CommAmount { get; set; }
        [JsonPropertyName("commGstPercent")]
        public decimal CommGstPercent { get; set; }
        [JsonPropertyName("commGstAmnt")]
        public decimal CommGstAmnt { get; set; }
        [JsonPropertyName("gatewayPercent")]
        public decimal GatewayPercent { get; set; }
        [JsonPropertyName("gatewayCharge")]
        public decimal GatewayCharge { get; set; }
        [JsonPropertyName("grandValue")]
        public decimal GrandValue { get; set; }
    }

    public class SalesOrderReportRow
    {
        [JsonPropertyName("branch")]
        public string? Branch { get; set; }
        [JsonPropertyName("billNo")]
        public int BillNo { get; set; }
        [JsonPropertyName("billDate")]
        public string? BillDate { get; set; }
        [JsonPropertyName("billTime")]
        public string? BillTime { get; set; }
        [JsonPropertyName("netAmount")]
        public decimal NetAmount { get; set; }
        [JsonPropertyName("taxAmount")]
        public decimal TaxAmount { get; set; }
        [JsonPropertyName("totalAmount")]
        public decimal TotalAmount { get; set; }
        [JsonPropertyName("payAmount")]
        public decimal PayAmount { get; set; }
        [JsonPropertyName("salesType")]
        public string? SalesType { get; set; }
        [JsonPropertyName("billType")]
        public string? BillType { get; set; }
        [JsonPropertyName("paymentType")]
        public string? PaymentType { get; set; }
        [JsonPropertyName("bookNo")]
        public string? BookNo { get; set; }
        [JsonPropertyName("orderEntryBy")]
        public string? OrderEntryBy { get; set; }
        [JsonPropertyName("customerName")]
        public string? CustomerName { get; set; }
        [JsonPropertyName("mobileNo")]
        public string? MobileNo { get; set; }
        [JsonPropertyName("discountAmount")]
        public decimal DiscountAmount { get; set; }
        [JsonPropertyName("advance")]
        public decimal Advance { get; set; }
        [JsonPropertyName("balance")]
        public decimal Balance { get; set; }
        [JsonPropertyName("status")]
        public string? Status { get; set; }
    }

    public class SalesOrderReportResponse
    {
        [JsonPropertyName("success")]
        public bool Success { get; set; }
        [JsonPropertyName("rows")]
        public List<SalesOrderReportRow> Rows { get; set; } = new();
    }
}
