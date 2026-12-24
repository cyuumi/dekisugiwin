using System;
using System.IO;
using System.Xml;

namespace dekisugiwin.Core
{
    public static class ConfigManager
    {
        private static string _appBaseDir = null;

        public static string AppBaseDir
        {
            get
            {
                if (string.IsNullOrEmpty(_appBaseDir))
                {
                    _appBaseDir = CoreLifecycleEngine.BaseDir;
                }
                return _appBaseDir;
            }
        }

        public static string SettingsPath
        {
            get { return Path.Combine(AppBaseDir, @"config\settings.xml"); }
        }

        public static string ConfigYamlPath
        {
            get { return Path.Combine(AppBaseDir, @"config\config.yaml"); }
        }

        public static string OriginalYamlPath
        {
            get { return Path.Combine(AppBaseDir, @"config\original.yaml"); }
        }

        public static string OverridesDir
        {
            get { return Path.Combine(AppBaseDir, @"config\overrides"); }
        }

        public static string RuntimeYamlPath
        {
            get { return Path.Combine(AppBaseDir, @"config\runtime.yaml"); }
        }

        public static string GetActiveConfigPath(string runMode)
        {
            return (string.Equals(runMode, "native", StringComparison.OrdinalIgnoreCase))
                ? OriginalYamlPath
                : ConfigYamlPath;
        }

        public static string GetRunMode()
        {
            lock (CoreLifecycleEngine.SettingsXmlLock)
            {
                try
                {
                    if (File.Exists(SettingsPath))
                    {
                        XmlDocument doc = CoreLifecycleEngine.CreateSafeXmlDocument();
                        doc.Load(SettingsPath);
                        var node = (doc.DocumentElement != null) ? doc.DocumentElement.SelectSingleNode("RunMode") : null;
                        if (node != null && !string.IsNullOrEmpty(node.InnerText))
                        {
                            return node.InnerText.Trim().ToLower();
                        }
                    }
                }
                catch {}
                return "custom";
            }
        }

        public static void SetRunMode(string mode)
        {
            try
            {
                CoreLifecycleEngine.SetRunMode(mode);
            }
            catch {}
        }
    }
}
