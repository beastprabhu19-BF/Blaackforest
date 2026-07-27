using System;
using System.Collections.Generic;
using System.Data;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace BigBakeryERP.Services.ERP
{
    public class DayClosingService
    {
        private readonly string _connectionString;
        private readonly PermissionService _permissions;
        private readonly AuditService _audit;

        public DayClosingService(IConfiguration configuration, PermissionService permissions, AuditService audit)
        {
            _connectionString = configuration.GetConnectionString("MainDb");
            _permissions = permissions;
            _audit = audit;
        }

        public async Task LockDayAsync(int branchId, DateTime businessDate, decimal openingBal, decimal sales, decimal exp, decimal physicalCash, Guid userId, List<CashDenom> denoms)
        {
            await _permissions.ValidateAsync(userId, "DayClosing", "APPROVE");

            using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();

            using var trans = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            try
            {
                // Check if already locked
                using var cmdCheck = new NpgsqlCommand("SELECT Status FROM DayClosing_Header WHERE BranchId = @bid AND BusinessDate = @dt", conn, trans);
                cmdCheck.Parameters.AddWithValue("bid", branchId);
                cmdCheck.Parameters.AddWithValue("dt", businessDate);
                
                var status = await cmdCheck.ExecuteScalarAsync() as string;
                if (status == "Locked")
                    throw new InvalidOperationException($"Business Day {businessDate:yyyy-MM-dd} is already financially locked.");

                decimal diff = physicalCash - (openingBal + sales - exp);

                var sqlHeader = @"
                    INSERT INTO DayClosing_Header 
                    (BranchId, BusinessDate, OpeningBalance, TotalSales, TotalExpense, PhysicalCash, Difference, Status, LockedBy, LockedDate) 
                    VALUES (@bid, @dt, @op, @sal, @exp, @cash, @diff, 'Locked', @uid, CURRENT_TIMESTAMP)
                    ON CONFLICT (BranchId, BusinessDate) DO UPDATE SET 
                        OpeningBalance = EXCLUDED.OpeningBalance,
                        TotalSales = EXCLUDED.TotalSales,
                        TotalExpense = EXCLUDED.TotalExpense,
                        PhysicalCash = EXCLUDED.PhysicalCash,
                        Difference = EXCLUDED.Difference,
                        Status = 'Locked',
                        LockedBy = EXCLUDED.LockedBy,
                        LockedDate = CURRENT_TIMESTAMP
                    RETURNING DayCloseId;";

                using var cmdHeader = new NpgsqlCommand(sqlHeader, conn, trans);
                cmdHeader.Parameters.AddWithValue("bid", branchId);
                cmdHeader.Parameters.AddWithValue("dt", businessDate);
                cmdHeader.Parameters.AddWithValue("op", openingBal);
                cmdHeader.Parameters.AddWithValue("sal", sales);
                cmdHeader.Parameters.AddWithValue("exp", exp);
                cmdHeader.Parameters.AddWithValue("cash", physicalCash);
                cmdHeader.Parameters.AddWithValue("diff", diff);
                cmdHeader.Parameters.AddWithValue("uid", userId);

                int closeId = (int)await cmdHeader.ExecuteScalarAsync();

                // Denominations
                using var cmdDel = new NpgsqlCommand("DELETE FROM DayClosing_CashDenomination WHERE DayCloseId = @cid", conn, trans);
                cmdDel.Parameters.AddWithValue("cid", closeId);
                await cmdDel.ExecuteNonQueryAsync();

                var sqlDetail = "INSERT INTO DayClosing_CashDenomination (DayCloseId, Denomination, CountQty) VALUES (@cid, @den, @qty)";
                using var cmdDetail = new NpgsqlCommand(sqlDetail, conn, trans);
                var pCid = cmdDetail.Parameters.Add("cid", NpgsqlTypes.NpgsqlDbType.Integer);
                var pDen = cmdDetail.Parameters.Add("den", NpgsqlTypes.NpgsqlDbType.Integer);
                var pQty = cmdDetail.Parameters.Add("qty", NpgsqlTypes.NpgsqlDbType.Integer);

                await cmdDetail.PrepareAsync();

                foreach (var d in denoms)
                {
                    pCid.Value = closeId;
                    pDen.Value = d.Denomination;
                    pQty.Value = d.CountQty;
                    await cmdDetail.ExecuteNonQueryAsync();
                }

                // Explicit Status Engine Post
                using var cmdStatus = new NpgsqlCommand("CALL usp_ChangeStatus('DayClosing', @id, 'Open', 'Locked', @uid, 'Financial Day Lock Confirmed')", conn, trans);
                cmdStatus.Parameters.AddWithValue("id", closeId);
                cmdStatus.Parameters.AddWithValue("uid", userId);
                await cmdStatus.ExecuteNonQueryAsync();

                await _audit.LogAuditTrailAsync(conn, trans, "DayClosing", "LOCK", closeId, userId, "Open", "Locked");

                await trans.CommitAsync();
            }
            catch (Exception ex)
            {
                await trans.RollbackAsync();
                await _audit.InsertSystemErrorLogAsync("DayClosing", userId, ex);
                throw;
            }
        }

        public class CashDenom
        {
            public int Denomination { get; set; }
            public int CountQty { get; set; }
        }
    }
}
