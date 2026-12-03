using MySqlConnector;
using System.Text.Json;

namespace MonitorAndStart.v3.Data
{
    public static class Db
    {
        public static string ConnectionString { get; set; } =
            "Server=localhost;Database=monitorandstart;Uid=root;Pwd=;";
        public static string? UpdateUrl { get; private set; }

        public static void LoadFromDirectory(string? baseDir)
        {
            if (string.IsNullOrWhiteSpace(baseDir)) baseDir = AppContext.BaseDirectory;
            var path = Path.Combine(baseDir, "appsettings.json");
            if (!File.Exists(path)) return;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.TryGetProperty("ConnectionStrings", out var csNode)
                    && csNode.TryGetProperty("Default", out var defaultNode))
                {
                    var cs = defaultNode.GetString();
                    if (!string.IsNullOrWhiteSpace(cs)) ConnectionString = cs!;
                }

                if (doc.RootElement.TryGetProperty("Updates", out var updatesNode)
                    && updatesNode.TryGetProperty("Url", out var updateUrlNode))
                {
                    UpdateUrl = updateUrlNode.GetString();
                }
            }
            catch { }
        }

        public static MySqlConnection Open() => new(ConnectionString);
    }
}
