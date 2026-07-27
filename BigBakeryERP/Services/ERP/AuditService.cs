using System;
using System.Data;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Microsoft.Extensions.Logging;

namespace BigBakeryERP.Services.ERP
{
    public class AuditService
    {
        private readonly string _connectionString;
        private readonly ILogger<AuditService> _logger;

        public AuditService(IConfiguration configuration, ILogger<AuditService> logger)
        {
            // We use standard ADO.NET Npgsql Connections without Entity Framework
            _connectionString = configuration.GetConnectionString("MainDb");
            _logger = logger;
        }

        public async Task InsertSystemErrorLogAsync(string moduleName, Guid userId, Exception ex)
        {
            try
            {
                using var conn = new NpgsqlConnection(_connectionString);
                await conn.OpenAsync();

                using var cmd = new NpgsqlCommand(
                    "INSERT INTO SystemError_Log (Module, UserId, ErrorMessage, StackTrace) VALUES (@mod, @usr, @msg, @stack)", conn);
                
                cmd.Parameters.AddWithValue("mod", moduleName ?? "Unknown");
                cmd.Parameters.AddWithValue("usr", userId);
                cmd.Parameters.AddWithValue("msg", ex.Message);
                cmd.Parameters.AddWithValue("stack", ex.StackTrace ?? "");

                await cmd.ExecuteNonQueryAsync();
            }
            catch (Exception fallbackEx)
            {
                // Fallback to text file logger if DB logger fails
                _logger.LogCritical(fallbackEx, "CRITICAL: SystemError_Log DB Insert Failed while attempting to log: {OriginalError}", ex.Message);
            }
        }

        public async Task LogAuditTrailAsync(
            NpgsqlConnection conn, 
            NpgsqlTransaction trans, 
            string module, 
            string actionType, 
            int recordId, 
            Guid userId, 
            string oldVal = "", 
            string newVal = "")
        {
            // Note: Accepts active connection and transaction to enlist in the same scope 
            // as the business operation, enforcing ACID properties.
            var sql = @"
                INSERT INTO Audit_Logs_Global 
                    (ModuleSlug, ActionType, UserId, Remarks, PreviousValue, NewValue) 
                VALUES 
                    (@mod, @act, @usr, @rem, 
                     CAST(NULLIF(@old, '') AS JSONB), 
                     CAST(NULLIF(@new, '') AS JSONB))";

            using var cmd = new NpgsqlCommand(sql, conn, trans);
            cmd.Parameters.AddWithValue("mod", module);
            cmd.Parameters.AddWithValue("act", actionType);
            cmd.Parameters.AddWithValue("usr", userId == Guid.Empty ? (object)DBNull.Value : userId);
            cmd.Parameters.AddWithValue("rem", $"RecordId: {recordId}");
            
            // For JSONB columns we want actual valid JSON strings, or null if empty
            string oldJson = string.IsNullOrWhiteSpace(oldVal) ? null : (oldVal.StartsWith("{") || oldVal.StartsWith("[") ? oldVal : $"\"{oldVal}\"");
            string newJson = string.IsNullOrWhiteSpace(newVal) ? null : (newVal.StartsWith("{") || newVal.StartsWith("[") ? newVal : $"\"{newVal}\"");

            cmd.Parameters.Add(new NpgsqlParameter("old", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object)oldJson ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("new", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object)newJson ?? DBNull.Value });

            await cmd.ExecuteNonQueryAsync();
        }
    }
}
