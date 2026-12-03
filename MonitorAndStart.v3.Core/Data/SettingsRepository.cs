using Dapper;
using Dapper.Contrib.Extensions;
using MonitorAndStart.v3.Models;
using MySqlConnector;
using System;
using System.Threading.Tasks;

namespace MonitorAndStart.v3.Data
{
    public class MySqlSettingsRepository : ISettingsRepository
    {
        private readonly Func<MySqlConnection> _factory;
        public MySqlSettingsRepository(Func<MySqlConnection>? factory = null) => _factory = factory ?? Db.Open;

        public async Task<Settings?> GetAsync(string pcName)
        {
            using var db = _factory();
            return await db.QueryFirstOrDefaultAsync<Settings>("SELECT * FROM settings WHERE pcname = @pcName", new { pcName });
        }

        public async Task<Settings?> SaveAsync(Settings settings)
        {
            using var db = _factory();
            settings.PcName = string.IsNullOrWhiteSpace(settings.PcName) ? Environment.MachineName : settings.PcName;
            var exists = await db.QueryFirstOrDefaultAsync<Settings>("SELECT * FROM settings WHERE pcname = @pcName", new { settings.PcName });
            if (exists is null) await db.InsertAsync(settings); else await db.UpdateAsync(settings);
            return await db.QueryFirstOrDefaultAsync<Settings>("SELECT * FROM settings WHERE pcname = @pcName", new { settings.PcName });
        }
    }
}