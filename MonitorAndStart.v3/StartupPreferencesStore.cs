using System.IO;
using System.Text.Json;

namespace MonitorAndStart.v3
{
    internal sealed class StartupPreferences
    {
        public bool StartHiddenInTray { get; set; }
    }

    internal static class StartupPreferencesStore
    {
        private static readonly string FilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MonitorAndStart",
            "startup-preferences.json");

        public static StartupPreferences Load()
        {
            if (!File.Exists(FilePath))
                return new StartupPreferences();

            return JsonSerializer.Deserialize<StartupPreferences>(File.ReadAllText(FilePath))
                ?? new StartupPreferences();
        }

        public static void Save(StartupPreferences preferences)
        {
            string? directory = Path.GetDirectoryName(FilePath);
            if (directory is not null)
                Directory.CreateDirectory(directory);

            File.WriteAllText(FilePath, JsonSerializer.Serialize(preferences));
        }
    }
}
