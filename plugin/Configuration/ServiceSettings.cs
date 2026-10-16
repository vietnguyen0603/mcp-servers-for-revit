using Newtonsoft.Json;

namespace revit_mcp_plugin.Configuration
{
    /// <summary>
    /// <para>Service settings.</para>
    /// </summary>
    public class ServiceSettings
    {
        /// <summary>
        /// <para>Log level.</para>
        /// </summary>
        [JsonProperty("logLevel")]
        public string LogLevel { get; set; } = "Info";

        /// <summary>
        /// <para>Socket service port.</para>
        /// </summary>
        [JsonProperty("port")]
        public int Port { get; set; } = 8080;

        /// <summary>
        /// <para>Transaction failures raised during MCP commands: "rollback" (default),
        /// "resolve" (Revit's default resolution, may delete elements) or "off" (show Revit's dialogs).</para>
        /// </summary>
        [JsonProperty("failureHandling")]
        public string FailureHandling { get; set; } = "rollback";

    }
}
