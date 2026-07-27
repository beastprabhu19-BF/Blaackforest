using System;
using System.Collections.Generic;
using System.Data;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Npgsql;

public class DbInspector
{
    private readonly string _conn;

    public DbInspector(string conn)
    {
        _conn = conn;
    }

    public async Task<List<string>> GetTriggers()
    {
        var triggers = new List<string>();
        try
        {
            await using var con = new NpgsqlConnection(_conn);
            await con.OpenAsync();
            const string sql = "SELECT event_object_table, trigger_name FROM information_schema.triggers";
            await using var cmd = new NpgsqlCommand(sql, con);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                triggers.Add($"{reader.GetString(0)}: {reader.GetString(1)}");
            }
        }
        catch (Exception ex)
        {
            triggers.Add("Error: " + ex.Message);
        }
        return triggers;
    }
}
