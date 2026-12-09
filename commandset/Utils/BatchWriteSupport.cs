using Autodesk.Revit.DB;
using Newtonsoft.Json.Linq;

namespace RevitMCPCommandSet.Utils
{
    public sealed class BatchWriteFailuresPreprocessor : IFailuresPreprocessor
    {
        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            foreach (var failure in accessor.GetFailureMessages())
            {
                if (failure.GetSeverity() == FailureSeverity.Warning)
                    accessor.DeleteWarning(failure);
                else
                    return FailureProcessingResult.ProceedWithRollBack;
            }

            return FailureProcessingResult.Continue;
        }
    }

    public sealed class BatchWriteResultBuilder
    {
        private readonly JArray _failed = new JArray();
        public int Matched { get; set; }
        public int Applied { get; private set; }

        public void AddApplied() => Applied++;

        public void AddFailed(long id, string reason)
        {
            _failed.Add(new JObject { ["id"] = id, ["reason"] = reason });
        }

        public JObject Build(long durationMs)
        {
            return new JObject
            {
                ["success"] = _failed.Count == 0,
                ["matched"] = Matched,
                ["applied"] = Applied,
                ["failed"] = _failed,
                ["durationMs"] = durationMs
            };
        }
    }
}
