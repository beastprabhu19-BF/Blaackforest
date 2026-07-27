using System;
using System.Collections.Generic;
using System.Data;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace BigBakeryERP.Services.ERP
{
    public class DemandService
    {
        private readonly string _connectionString;
        private readonly PermissionService _permissions;
        private readonly AuditService _audit;

        public DemandService(IConfiguration configuration, PermissionService permissions, AuditService audit)
        {
            _connectionString = configuration.GetConnectionString("MainDb");
            _permissions = permissions;
            _audit = audit;
        }

        public async Task<int> SubmitBranchDemandAsync(int branchId, int templateId, decimal version, DateTime demandDate, DateTime deliveryDate, Guid userId, List<DemandDetail> details)
        {
            // 1. Permission Check
            await _permissions.ValidateAsync(userId, "BranchDemand", "CREATE");

            using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();

            // 2. Day Lock Check
            await CheckDayLockAsync(conn, branchId, demandDate);

            // Start Transaction Scope
            using var trans = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            try
            {
                // Core Insert (Header)
                var sqlHeader = @"
                    INSERT INTO BranchDemand_Header 
                    (BranchId, TemplateId, TemplateVersion, DemandDate, DeliveryDate, Status, CreatedBy) 
                    VALUES (@bid, @tid, @tver, @ddate, @deldate, 'Submitted', @uid)
                    RETURNING DemandId;";

                using var cmdHeader = new NpgsqlCommand(sqlHeader, conn, trans);
                cmdHeader.Parameters.AddWithValue("bid", branchId);
                cmdHeader.Parameters.AddWithValue("tid", templateId);
                cmdHeader.Parameters.AddWithValue("tver", version);
                cmdHeader.Parameters.AddWithValue("ddate", demandDate);
                cmdHeader.Parameters.AddWithValue("deldate", deliveryDate);
                cmdHeader.Parameters.AddWithValue("uid", userId);

                int demandId = (int)await cmdHeader.ExecuteScalarAsync();

                // Core Insert (Details)
                var sqlDetail = @"
                    INSERT INTO BranchDemand_Detail 
                    (DemandId, ItemId, DefaultQty, AdjustedQty, Remarks) 
                    VALUES (@did, @iid, @defqty, @adjqty, @rmk)";
                
                using var cmdDetail = new NpgsqlCommand(sqlDetail, conn, trans);
                var pDid = cmdDetail.Parameters.Add("did", NpgsqlTypes.NpgsqlDbType.Integer);
                var pIid = cmdDetail.Parameters.Add("iid", NpgsqlTypes.NpgsqlDbType.Integer);
                var pDef = cmdDetail.Parameters.Add("defqty", NpgsqlTypes.NpgsqlDbType.Numeric);
                var pAdj = cmdDetail.Parameters.Add("adjqty", NpgsqlTypes.NpgsqlDbType.Numeric);
                var pRmk = cmdDetail.Parameters.Add("rmk", NpgsqlTypes.NpgsqlDbType.Varchar);

                // Prepare statement for speed
                await cmdDetail.PrepareAsync();

                foreach (var d in details)
                {
                    pDid.Value = demandId;
                    pIid.Value = d.ItemId;
                    pDef.Value = d.DefaultQty;
                    pAdj.Value = d.AdjustedQty;
                    pRmk.Value = d.Remarks ?? (object)DBNull.Value;
                    await cmdDetail.ExecuteNonQueryAsync();
                }

                // 3. Status Transition engine call directly using Postgres SP
                using var cmdStatus = new NpgsqlCommand("CALL usp_ChangeStatus('BranchDemand', @id, 'Draft', 'Submitted', @uid, 'Initial Branch Submission')", conn, trans);
                cmdStatus.Parameters.AddWithValue("id", demandId);
                cmdStatus.Parameters.AddWithValue("uid", userId);
                await cmdStatus.ExecuteNonQueryAsync();

                // 4. Audit Log
                await _audit.LogAuditTrailAsync(conn, trans, "BranchDemand", "SUBMIT", demandId, userId, null, "Demand Indent Submitted");

                // Commit
                await trans.CommitAsync();
                return demandId;
            }
            catch (Exception ex)
            {
                await trans.RollbackAsync();
                await _audit.InsertSystemErrorLogAsync("BranchDemand", userId, ex);
                throw;
            }
        }

        public async Task UpdateDemandAsync(int demandId, Guid userId, int versionProvided, List<DemandDetail> details)
        {
            await _permissions.ValidateAsync(userId, "BranchDemand", "EDIT");

            using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();

            // Concurrency & Lock check
            await CheckConcurrencyAndLockAsync(conn, demandId, versionProvided);

            using var trans = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            try
            {
                // Delete existing details
                using var cmdDel = new NpgsqlCommand("DELETE FROM BranchDemand_Detail WHERE DemandId = @did", conn, trans);
                cmdDel.Parameters.AddWithValue("did", demandId);
                await cmdDel.ExecuteNonQueryAsync();

                // Insert updated details
                var sqlDetail = "INSERT INTO BranchDemand_Detail (DemandId, ItemId, DefaultQty, AdjustedQty, Remarks) VALUES (@did, @iid, @defqty, @adjqty, @rmk)";
                using var cmdDetail = new NpgsqlCommand(sqlDetail, conn, trans);
                var pDid = cmdDetail.Parameters.Add("did", NpgsqlTypes.NpgsqlDbType.Integer);
                var pIid = cmdDetail.Parameters.Add("iid", NpgsqlTypes.NpgsqlDbType.Integer);
                var pDef = cmdDetail.Parameters.Add("defqty", NpgsqlTypes.NpgsqlDbType.Numeric);
                var pAdj = cmdDetail.Parameters.Add("adjqty", NpgsqlTypes.NpgsqlDbType.Numeric);
                var pRmk = cmdDetail.Parameters.Add("rmk", NpgsqlTypes.NpgsqlDbType.Varchar);

                await cmdDetail.PrepareAsync();
                foreach (var d in details)
                {
                    pDid.Value = demandId;
                    pIid.Value = d.ItemId;
                    pDef.Value = d.DefaultQty;
                    pAdj.Value = d.AdjustedQty;
                    pRmk.Value = d.Remarks ?? (object)DBNull.Value;
                    await cmdDetail.ExecuteNonQueryAsync();
                }

                // Optimistic concurrency increment
                using var cmdUpd = new NpgsqlCommand("UPDATE BranchDemand_Header SET Version = Version + 1, ModifiedBy = @uid, ModifiedDate = CURRENT_TIMESTAMP WHERE DemandId = @did", conn, trans);
                cmdUpd.Parameters.AddWithValue("uid", userId);
                cmdUpd.Parameters.AddWithValue("did", demandId);
                await cmdUpd.ExecuteNonQueryAsync();

                await _audit.LogAuditTrailAsync(conn, trans, "BranchDemand", "UPDATE", demandId, userId);
                
                await trans.CommitAsync();
            }
            catch (Exception ex)
            {
                await trans.RollbackAsync();
                await _audit.InsertSystemErrorLogAsync("BranchDemand", userId, ex);
                throw;
            }
        }

        private async Task CheckDayLockAsync(NpgsqlConnection conn, int branchId, DateTime date)
        {
            using var cmd = new NpgsqlCommand("SELECT usp_CheckDayLock(@bid, @dt)", conn);
            cmd.Parameters.AddWithValue("bid", branchId);
            cmd.Parameters.AddWithValue("dt", date);
            await cmd.ExecuteScalarAsync(); 
        }

        private async Task CheckConcurrencyAndLockAsync(NpgsqlConnection conn, int demandId, int incomingVersion)
        {
            using var cmd = new NpgsqlCommand("SELECT Version, IsLocked FROM BranchDemand_Header WHERE DemandId = @did", conn);
            cmd.Parameters.AddWithValue("did", demandId);
            
            using var reader = await cmd.ExecuteReaderAsync();
            if (await reader.ReadAsync())
            {
                int currentVersion = reader.GetInt32(0);
                bool isLocked = reader.GetBoolean(1);

                if (isLocked)
                    throw new InvalidOperationException($"Demand {demandId} is currently locked by the System/Admin.");
                
                if (currentVersion != incomingVersion)
                    throw new DBConcurrencyException($"Record was modified by another user. (Current Version: {currentVersion}, Incoming: {incomingVersion})");
            }
            else
            {
                throw new KeyNotFoundException($"Demand {demandId} not found.");
            }
        }

        public class DemandDetail
        {
            public int ItemId { get; set; }
            public decimal DefaultQty { get; set; }
            public decimal AdjustedQty { get; set; }
            public string Remarks { get; set; }
        }
    }
}
