using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Crystal9Mcp.Mcp
{
    /// <summary>Codigos de erro JSON-RPC 2.0 usados pelo servidor.</summary>
    internal static class JsonRpcError
    {
        public const int ParseError = -32700;
        public const int InvalidRequest = -32600;
        public const int MethodNotFound = -32601;
        public const int InvalidParams = -32602;
        public const int InternalError = -32603;
    }

    /// <summary>Mensagem recebida. 'Id' ausente identifica uma notificacao (nao se responde).</summary>
    internal sealed class RpcRequest
    {
        [JsonProperty("jsonrpc")] public string JsonRpc { get; set; }
        [JsonProperty("id")] public JToken Id { get; set; }
        [JsonProperty("method")] public string Method { get; set; }
        [JsonProperty("params")] public JToken Params { get; set; }

        [JsonIgnore] public bool IsNotification { get { return Id == null || Id.Type == JTokenType.Null; } }
    }

    internal static class RpcResponse
    {
        public static JObject Success(JToken id, JToken result)
        {
            return new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["result"] = result ?? new JObject()
            };
        }

        public static JObject Failure(JToken id, int code, string message, JToken data = null)
        {
            var err = new JObject
            {
                ["code"] = code,
                ["message"] = message
            };
            if (data != null) err["data"] = data;

            return new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id ?? JValue.CreateNull(),
                ["error"] = err
            };
        }
    }
}
