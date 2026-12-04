using System;
using System.IO;
using System.Text;

namespace PetitPlanetFpsUnlocker
{
    /// <summary>
    /// Stores and persists user preferences in a local config.ini next to the executable.
    /// </summary>
    public sealed class AppConfig
    {
        public const int MinFps = 30;
        public const int MaxFps = 360;
        public const int DefaultFps = 120;
        public const string DefaultGameExeName = "PetitPlanet.exe";

        public string GamePath { get; set; }
        public int TargetFps { get; set; }
        public bool MinimizeOnLaunch { get; set; }
        public bool MinimizeToTrayOnClose { get; set; }
        public string LaunchArgs { get; set; }

        public AppConfig()
        {
            GamePath = DetectLocalGameExe();
            TargetFps = DefaultFps;
            MinimizeOnLaunch = true;
            MinimizeToTrayOnClose = true;
            LaunchArgs = string.Empty;
        }

        private static string ConfigFilePath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.ini"); }
        }

        /// <summary>
        /// If the tool is placed directly inside the game directory, automatically pick up PetitPlanet.exe.
        /// </summary>
        private static string DetectLocalGameExe()
        {
            try
            {
                string localCandidate = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, DefaultGameExeName);
                if (File.Exists(localCandidate))
                    return localCandidate;
            }
            catch
            {
                // Ignore filesystem access errors
            }
            return string.Empty;
        }

        public static AppConfig Load()
        {
            var cfg = new AppConfig();
            try
            {
                if (!File.Exists(ConfigFilePath))
                    return cfg;

                foreach (string rawLine in File.ReadAllLines(ConfigFilePath, Encoding.UTF8))
                {
                    string line = rawLine.Trim();
                    if (string.IsNullOrEmpty(line) || line.StartsWith("#") || line.StartsWith(";"))
                        continue;

                    int eq = line.IndexOf('=');
                    if (eq <= 0)
                        continue;

                    string key = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1).Trim();

                    switch (key)
                    {
                        case "GamePath":
                            if (!string.IsNullOrEmpty(val))
                                cfg.GamePath = val;
                            break;
                        case "TargetFps":
                            int fps;
                            if (int.TryParse(val, out fps) && fps >= MinFps && fps <= MaxFps)
                                cfg.TargetFps = fps;
                            break;
                        case "MinimizeOnLaunch":
                            bool minOnLaunch;
                            if (bool.TryParse(val, out minOnLaunch))
                                cfg.MinimizeOnLaunch = minOnLaunch;
                            break;
                        case "MinimizeToTrayOnClose":
                            bool minOnClose;
                            if (bool.TryParse(val, out minOnClose))
                                cfg.MinimizeToTrayOnClose = minOnClose;
                            break;
                        case "LaunchArgs":
                            cfg.LaunchArgs = val;
                            break;
                    }
                }
            }
            catch
            {
                // Fall back to default configuration when config.ini is unreadable
            }
            return cfg;
        }

        public void Save()
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("# PetitPlanet FPS Unlocker Configuration");
                sb.AppendLine("GamePath=" + (GamePath ?? string.Empty));
                sb.AppendLine("TargetFps=" + TargetFps);
                sb.AppendLine("MinimizeOnLaunch=" + MinimizeOnLaunch);
                sb.AppendLine("MinimizeToTrayOnClose=" + MinimizeToTrayOnClose);
                sb.AppendLine("LaunchArgs=" + (LaunchArgs ?? string.Empty));
                File.WriteAllText(ConfigFilePath, sb.ToString(), Encoding.UTF8);
            }
            catch
            {
                // Ignore save errors (e.g., read-only directory)
            }
        }
    }
}
