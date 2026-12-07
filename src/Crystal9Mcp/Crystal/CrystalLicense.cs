using System;
using Microsoft.Win32;
using Crystal9Mcp.Logging;

namespace Crystal9Mcp.Crystal
{
    /// <summary>
    /// Keycode da Report Creation API (RCAPI) do RDC 9.
    ///
    /// O RDC separa duas licencas. A de runtime permite ALTERAR o que ja existe - texto de
    /// formula, geometria, fonte, SaveAs - e funciona sem keycode nenhum. Ja CRIAR ou APAGAR
    /// elementos (FormulaFields.Add, Section.AddTextObject, TableLinks.Add/Delete,
    /// Application.NewReport...) exige a RCAPI, e o portao dela e exatamente
    /// Application.SetLicenseKeycode: passe um keycode de report creation valido antes de
    /// abrir o relatorio e as APIs de criacao liberam.
    ///
    /// Medido nesta maquina: os keycodes registrados em
    ///   HKLM\SOFTWARE\Crystal Decisions\9.0\Crystal Reports\Keycodes\{CR Ent, CR Net}
    /// nao servem - 'CR Ent' e aceito por SetLicenseKeycode mas nao libera criacao, e
    /// 'CR Net' e recusado com "Invalid report creation keycode". Ou seja, a instalacao
    /// tem licenca do Crystal Reports, mas nao do SKU Report Creation API.
    ///
    /// Esta classe aplica o keycode assim mesmo, para que basta definir
    /// CRYSTAL9MCP_KEYCODE com um keycode RCAPI valido para as APIs de criacao passarem a
    /// funcionar, sem mudar uma linha de codigo.
    /// </summary>
    internal static class CrystalLicense
    {
        private const string KeycodesPath = @"SOFTWARE\Crystal Decisions\9.0\Crystal Reports\Keycodes";

        /// <summary>De onde veio o keycode em uso: "env", "registro:CR Ent", ou null.</summary>
        public static string Source { get; private set; }

        /// <summary>Keycode resolvido, ou null se nenhum foi encontrado.</summary>
        public static string Keycode { get; private set; }

        /// <summary>Mensagem do motor caso SetLicenseKeycode tenha recusado o keycode.</summary>
        public static string LastError { get; private set; }

        /// <summary>True se SetLicenseKeycode aceitou (nao garante que a RCAPI liberou).</summary>
        public static bool Accepted { get; private set; }

        /// <summary>True depois da primeira tentativa real de aplicar o keycode no motor.</summary>
        public static bool Applied { get; private set; }

        static CrystalLicense() { Resolve(); }

        private static void Resolve()
        {
            string fromEnv = Environment.GetEnvironmentVariable("CRYSTAL9MCP_KEYCODE");
            if (!string.IsNullOrWhiteSpace(fromEnv))
            {
                Keycode = fromEnv.Trim();
                Source = "env:CRYSTAL9MCP_KEYCODE";
                return;
            }

            string fromLegacyEnv = Environment.GetEnvironmentVariable("CRYSTALMCP_KEYCODE");
            if (!string.IsNullOrWhiteSpace(fromLegacyEnv))
            {
                Keycode = fromLegacyEnv.Trim();
                Source = "env:CRYSTALMCP_KEYCODE";
                return;
            }

            // Processo x86: o acesso a HKLM\SOFTWARE ja e redirecionado para WOW6432Node.
            foreach (string name in new[] { "CR Ent", "CR Net" })
            {
                string code = ReadKeycode(name);
                if (code == null) continue;
                Keycode = code;
                Source = "registro:" + name;
                return;
            }
        }

        /// <summary>
        /// O valor padrao da subchave e multilinha no formato
        /// "1\n&lt;keycode&gt;\n&lt;n&gt;\n&lt;n&gt;\n" - o keycode e a 2a linha.
        /// </summary>
        private static string ReadKeycode(string subKeyName)
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(KeycodesPath + "\\" + subKeyName))
                {
                    if (k == null) return null;
                    string raw = k.GetValue(null) as string;
                    if (string.IsNullOrEmpty(raw)) return null;

                    foreach (string line in raw.Split('\n'))
                    {
                        string t = line.Trim();
                        // Keycode do CR9: 5-7-7 alfanumerico separado por hifen.
                        if (t.Length == 21 && t[5] == '-' && t[13] == '-') return t;
                    }
                }
            }
            catch (Exception ex) { Log.Debug("Leitura de keycode falhou (" + subKeyName + "): " + ex.Message); }
            return null;
        }

        /// <summary>
        /// Apresenta o keycode ao motor. Falha aqui NAO e fatal: sem RCAPI o servidor
        /// segue funcionando para tudo que e alteracao, que e o grosso do uso.
        /// </summary>
        public static void Apply(Action<string> setKeycode)
        {
            if (Keycode == null || setKeycode == null) return;
            Applied = true;
            try
            {
                setKeycode(Keycode);
                Accepted = true;
                LastError = null;
                Log.Debug("Keycode aplicado (" + Source + ").");
            }
            catch (Exception ex)
            {
                Accepted = false;
                LastError = (ex.Message ?? "").Trim();
                Log.Debug("Keycode recusado (" + Source + "): " + LastError);
            }
        }

        /// <summary>Resumo para o diagnostico --info.</summary>
        public static string Describe()
        {
            if (Keycode == null)
                return "nenhum keycode encontrado (defina CRYSTAL9MCP_KEYCODE para habilitar a Report Creation API)";

            string masked = Keycode.Length > 8 ? Keycode.Substring(0, 6) + "..." + Keycode.Substring(Keycode.Length - 3) : "***";
            string status;
            if (!Applied) status = "encontrado (ainda nao apresentado ao motor nesta execucao)";
            else if (Accepted) status = "aceito pelo motor";
            else status = "RECUSADO: " + LastError;
            return masked + " [" + Source + "] " + status;
        }
    }
}
