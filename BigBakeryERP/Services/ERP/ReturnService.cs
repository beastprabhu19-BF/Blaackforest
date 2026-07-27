using System;
using System.Collections.Generic;
using System.Data;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace BigBakeryERP.Services.ERP
{
    public class ReturnService
    {
        private readonly string _connectionString;
        private readonly PermissionService _permissions;
        private readonly AuditService _audit;

        public ReturnService(IConfiguration configuration, PermissionService permissions, AuditService audit)
        {
            _connectionString = configuration.GetConnectionString("MainDb");
            _permissions = permissions;
            _audit = audit;
        }

        public async Task ProcessReturnAsync(int branchId, int dispatchId, Guid userId, List<FGReturnDetail> details)
        {
            await _permissions.ValidateAsync(userId, "FGReturn", "CREATE");

            using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();

            using var trans = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            try
            {
                var sqlHeader = @"
                    INSERT INTO FG_Return_Header 
                    (BranchId, DispatchId, Status, CreatedBy, CreatedDate) 
                    VALUES (@bid, @did, 'Processed', @uid, CURRENT_TIMESTAMP)
                    RETURNING ReturnId;";

                using var cmdHeader = new NpgsqlCommand(sqlHeader, conn, trans);
                cmdHeader.Parameters.AddWithValue("bid", branchId);
                cmdHeader.Parameters.AddWithValue("did", dispatchId);
                cmdHeader.Parameters.AddWithValue("uid", userId);

                int returnId = (int)await cmdHeader.ExecuteScalarAsync();

                var sqlDetail = @"
                    INSERT INTO FG_Return_Detail 
                    (ReturnId, ItemId, ReturnQty, Reason) 
                    VALUES (@rid, @iid, @retqty, @rsn)";
                
                using var cmdDetail = new NpgsqlCommand(sqlDetail, conn, trans);
                var pRid = cmdDetail.Parameters.Add("rid", NpgsqlTypes.NpgsqlDbType.Integer);
                var pIid = cmdDetail.Parameters.Add("iid", NpgsqlTypes.NpgsqlDbType.Integer);
                var pRet = cmdDetail.Parameters.Add("retqty", NpgsqlTypes.NpgsqlDbType.Numeric);
                var pRsn = cmdDetail.Parameters.Add("rsn", NpgsqlTypes.NpgsqlDbType.Varchar);

                await cmdDetail.PrepareAsync();

                var sqlLedger = "CALL usp_PostReturn(@bid, @iid, @qty, @refId)";
                using var cmdLedger = new NpgsqlCommand(sqlLedger, conn, trans);
                var lBid = cmdLedger.Parameters.Add("bid", NpgsqlTypes.NpgsqlDbType.Integer);
                var lIid = cmdLedger.Parameters.Add("iid", NpgsqlTypes.NpgsqlDbType.Integer);
                var lQty = cmdLedger.Parameters.Add("qty", NpgsqlTypes.NpgsqlDbType.Numeric);
                var lRefId = cmdLedger.Parameters.Add("refId", NpgsqlTypes.NpgsqlDbType.Integer);

                await cmdLedger.PrepareAsync();

                foreach (var d in details)
                {
                    // 1. Write map
                    pRid.Value = returnId;
                    pIid.Value = d.ItemId;
                    pRet.Value = d.ReturnQty;
                    pRsn.Value = d.Reason ?? (object)DBNull.Value;
                    await cmdDetail.ExecuteNonQueryAsync();

                    // 2. Post Out to Ledger
                    lBid.Value = branchId;
                    lIid.Value = d.ItemId;
                    lQty.Value = d.ReturnQty;
                    lRefId.Value = returnId;
                    await cmdLedger.ExecuteNonQueryAsync();
                }

                await _audit.LogAuditTrailAsync(conn, trans, "FGReturn", "CREATE", returnId, userId);
                await trans.CommitAsync();
            }
            catch (Exception ex)
            {
                await trans.RollbackAsync();
                await _audit.InsertSystemErrorLogAsync("FGReturn", userId, ex);
                throw;
            }
        }

        public class FGReturnDetail
        {
            public int ItemId { get; set; }
            public decimal ReturnQty { get; set; }
            public string Reason { get; set; }
        }
    }
}
