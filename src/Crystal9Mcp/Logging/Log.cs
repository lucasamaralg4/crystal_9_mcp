using System;

namespace Crystal9Mcp.Logging
{
    /// <summary>
    /// Log do servidor. TUDO vai para stderr: stdout e canal exclusivo do JSON-RPC e
    /// qualquer byte extra la quebra o enquadramento das mensagens MCP.
    /// </summary>
    internal static class Log
    {
        public static bool Verbose =
            Environment.GetEnvironmentVariable("CRYSTAL9MCP_VERBOSE") == "1" ||
            Environment.GetEnvironmentVariable("CRYSTALMCP_VERBOSE") == "1";

        private static void Write(string level, string message)
        {
            try
            {
                Console.Error.WriteLine("[{0:HH:mm:ss.fff}] [{1}] {2}", DateTime.Now, level, message);
                Console.Error.Flush();
            }
            catch { /* stderr fechado: nunca deixar o log derrubar o servidor */ }
        }

        public static void Info(string message) { Write("INFO", message); }
        public static void Warn(string message) { Write("WARN", message); }
        public static void Error(string message) { Write("ERRO", message); }
        public static void Debug(string message) { if (Verbose) Write("DBG ", message); }

        public static void Exception(string context, Exception ex)
        {
            Write("ERRO", context + ": " + ex.GetType().Name + ": " + ex.Message);
            if (Verbose && ex.StackTrace != null) Write("DBG ", ex.StackTrace);
        }
    }
}
