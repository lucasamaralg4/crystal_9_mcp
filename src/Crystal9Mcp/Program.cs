using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Crystal9Mcp.Logging;
using Crystal9Mcp.Mcp;

namespace Crystal9Mcp
{
    internal static class Program
    {
        /// <summary>
        /// [STAThread] nao e opcional: o RDC 9 e um servidor COM apartment-threaded.
        /// Num MTA o CLR insere um proxy de marshalling que deixa o Crystal instavel
        /// (e, em varias chamadas, devolve E_FAIL sem explicacao).
        /// </summary>
        [STAThread]
        private static int Main(string[] args)
        {
            // Cultura fixa: o layout do Crystal usa numeros, e separador decimal
            // regional (pt-BR) corromperia a serializacao JSON de medidas.
            Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;

            foreach (string a in args)
            {
                if (a == "--version" || a == "-v") { Console.WriteLine(McpServer.ServerVersion); return 0; }
                if (a == "--info") { PrintInfo(); return 0; }
                if (a == "--help" || a == "-h") { PrintHelp(); return 0; }
            }

            if (IntPtr.Size != 4)
            {
                Log.Error("Processo rodando em 64-bit. O RDC 9 e estritamente 32-bit e vai falhar " +
                          "com REGDB_E_CLASSNOTREG (0x80040154). Compile com <PlatformTarget>x86.");
            }

            return RunStdioLoop();
        }

        /// <summary>
        /// Loop MCP sobre STDIO: uma mensagem JSON por linha (newline-delimited),
        /// conforme o transporte stdio do Model Context Protocol.
        ///
        /// Invariante critica: stdout carrega SOMENTE JSON-RPC. Todo diagnostico vai
        /// para stderr - um unico byte extra no stdout quebra o cliente.
        /// </summary>
        private static int RunStdioLoop()
        {
            var server = new McpServer();

            // UTF-8 sem BOM nas duas pontas: o BOM seria lido como lixo pelo cliente.
            var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false))
            {
                AutoFlush = false,
                NewLine = "\n"
            };

            Log.Info("Crystal9Mcp " + McpServer.ServerVersion + " | " +
                     Crystal.Crystal9Service.CrystalLibName + " | " +
                     (IntPtr.Size == 4 ? "x86" : "x64(!)") + " | aguardando JSON-RPC em stdin");

            string line;
            while ((line = stdin.ReadLine()) != null)
            {
                if (line.Length == 0 || string.IsNullOrWhiteSpace(line)) continue;

                JObject response;
                RpcRequest req = null;
                try
                {
                    req = JsonConvert.DeserializeObject<RpcRequest>(line);
                    if (req == null || string.IsNullOrEmpty(req.Method))
                    {
                        response = RpcResponse.Failure(req == null ? null : req.Id,
                            JsonRpcError.InvalidRequest, "Requisicao JSON-RPC invalida: 'method' ausente.");
                    }
                    else
                    {
                        // Handle devolve null para notificacoes (sem 'id'), que nao sao respondidas.
                        response = server.Handle(req);
                    }
                }
                catch (JsonException ex)
                {
                    Log.Exception("Parse", ex);
                    response = RpcResponse.Failure(null, JsonRpcError.ParseError, "JSON invalido: " + ex.Message);
                }
                catch (Exception ex)
                {
                    // Nenhuma falha de uma mensagem pode derrubar o servidor.
                    Log.Exception("Handler", ex);
                    response = RpcResponse.Failure(req == null ? null : req.Id,
                        JsonRpcError.InternalError, ex.GetType().Name + ": " + ex.Message);
                }

                if (response == null) continue;

                try
                {
                    stdout.Write(response.ToString(Formatting.None));
                    stdout.Write('\n');
                    stdout.Flush();
                }
                catch (IOException ex)
                {
                    Log.Exception("stdout fechado", ex);
                    return 1;
                }
            }

            Log.Info("stdin encerrado; finalizando servidor.");
            return 0;
        }

        private static void PrintInfo()
        {
            Console.WriteLine("Crystal9Mcp " + McpServer.ServerVersion);
            Console.WriteLine("  Server ID       : " + McpServer.ServerName);
            Console.WriteLine("  TypeLib RDC     : " + Crystal.Crystal9Service.CrystalLibName);
            Console.WriteLine("  Bitness         : " + (IntPtr.Size == 4 ? "x86 (correto)" : "x64 (INCOMPATIVEL)"));
            Console.WriteLine("  CLR             : " + Environment.Version);
            Console.WriteLine("  Apartment       : " + Thread.CurrentThread.GetApartmentState());
            Console.WriteLine("  Keycode RCAPI   : " + Crystal.CrystalLicense.Describe());
            Console.WriteLine("  Assembly        : " + Assembly.GetExecutingAssembly().Location);
            Console.WriteLine("  Twips por cm    : " + Crystal.Units.TwipsPerCm.ToString("F3", CultureInfo.InvariantCulture));
        }

        private static void PrintHelp()
        {
            Console.WriteLine("Crystal9Mcp - servidor MCP (STDIO/JSON-RPC) para Crystal Reports 9 (RDC/COM)");
            Console.WriteLine();
            Console.WriteLine("Uso: Crystal9Mcp.exe [--info | --version | --help]");
            Console.WriteLine();
            Console.WriteLine("Sem argumentos, le mensagens JSON-RPC (uma por linha) de stdin e responde em stdout.");
            Console.WriteLine("Logs vao para stderr. Defina CRYSTAL9MCP_VERBOSE=1 para stack traces.");
            Console.WriteLine();
            Console.WriteLine("Tools: crystal9_mcp_inspect_report, crystal9_mcp_manage_formula,");
            Console.WriteLine("       crystal9_mcp_manage_sql_expression, crystal9_mcp_manage_parameter,");
            Console.WriteLine("       crystal9_mcp_manage_object, crystal9_mcp_manage_table,");
            Console.WriteLine("       crystal9_mcp_manage_section, crystal9_mcp_manage_group,");
            Console.WriteLine("       crystal9_mcp_update_report_settings, crystal9_mcp_update_visual_object,");
            Console.WriteLine("       crystal9_mcp_manage_link, crystal9_mcp_export_preview_image");
        }
    }
}
