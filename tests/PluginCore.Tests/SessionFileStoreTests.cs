using System.Globalization;
using Newtonsoft.Json.Linq;
using revit_mcp_plugin.Core;
using TUnit.Assertions;
using TUnit.Core;

namespace PluginCore.Tests;

public class SessionFileStoreTests
{
    [Test]
    public async Task RoundTrip_PreservesTheIsoTextAndLivePeer()
    {
        using var sandbox = new Sandbox();
        DateTime start = new DateTime(2026, 12, 25, 10, 20, 30, 123, DateTimeKind.Utc).AddTicks(4567);
        string path = sandbox.PathFor(123);
        SessionFileStore.WriteAtomic(path, Session(123, start));
        var result = new SessionFileStore(new FakeInspector(123, ProcessInspectionResult.Running, start.AddMilliseconds(800))).ReadValid(path);
        await Assert.That(result).IsNotNull();
        await Assert.That(result["processStartUtc"].Type).IsEqualTo(JTokenType.String);
        await Assert.That(result.Value<string>("processStartUtc")).IsEqualTo(Format(start));
        await Assert.That(File.Exists(path)).IsTrue();
    }

    [Test]
    public async Task DeadPid_IsCleaned()
    {
        using var sandbox = new Sandbox();
        string path = sandbox.PathFor(321);
        SessionFileStore.WriteAtomic(path, Session(321, DateTime.UtcNow));
        var result = new SessionFileStore(new FakeInspector(321, ProcessInspectionResult.Missing, default)).ReadValid(path);
        await Assert.That(result).IsNull();
        await Assert.That(File.Exists(path)).IsFalse();
    }

    [Test]
    public async Task ReusedPidWithDifferentStart_IsCleaned()
    {
        using var sandbox = new Sandbox();
        DateTime advertised = DateTime.UtcNow.AddMinutes(-10);
        string path = sandbox.PathFor(654);
        SessionFileStore.WriteAtomic(path, Session(654, advertised));
        var result = new SessionFileStore(new FakeInspector(654, ProcessInspectionResult.Running, advertised.AddMinutes(5))).ReadValid(path);
        await Assert.That(result).IsNull();
        await Assert.That(File.Exists(path)).IsFalse();
    }

    [Test]
    public async Task MalformedOrUninspectableFiles_AreKept()
    {
        using var sandbox = new Sandbox();
        string malformed = sandbox.PathFor(777);
        await File.WriteAllTextAsync(malformed, "{not-json");
        var store = new SessionFileStore(new FakeInspector(777, ProcessInspectionResult.Unknown, default));
        await Assert.That(store.ReadValid(malformed)).IsNull();
        await Assert.That(File.Exists(malformed)).IsTrue();

        string unclear = sandbox.PathFor(778);
        SessionFileStore.WriteAtomic(unclear, Session(778, DateTime.UtcNow));
        await Assert.That(store.ReadValid(unclear)).IsNull();
        await Assert.That(File.Exists(unclear)).IsTrue();

        string invalidSchema = sandbox.PathFor(779);
        var invalid = Session(780, DateTime.UtcNow);
        invalid["schema"] = 2;
        invalid["port"] = 70000;
        SessionFileStore.WriteAtomic(invalidSchema, invalid);
        await Assert.That(store.ReadValid(invalidSchema)).IsNull();
        await Assert.That(File.Exists(invalidSchema)).IsTrue();
    }

    [Test]
    public async Task AtomicReplace_SucceedsWhileReaderAllowsReplace()
    {
        using var sandbox = new Sandbox();
        string path = sandbox.PathFor(888);
        DateTime start = DateTime.UtcNow;
        SessionFileStore.WriteAtomic(path, Session(888, start));

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            SessionFileStore.WriteAtomic(path, Session(888, start.AddSeconds(1)));

        var result = new SessionFileStore(new FakeInspector(888, ProcessInspectionResult.Running, start.AddSeconds(1))).ReadValid(path);
        await Assert.That(result).IsNotNull();
    }

    private static JObject Session(int pid, DateTime start) => new()
    {
        ["schema"] = 1,
        ["sessionId"] = Guid.NewGuid().ToString("D"),
        ["pid"] = pid,
        ["processStartUtc"] = Format(start),
        ["port"] = 8080
    };

    private static string Format(DateTime value) => value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);

    private sealed class FakeInspector : IProcessInspector
    {
        private readonly int _pid;
        private readonly ProcessInspectionResult _result;
        private readonly DateTime _start;
        public FakeInspector(int pid, ProcessInspectionResult result, DateTime start) { _pid = pid; _result = result; _start = start; }
        public ProcessInspectionResult GetStartUtc(int pid, out DateTime startUtc) { startUtc = _start; return pid == _pid ? _result : ProcessInspectionResult.Unknown; }
    }

    private sealed class Sandbox : IDisposable
    {
        private readonly string _directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "plugin-core-tests-" + Guid.NewGuid().ToString("N"));
        public Sandbox() { Directory.CreateDirectory(_directory); }
        public string PathFor(int pid) => System.IO.Path.Combine(_directory, pid + ".json");
        public void Dispose() { try { Directory.Delete(_directory, true); } catch { } }
    }
}
