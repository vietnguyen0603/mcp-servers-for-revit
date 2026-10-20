using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;

namespace revit_mcp_plugin.Core
{
    /// <summary>
    /// Marks an MCP command as in flight. Opened on the socket thread around
    /// command.Execute; Revit event handlers on the UI thread (FailuresProcessing)
    /// only act while a scope is open, so the user's own work is never touched,
    /// and record what they did into every open scope for the MCP response.
    /// </summary>
    public sealed class McpCommandScope : IDisposable
    {
        private const int MaxRecords = 50;

        private static readonly object Sync = new object();
        private static readonly List<McpCommandScope> Open = new List<McpCommandScope>();

        private readonly List<JObject> _failures = new List<JObject>();
        private int _droppedFailures;

        public string Method { get; }

        private McpCommandScope(string method)
        {
            Method = method;
        }

        public static bool IsActive
        {
            get { lock (Sync) return Open.Count > 0; }
        }

        public static McpCommandScope Enter(string method)
        {
            var scope = new McpCommandScope(method);
            lock (Sync) Open.Add(scope);
            return scope;
        }

        public void Dispose()
        {
            lock (Sync) Open.Remove(this);
        }

        /// <summary>
        /// Records a handled transaction failure in every open scope (the UI thread
        /// cannot tell which of several concurrent commands caused it).
        /// </summary>
        public static void RecordFailure(JObject record)
        {
            lock (Sync)
            {
                foreach (var scope in Open)
                {
                    if (scope._failures.Count < MaxRecords)
                        scope._failures.Add((JObject)record.DeepClone());
                    else
                        scope._droppedFailures++;
                }
            }
        }

        public bool HasFailures
        {
            get { lock (Sync) return _failures.Count > 0; }
        }

        /// <summary>
        /// Report block added to the command result: what Revit raised and what
        /// was done with it instead of showing a dialog.
        /// </summary>
        public JObject GetReport()
        {
            lock (Sync)
            {
                var report = new JObject
                {
                    ["handling"] = FailureGuard.Mode.ToString().ToLowerInvariant(),
                    ["items"] = new JArray(_failures)
                };
                if (_droppedFailures > 0)
                    report["notListed"] = _droppedFailures;
                return report;
            }
        }

        /// <summary>One-line summary for error messages.</summary>
        public string GetSummary()
        {
            lock (Sync)
            {
                var parts = new List<string>();
                foreach (var f in _failures)
                    parts.Add($"{f["severity"]} '{f["message"]}' ({f["action"]})");
                if (_droppedFailures > 0)
                    parts.Add($"+{_droppedFailures} more");
                return string.Join("; ", parts);
            }
        }
    }
}
