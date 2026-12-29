using System;

using pyRevitLabs.Json.Linq;

namespace pyRevitCLI {
    /// <summary>
    /// A JSON-RPC failure a modern-era request ends with: carries the code, message and optional
    /// <c>data</c> the server writes as the error response.
    /// </summary>
    internal sealed class McpRequestException : Exception {
        public McpRequestException(int code, string message, JObject details = null) : base(message) {
            Code = code;
            Details = details;
        }

        public int Code { get; }

        public JObject Details { get; }
    }

    /// <summary>
    /// The MCP 2026-07-28 revision's wire rules for <c>pyrevit mcp</c>: stateless requests carrying their
    /// protocol version in <c>params._meta</c>, <c>server/discover</c>, and the result envelope.
    /// </summary>
    /// <remarks>
    /// A request is modern-era when its <c>_meta</c> holds either of the two required protocol keys; every other
    /// request, including <c>initialize</c>, keeps the legacy semantics and output byte for byte.
    /// </remarks>
    internal static class McpProtocol {
        public const string Version = "2026-07-28";
        public const string VersionKey = "io.modelcontextprotocol/protocolVersion";
        public const string ClientInfoKey = "io.modelcontextprotocol/clientInfo";
        public const string CapabilitiesKey = "io.modelcontextprotocol/clientCapabilities";
        public const string ServerInfoKey = "io.modelcontextprotocol/serverInfo";
        public const string SkillsExtensionKey = "io.modelcontextprotocol/skills";
        public const long CacheTtlMs = 300000;
        public const int MaxEchoedVersionLength = 256;
        public const int InvalidParams = -32602;
        public const int UnsupportedVersion = -32022;

        /// <summary>
        /// True when <paramref name="parameters"/> carries modern-era protocol metadata.
        /// </summary>
        public static bool IsModern(JObject parameters) {
            return parameters["_meta"] is JObject meta && (meta.Property(VersionKey) != null || meta.Property(CapabilitiesKey) != null);
        }

        /// <summary>
        /// The client name a modern-era request reports in <c>_meta["io.modelcontextprotocol/clientInfo"].name</c>,
        /// or null when it is absent or not a string. The spec makes it optional and display-only, so a malformed
        /// value is ignored rather than refused.
        /// </summary>
        public static string ClientName(JObject parameters) {
            return (((parameters["_meta"] as JObject)?[ClientInfoKey] as JObject)?["name"] as JValue)?.Value as string;
        }

        /// <summary>
        /// Checks the required <c>_meta</c> keys of a modern-era request.
        /// </summary>
        /// <exception cref="McpRequestException">
        /// -32602 when a required key is missing or malformed; -32022 when the version is not <see cref="Version"/>.
        /// </exception>
        public static void Validate(JObject parameters) {
            var meta = (JObject)parameters["_meta"];
            var requested = (meta[VersionKey] as JValue)?.Value as string;
            if (requested == null)
                throw new McpRequestException(InvalidParams, "Invalid params: '_meta' needs a string '" + VersionKey + "'.");
            if (meta[CapabilitiesKey] is not JObject)
                throw new McpRequestException(InvalidParams, "Invalid params: '_meta' needs an object '" + CapabilitiesKey + "'.");
            if (requested != Version) {
                throw new McpRequestException(UnsupportedVersion, "Unsupported protocol version", new JObject {
                    ["supported"] = new JArray(Version),
                    ["requested"] = requested.Length > MaxEchoedVersionLength ? requested.Substring(0, MaxEchoedVersionLength) : requested,
                });
            }
        }

        /// <summary>
        /// Marks <paramref name="result"/> as a modern-era result and adds the server info to its <c>_meta</c>;
        /// <paramref name="cacheable"/> adds the <c>ttlMs</c> and <c>cacheScope</c> hints. <paramref name="cacheScope"/>
        /// must be <c>private</c> for a result that depends on the user's profile, because <c>public</c> lets any
        /// cache share it between users.
        /// </summary>
        public static JObject Complete(JObject result, bool cacheable = false, string cacheScope = "public") {
            result.AddFirst(new JProperty("resultType", "complete"));
            var meta = result["_meta"] as JObject ?? new JObject();
            meta[ServerInfoKey] = new JObject { ["name"] = "pyrevit", ["version"] = PyRevitCLI.CLIInfoVersion };
            result["_meta"] = meta;
            if (cacheable) {
                result["ttlMs"] = CacheTtlMs;
                result["cacheScope"] = cacheScope;
            }
            return result;
        }

        /// <summary>
        /// The cache scope for a result that lists skill names: <c>private</c> once user skills are enabled,
        /// because their names then depend on the profile.
        /// </summary>
        public static string SkillNamesCacheScope(bool userSkillsEnabled) => userSkillsEnabled ? "private" : "public";

        /// <summary>
        /// The <c>server/discover</c> result: the one supported version, the capabilities (the skills extension is
        /// always declared) and the same instructions legacy clients get from <c>initialize</c>. Always cached
        /// <c>private</c>: the instructions embed the install hint, which depends on the server's working folder and
        /// the user profile.
        /// </summary>
        public static JObject Discover(string instructions) {
            return Complete(new JObject {
                ["supportedVersions"] = new JArray(Version),
                ["capabilities"] = new JObject {
                    ["tools"] = new JObject(),
                    ["resources"] = new JObject(),
                    ["extensions"] = new JObject { [SkillsExtensionKey] = new JObject() },
                },
                ["instructions"] = instructions,
            }, cacheable: true, cacheScope: "private");
        }
    }
}
