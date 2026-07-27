using System;
using System.Collections.Generic;
using System.Data;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace BigBakeryERP.Services.ERP
{
    public class StockService
    {
        private readonly string _connectionString;
        private readonly PermissionService _permissions;
        private readonly AuditService _audit;

        public StockService(IConfiguration configuration, PermissionService permissions, AuditService audit)
        {
            _connectionString = configuration.GetConnectionString("MainDb");
            _permissions = permissions;
            _audit = audit;
        }

        public async Task ConfirmStockInAsync(int branchId, int dispatchId, Guid userId, List<StockInDetail> details)
        {
            await _permissions.ValidateAsync(userId, "StockIn", "CREATE");

            using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();

            using var trans = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            try
            {
                var sqlHeader = @"
                    INSERT INTO StockIn_Confirmation_Header 
                    (BranchId, DispatchId, Status, ConfirmedBy, ConfirmedDate) 
                    VALUES (@bid, @did, 'Confirmed', @uid, CURRENT_TIMESTAMP)
                    RETURNING StockInId;";

                using var cmdHeader = new NpgsqlCommand(sqlHeader, conn, trans);
                cmdHeader.Parameters.AddWithValue("bid", branchId);
                cmdHeader.Parameters.AddWithValue("did", dispatchId);
                cmdHeader.Parameters.AddWithValue("uid", userId);

                int stockInId = (int)await cmdHeader.ExecuteScalarAsync();

                var sqlDetail = @"
                    INSERT INTO StockIn_Confirmation_Detail 
                    (StockInId, ItemId, DispatchedQty, ReceivedQty, DifferenceReason) 
                    VALUES (@sid, @iid, @dispqty, @recvqty, @rsn)";
                
                using var cmdDetail = new NpgsqlCommand(sqlDetail, conn, trans);
                var pSid = cmdDetail.Parameters.Add("sid", NpgsqlTypes.NpgsqlDbType.Integer);
                var pIid = cmdDetail.Parameters.Add("iid", NpgsqlTypes.NpgsqlDbType.Integer);
                var pDisp = cmdDetail.Parameters.Add("dispqty", NpgsqlTypes.NpgsqlDbType.Numeric);
                var pRecv = cmdDetail.Parameters.Add("recvqty", NpgsqlTypes.NpgsqlDbType.Numeric);
                var pRsn = cmdDetail.Parameters.Add("rsn", NpgsqlTypes.NpgsqlDbType.Varchar);

                await cmdDetail.PrepareAsync();

                // Call Ledger engine SP explicitly for EACH received item
                var sqlLedger = "CALL usp_PostStockIn(@bid, @iid, @qty, @refId)";
                using var cmdLedger = new NpgsqlCommand(sqlLedger, conn, trans);
                var lBid = cmdLedger.Parameters.Add("bid", NpgsqlTypes.NpgsqlDbType.Integer);
                var lIid = cmdLedger.Parameters.Add("iid", NpgsqlTypes.NpgsqlDbType.Integer);
                var lQty = cmdLedger.Parameters.Add("qty", NpgsqlTypes.NpgsqlDbType.Numeric);
                var lRefId = cmdLedger.Parameters.Add("refId", NpgsqlTypes.NpgsqlDbType.Integer);

                await cmdLedger.PrepareAsync();

                foreach (var d in details)
                {
                    // 1. Write detail map
                    pSid.Value = stockInId;
                    pIid.Value = d.ItemId;
                    pDisp.Value = d.DispatchedQty;
                    pRecv.Value = d.ReceivedQty;
                    pRsn.Value = d.DifferenceReason ?? (object)DBNull.Value;
                    await cmdDetail.ExecuteNonQueryAsync();

                    // 2. Post to FG Ledger immediately via strict SP
                    lBid.Value = branchId;
                    lIid.Value = d.ItemId;
                    lQty.Value = d.ReceivedQty;
                    lRefId.Value = stockInId;
                    await cmdLedger.ExecuteNonQueryAsync();
                }

                await _audit.LogAuditTrailAsync(conn, trans, "StockIn", "CONFIRM", stockInId, userId);

                // Commit Transaction explicitly
                await trans.CommitAsync();
            }
            catch (Exception ex)
            {
                await trans.RollbackAsync();
                await _audit.InsertSystemErrorLogAsync("StockIn", userId, ex);
                throw;
            }
        }

        public class StockInDetail
        {
            public int ItemId { get; set; }
            public decimal DispatchedQty { get; set; }
            public decimal ReceivedQty { get; set; }
            public string DifferenceReason { get; set; }
        }
    }
}
