using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RevitMCPSDK.API.Interfaces;
using revit_mcp_plugin.Utils;

namespace revit_mcp_plugin.Core
{
    internal sealed class SessionService
    {
        private readonly object _sync = new object();
        private readonly ILogger _logger;
        private readonly SessionFileStore _fileStore;
        private JObject _session;
        private string _sessionPath;

        public SessionService(ILogger logger)
        {
            _logger = logger;
            _fileStore = new SessionFileStore(new SystemProcessInspector());
        }

        public void Start(int port, string revitVersion, string pluginVersion, string activeDocument, IList<string> openDocuments)
        {
            lock (_sync)
            {
                try
                {
                    var process = Process.GetCurrentProcess();
                    _session = new JObject
                    {
                        ["schema"] = 1,
                        ["sessionId"] = Guid.NewGuid().ToString("D"),
                        ["pid"] = process.Id,
                        ["processStartUtc"] = FormatUtc(process.StartTime.ToUniversalTime()),
                        ["port"] = port,
                        ["revitVersion"] = revitVersion ?? string.Empty,
                        ["pluginVersion"] = pluginVersion ?? string.Empty,
                        ["activeDocument"] = activeDocument == null ? JValue.CreateNull() : new JValue(activeDocument),
                        ["openDocuments"] = new JArray(openDocuments ?? new List<string>()),
                        ["updatedUtc"] = FormatUtc(DateTime.UtcNow)
                    };
                    _sessionPath = Path.Combine(PathManager.GetSessionsDirectoryPath(), process.Id + ".json");
                    WriteLocked();
                }
                catch (Exception ex)
                {
                    _sessionPath = null;
                    if (_session == null)
                        _session = new JObject { ["sessionId"] = Guid.NewGuid().ToString("D") };
                    LogWarning("Unable to initialize MCP session file: {0}", ex.Message);
                }
            }
        }

        public void Update(string activeDocument, IList<string> openDocuments)
        {
            lock (_sync)
            {
                if (_session == null)
                    return;

                _session["activeDocument"] = activeDocument == null ? JValue.CreateNull() : new JValue(activeDocument);
                _session["openDocuments"] = new JArray(openDocuments ?? new List<string>());
                _session["updatedUtc"] = FormatUtc(DateTime.UtcNow);
                WriteLocked();
            }
        }

        public void Stop()
        {
            lock (_sync)
            {
                try
                {
                    if (!string.IsNullOrEmpty(_sessionPath) && File.Exists(_sessionPath))
                        File.Delete(_sessionPath);
                }
                catch (Exception ex)
                {
                    LogWarning("Unable to remove MCP session file: {0}", ex.Message);
                }
                finally
                {
                    _session = null;
                    _sessionPath = null;
                }
            }
        }

        public JObject GetCurrent(bool isBusy)
        {
            lock (_sync)
            {
                var result = _session == null ? new JObject() : (JObject)_session.DeepClone();
                result["state"] = isBusy ? "busy" : "ready";
                return result;
            }
        }

        public JArray GetSessions(bool isBusy)
        {
            var sessions = new JArray();
            var current = GetCurrent(isBusy);
            int currentPid = current.Value<int?>("pid") ?? -1;
            if (currentPid >= 0)
                sessions.Add(current);

            try
            {
                foreach (string path in Directory.GetFiles(PathManager.GetSessionsDirectoryPath(), "*.json"))
                {
                    JObject session = _fileStore.ReadValid(path);
                    if (session == null || session.Value<int?>("pid") == currentPid)
                        continue;

                    session["state"] = "unknown";
                    sessions.Add(session);
                }
            }
            catch (Exception ex)
            {
                LogWarning("Unable to enumerate MCP session files: {0}", ex.Message);
            }

            return sessions;
        }

        private void WriteLocked()
        {
            if (_session == null || string.IsNullOrEmpty(_sessionPath))
                return;

            try
            {
                SessionFileStore.WriteAtomic(_sessionPath, _session);
            }
            catch (Exception ex)
            {
                LogWarning("Unable to write MCP session file: {0}", ex.Message);
            }
        }

        private static string FormatUtc(DateTime value)
        {
            return value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);
        }

        private static void TryDelete(string path)
        {
            SessionFileStore.TryDelete(path);
        }

        private void LogWarning(string message, params object[] arguments)
        {
            try { _logger.Warning(message, arguments); } catch { }
        }
    }
}
