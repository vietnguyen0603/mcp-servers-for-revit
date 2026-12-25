using System;
using Newtonsoft.Json.Linq;

namespace revit_mcp_plugin.Core
{
    internal static class CommandTimeoutDetector
    {
        internal static bool IsTimeout(Exception exception)
        {
            for (Exception current = exception; current != null; current = current.InnerException)
            {
                if (current is TimeoutException || ContainsTimeout(current.Message))
                    return true;
            }
            return false;
        }

        internal static bool IsTimeout(JToken result)
        {
            if (result == null)
                return false;

            if (result.Type == JTokenType.String)
                return ContainsTimeout(result.Value<string>());
            if (!(result is JObject obj))
                return false;

            JToken success = obj["success"] ?? obj["Success"];
            if (success?.Type != JTokenType.Boolean || success.Value<bool>())
                return false;

            JToken message = obj["message"] ?? obj["Message"] ?? obj["error"] ?? obj["Error"];
            return message?.Type == JTokenType.String && ContainsTimeout(message.Value<string>());
        }

        private static bool ContainsTimeout(string value)
        {
            return !string.IsNullOrEmpty(value) &&
                   (value.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    value.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0);
        }
    }
}
