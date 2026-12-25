using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace revit_mcp_plugin.Core
{
    internal enum ProcessInspectionResult
    {
        Running,
        Missing,
        Unknown
    }

    internal interface IProcessInspector
    {
        ProcessInspectionResult GetStartUtc(int pid, out DateTime startUtc);
    }

    internal sealed class SystemProcessInspector : IProcessInspector
    {
        public ProcessInspectionResult GetStartUtc(int pid, out DateTime startUtc)
        {
            startUtc = default(DateTime);
            try
            {
                using (var process = Process.GetProcessById(pid))
                {
                    startUtc = process.StartTime.ToUniversalTime();
                    return ProcessInspectionResult.Running;
                }
            }
            catch (ArgumentException)
            {
                return ProcessInspectionResult.Missing;
            }
            catch
            {
                return ProcessInspectionResult.Unknown;
            }
        }
    }

    internal sealed class SessionFileStore
    {
        private readonly IProcessInspector _processInspector;

        internal SessionFileStore(IProcessInspector processInspector)
        {
            _processInspector = processInspector;
        }

        internal JObject ReadValid(string path)
        {
            JObject session;
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                using (var textReader = new StreamReader(stream, Encoding.UTF8, true))
                using (var jsonReader = new JsonTextReader(textReader) { DateParseHandling = DateParseHandling.None })
                    session = JObject.Load(jsonReader);
            }
            catch
            {
                return null;
            }

            int pid;
            DateTime advertisedStartUtc;
            try
            {
                if (!TryValidate(path, session, out pid, out advertisedStartUtc))
                    return null;
            }
            catch
            {
                return null;
            }

            ProcessInspectionResult inspection = _processInspector.GetStartUtc(pid, out DateTime processStartUtc);
            if (inspection == ProcessInspectionResult.Running &&
                Math.Abs((processStartUtc - advertisedStartUtc).TotalSeconds) <= 1.0)
                return session;
            if (inspection == ProcessInspectionResult.Missing ||
                inspection == ProcessInspectionResult.Running)
                TryDelete(path);
            return null;
        }

        internal static void WriteAtomic(string path, JObject session)
        {
            const int attempts = 3;
            for (int attempt = 0; attempt < attempts; attempt++)
            {
                string temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllText(temporaryPath, session.ToString(Formatting.None), new UTF8Encoding(false));
                    if (File.Exists(path))
                        File.Replace(temporaryPath, path, null);
                    else
                        File.Move(temporaryPath, path);
                    return;
                }
                catch (IOException)
                {
                    TryDelete(temporaryPath);
                    if (attempt + 1 == attempts)
                        throw;
                    System.Threading.Thread.Sleep(20);
                }
                catch
                {
                    TryDelete(temporaryPath);
                    throw;
                }

                TryDelete(temporaryPath);
            }
        }

        private static bool TryValidate(string path, JObject session, out int pid, out DateTime startUtc)
        {
            pid = 0;
            startUtc = default(DateTime);
            string fileName = Path.GetFileNameWithoutExtension(path);
            JToken startToken = session["processStartUtc"];
            int? schema = session.Value<int?>("schema");
            int? advertisedPid = session.Value<int?>("pid");
            int? port = session.Value<int?>("port");
            if (schema != 1 || !advertisedPid.HasValue ||
                !int.TryParse(fileName, NumberStyles.None, CultureInfo.InvariantCulture, out int filePid) ||
                advertisedPid.Value != filePid || advertisedPid.Value <= 0 ||
                !port.HasValue || port.Value < 1 || port.Value > 65535 ||
                startToken == null || startToken.Type != JTokenType.String)
                return false;
            string startText = startToken.Value<string>();
            if (string.IsNullOrEmpty(startText) || !startText.EndsWith("Z", StringComparison.Ordinal) ||
                !DateTime.TryParse(startText, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out startUtc))
                return false;
            pid = advertisedPid.Value;
            return true;
        }

        internal static void TryDelete(string path)
        {
            try { File.Delete(path); } catch { }
        }
    }
}
