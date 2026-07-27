using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using BigBakeryERP.Models;

namespace BigBakeryERP.Services
{
    public interface ICompanyService
    {
        Task<string> GetCompanyLogoAsync(Guid companyId);
        Task<ThemeSettings> GetThemeSettingsAsync(Guid companyId);
        Task SaveThemeSettingsAsync(ThemeSettings settings);
    }

    public class CompanyService : ICompanyService
    {
        private readonly string _connectionString;
        private readonly ILogger<CompanyService> _logger;

        public CompanyService(IConfiguration configuration, ILogger<CompanyService> logger)
        {
            _connectionString = configuration.GetConnectionString("MainDb");
            _logger = logger;
        }

        public async Task<string> GetCompanyLogoAsync(Guid companyId)
        {
            try
            {
                await using var conn = new NpgsqlConnection(_connectionString);
                await conn.OpenAsync();

                var sql = "SELECT \"LogoPath\" FROM tblsubcompany WHERE \"CompanyId\" = @CompanyId";
                
                await using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("CompanyId", companyId);

                var result = await cmd.ExecuteScalarAsync();
                if (result != null && result != DBNull.Value)
                {
                    return result.ToString();
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching company logo for CompanyId: {CompanyId}", companyId);
            }
            
            return null;
        }

        public async Task<ThemeSettings> GetThemeSettingsAsync(Guid companyId)
        {
            try
            {
                await using var conn = new NpgsqlConnection(_connectionString);
                await conn.OpenAsync();

                var sql = "SELECT * FROM tblthemesettings WHERE \"CompanyId\" = @CompanyId AND \"IsActive\" = TRUE LIMIT 1";
                await using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("CompanyId", companyId);

                await using var reader = await cmd.ExecuteReaderAsync();
                if (await reader.ReadAsync())
                {
                    return new ThemeSettings
                    {
                        ThemeId = reader.GetGuid(reader.GetOrdinal("ThemeId")),
                        CompanyId = reader.GetGuid(reader.GetOrdinal("CompanyId")),
                        SidebarBgColor = reader.GetString(reader.GetOrdinal("SidebarBgColor")),
                        SidebarTextColor = reader.GetString(reader.GetOrdinal("SidebarTextColor")),
                        SidebarHoverColor = reader.GetString(reader.GetOrdinal("SidebarHoverColor")),
                        SidebarActiveColor = reader.GetString(reader.GetOrdinal("SidebarActiveColor")),
                        IsActive = reader.GetBoolean(reader.GetOrdinal("IsActive"))
                    };
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching theme settings for CompanyId: {CompanyId}", companyId);
            }

            return new ThemeSettings { CompanyId = companyId }; // Default
        }

        public async Task SaveThemeSettingsAsync(ThemeSettings settings)
        {
            try
            {
                await using var conn = new NpgsqlConnection(_connectionString);
                await conn.OpenAsync();

                var sql = @"
                    INSERT INTO tblthemesettings (""ThemeId"", ""CompanyId"", ""SidebarBgColor"", ""SidebarTextColor"", ""SidebarHoverColor"", ""SidebarActiveColor"", ""IsActive"")
                    VALUES (@ThemeId, @CompanyId, @SidebarBgColor, @SidebarTextColor, @SidebarHoverColor, @SidebarActiveColor, @IsActive)
                    ON CONFLICT (""CompanyId"") DO UPDATE SET
                        ""SidebarBgColor"" = EXCLUDED.""SidebarBgColor"",
                        ""SidebarTextColor"" = EXCLUDED.""SidebarTextColor"",
                        ""SidebarHoverColor"" = EXCLUDED.""SidebarHoverColor"",
                        ""SidebarActiveColor"" = EXCLUDED.""SidebarActiveColor"",
                        ""IsActive"" = EXCLUDED.""IsActive"";";

                await using var cmd = new NpgsqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("ThemeId", settings.ThemeId == Guid.Empty ? Guid.NewGuid() : settings.ThemeId);
                cmd.Parameters.AddWithValue("CompanyId", settings.CompanyId);
                cmd.Parameters.AddWithValue("SidebarBgColor", settings.SidebarBgColor ?? "#364150");
                cmd.Parameters.AddWithValue("SidebarTextColor", settings.SidebarTextColor ?? "#b4bcc8");
                cmd.Parameters.AddWithValue("SidebarHoverColor", settings.SidebarHoverColor ?? "#2c3542");
                cmd.Parameters.AddWithValue("SidebarActiveColor", settings.SidebarActiveColor ?? "#364150");
                cmd.Parameters.AddWithValue("IsActive", settings.IsActive);

                await cmd.ExecuteNonQueryAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving theme settings for CompanyId: {CompanyId}", settings.CompanyId);
                throw;
            }
        }
    }
}
