using Newtonsoft.Json;
using RevitMCPSDK.API.Interfaces;
using revit_mcp_plugin.Utils;
using System;
using System.IO;

namespace revit_mcp_plugin.Configuration
{
    public class ConfigurationManager
    {
        private readonly ILogger _logger;
        private readonly string _configPath;

        public FrameworkConfig Config { get; private set; }

        public ConfigurationManager(ILogger logger)
        {
            _logger = logger;

            // Configuration file path.
            _configPath = PathManager.GetCommandRegistryFilePath();
        }

        /// <summary>
        /// <para>Load configuration from a JSON file.</para>
        /// </summary>
        public void LoadConfiguration()
        {
            try
            {
                if (File.Exists(_configPath))
                {
                    string json = File.ReadAllText(_configPath);
                    Config = JsonConvert.DeserializeObject<FrameworkConfig>(json);
                    _logger.Info("Configuration file loaded: {0}", _configPath);
                    EnsureRequiredCommands();
                }
                else
                {
                    _logger.Error("No configuration file found.");
                }
            }
            catch (Exception ex)
            {
                _logger.Error("Failed to load configuration file: {0}", ex.Message);
            }

            // Register load time.
            _lastConfigLoadTime = DateTime.Now;
        }

        /// <summary>
        /// Commands the MCP server relies on for correctness, registered even when the per-PC
        /// Settings registry predates them (it only lists commands enabled when Settings was last
        /// saved, and kit updates do not rewrite it). Without get_wire_units the server cannot
        /// learn the document unit and feet documents get every length 304.8x too big.
        /// </summary>
        private static readonly string[] RequiredCommands = { "get_wire_units" };

        private const string RequiredCommandAssembly = "RevitMCPCommandSet\\{VERSION}\\RevitMCPCommandSet.dll";

        private void EnsureRequiredCommands()
        {
            if (Config == null)
                return;
            if (Config.Commands == null)
                Config.Commands = new System.Collections.Generic.List<CommandConfig>();
            foreach (var name in RequiredCommands)
            {
                var existing = Config.Commands.Find(c => string.Equals(c.CommandName, name, StringComparison.Ordinal));
                if (existing != null)
                {
                    existing.Enabled = true;
                    continue;
                }
                Config.Commands.Add(new CommandConfig { CommandName = name, AssemblyPath = RequiredCommandAssembly, Enabled = true });
                _logger.Info("Registered required command {0} missing from the Settings registry.", name);
            }
        }

        ///// <summary>
        ///  <para>Reload configuration.</para>
        ///// </summary>
        //public void RefreshConfiguration()
        //{
        //    LoadConfiguration();
        //    _logger.Info("Configuration has been reloaded.");
        //}

        //public bool HasConfigChanged()
        //{
        //    if (!File.Exists(_configPath))
        //        return false;

        //    DateTime lastWrite = File.GetLastWriteTime(_configPath);
        //    return lastWrite > _lastConfigLoadTime;
        //}

        private DateTime _lastConfigLoadTime;
    }
}
