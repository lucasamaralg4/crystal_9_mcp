using System;
using System.Runtime.InteropServices;

namespace Crystal9Mcp.Crystal
{
    /// <summary>
    /// Erro de dominio ja traduzido para linguagem util ao chamador.
    /// O RDC 9 devolve HRESULTs opacos; esta classe os converte em causa provavel.
    /// </summary>
    internal sealed class CrystalException : Exception
    {
        public int HResult32 { get; private set; }
        public string Hint { get; private set; }

        public CrystalException(string message, string hint = null, int hresult = 0, Exception inner = null)
            : base(message, inner)
        {
            Hint = hint;
            HResult32 = hresult;
        }

        /// <summary>Traduz COMException do RDC 9 para mensagem acionavel.</summary>
        public static CrystalException FromCom(COMException ex, string context)
        {
            int hr = ex.ErrorCode;
            string hint;

            switch ((uint)hr)
            {
                case 0x80040154: // REGDB_E_CLASSNOTREG
                    hint = "TypeLib do Crystal 9 nao registrada NESTE bitness. O RDC 9 e 32-bit: " +
                           "confirme que o processo esta rodando como x86 (PlatformTarget=x86) e que " +
                           "craxdrt9.dll esta registrada (regsvr32 na versao 32-bit).";
                    break;
                case 0x80004005: // E_FAIL
                    hint = "Falha generica do motor. Causas frequentes: caminho do .rpt invalido, " +
                           "relatorio de versao incompativel, ou driver de banco ausente.";
                    break;
                case 0x80070005: // E_ACCESSDENIED
                    hint = "Acesso negado ao arquivo. Verifique permissoes e se o .rpt esta aberto " +
                           "no Crystal Designer.";
                    break;
                case 0x80030002: // STG_E_FILENOTFOUND
                    hint = "Arquivo nao encontrado pelo motor do Crystal.";
                    break;
                case 0x8004081B:
                    hint = "Logon de banco necessario. Informe 'logon' na chamada da tool.";
                    break;
                default:
                    hint = "HRESULT nao mapeado do RDC 9. Rode com CRYSTAL9MCP_VERBOSE=1 para stack trace.";
                    break;
            }

            string msg = string.Format("{0}: COMException 0x{1:X8} - {2}", context, (uint)hr,
                                       (ex.Message ?? string.Empty).Trim());
            return new CrystalException(msg, hint, hr, ex);
        }
    }
}
