using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Newtonsoft.Json.Linq;
using RevitMCPSDK.API.Interfaces;
using System;
using System.Collections.Generic;
using System.Linq;

namespace revit_mcp_plugin.Core
{
    public enum FailureHandlingMode
    {
        /// <summary>Do nothing: Revit shows its warning / error dialogs.</summary>
        Off,
        /// <summary>Delete warnings; roll the transaction back on errors.</summary>
        Rollback,
        /// <summary>Delete warnings; apply Revit's default resolution to errors (may delete elements).</summary>
        Resolve
    }

    /// <summary>
    /// Global transaction failure handler. While an MCP command is in flight it
    /// answers the warnings / errors left over by the command's transactions so no
    /// modal failure dialog blocks Revit, and records them for the MCP response.
    /// Per-transaction IFailuresPreprocessors run first and keep working.
    /// </summary>
    public static class FailureGuard
    {
        // Resolving an error and committing makes Revit re-check the transaction;
        // stop resolving if the same transaction keeps coming back.
        private const int MaxResolveRounds = 10;
        private static readonly TimeSpan ResolveRoundWindow = TimeSpan.FromSeconds(5);

        private static ControlledApplication _app;
        private static ILogger _logger;
        private static string _lastResolvedTransaction;
        private static DateTime _lastResolvedAt;
        private static int _resolveRounds;

        public static FailureHandlingMode Mode { get; set; } = FailureHandlingMode.Rollback;

        public static void Register(ControlledApplication app, ILogger logger)
        {
            if (_app != null) return;
            _app = app;
            _logger = logger;
            _app.FailuresProcessing += OnFailuresProcessing;
        }

        public static void Unregister()
        {
            if (_app == null) return;
            _app.FailuresProcessing -= OnFailuresProcessing;
            _app = null;
        }

        public static FailureHandlingMode ParseMode(string value)
        {
            return Enum.TryParse(value, true, out FailureHandlingMode mode) ? mode : FailureHandlingMode.Rollback;
        }

        private static void OnFailuresProcessing(object sender, FailuresProcessingEventArgs e)
        {
            if (Mode == FailureHandlingMode.Off || !McpCommandScope.IsActive) return;

            try
            {
                var accessor = e.GetFailuresAccessor();
                var messages = accessor.GetFailureMessages();
                if (messages.Count == 0) return;

                string transaction = SafeTransactionName(accessor);
                bool resolve = Mode == FailureHandlingMode.Resolve && NextResolveRound(transaction);
                bool rollback = false;
                bool resolved = false;

                foreach (var failure in messages)
                {
                    // Read everything first: DeleteWarning / ResolveFailure invalidate the accessor.
                    var severity = failure.GetSeverity();
                    var record = new JObject
                    {
                        ["transaction"] = transaction,
                        ["severity"] = severity.ToString(),
                        ["message"] = failure.GetDescriptionText(),
                        ["elementIds"] = new JArray(failure.GetFailingElementIds().Select(id => id.ToString()))
                    };
                    string action;

                    if (severity == FailureSeverity.Warning)
                    {
                        accessor.DeleteWarning(failure);
                        action = "dismissed";
                    }
                    else if (severity == FailureSeverity.Error && resolve && failure.HasResolutions())
                    {
                        accessor.ResolveFailure(failure);
                        resolved = true;
                        action = "resolved";
                    }
                    else
                    {
                        rollback = true;
                        action = "rolledBack";
                    }

                    record["action"] = action;
                    McpCommandScope.RecordFailure(record);
                }

                if (rollback)
                {
                    // Without ClearAfterRollback Revit still shows the errors after rolling back.
                    var options = accessor.GetFailureHandlingOptions();
                    options.SetClearAfterRollback(true);
                    accessor.SetFailureHandlingOptions(options);
                    e.SetProcessingResult(FailureProcessingResult.ProceedWithRollBack);
                }
                else if (resolved)
                {
                    e.SetProcessingResult(FailureProcessingResult.ProceedWithCommit);
                }
                else
                {
                    e.SetProcessingResult(FailureProcessingResult.Continue);
                }

                _logger?.Info("FailureGuard: {0} failure(s) in '{1}' -> {2}", messages.Count, transaction,
                    rollback ? "rolled back" : resolved ? "resolved" : "warnings dismissed");
            }
            catch (Exception ex)
            {
                // Never break the transaction from here; Revit falls back to its dialog.
                _logger?.Error("FailureGuard failed: {0}", ex.Message);
            }
        }

        private static bool NextResolveRound(string transaction)
        {
            var now = DateTime.Now;
            if (transaction == _lastResolvedTransaction && now - _lastResolvedAt < ResolveRoundWindow)
                _resolveRounds++;
            else
                _resolveRounds = 1;
            _lastResolvedTransaction = transaction;
            _lastResolvedAt = now;
            return _resolveRounds <= MaxResolveRounds;
        }

        private static string SafeTransactionName(FailuresAccessor accessor)
        {
            try { return accessor.GetTransactionName(); }
            catch { return ""; }
        }
    }
}
