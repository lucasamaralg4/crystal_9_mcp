using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Newtonsoft.Json.Linq;
using Crystal9Mcp.Logging;

#if CR_USE_CRAXDDRT
using CR = CRAXDDRT;
#else
using CR = CRAXDRT;
#endif

namespace Crystal9Mcp.Crystal
{
    /// <summary>Parametros de crystal9_mcp_manage_table.</summary>
    internal sealed class TableRequest
    {
        public string FilePath, SubreportName, Action;
        /// <summary>Identifica a tabela existente (delete/modify): indice base 1 ou alias.</summary>
        public int? TableIndex;
        public string TableName;
        /// <summary>Nome fisico da tabela (add) ou nova localizacao (modify).</summary>
        public string Location, SubLocation, Alias;
        public string ConnectBufferString, DllName;
        public string ServerName, DatabaseName, UserId, Password;
        /// <summary>Tabela cuja conexao a nova herda. Omitida = a primeira do relatorio.</summary>
        public string TemplateTable;
        /// <summary>modify: aplica conexao/logon a TODAS as tabelas, mantendo a localizacao de cada uma.</summary>
        public bool AllTables;
        public bool IncludeFields, CreateBackup = true, DryRun;
    }

    internal sealed partial class Crystal9Service
    {
        /// <summary>
        /// Tabelas do Database Expert: listar, adicionar, remover e reapontar.
        ///
        /// Fronteira de licenca: DatabaseTables.Add/Delete exigem a Report Creation API;
        /// SetTableLocation, o setter de Name e SetLogOnInfo sao runtime e funcionam sem keycode.
        ///
        /// Add CONTATA o banco: o motor le a definicao de campos da tabela no momento da
        /// inclusao. Por isso a conexao e herdada de uma tabela existente (que ja funciona)
        /// e, se o nome nao existir no banco, o erro vem do driver e nada e gravado.
        /// </summary>
        public JObject ManageTable(TableRequest req)
        {
            string full = ResolveReportPath(req.FilePath, true);
            string act = NormalizeAction(req.Action, "list");

            return WithReport(req.FilePath, req.SubreportName, delegate (CR.Report report, EditTarget t, ComScope scope)
            {
                var db = scope.Track(report.Database);
                var tables = scope.Track(db.Tables);

                var result = new JObject();
                result["filePath"] = full;
                result["action"] = act;
                result["tablesBefore"] = SafeInt(delegate { return tables.Count; });

                switch (act)
                {
                    case "list":
                        result["tables"] = BuildTableList(db, scope, req.IncludeFields);
                        return result;

                    case "add":
                        DoAddTable(db, tables, req, scope, result);
                        break;

                    case "delete":
                        DoDeleteTable(db, tables, req, scope, result);
                        break;

                    case "modify":
                        DoModifyTable(db, tables, req, scope, result);
                        break;

                    default:
                        throw AcaoInvalida(req.Action, "list, add, delete ou modify");
                }

                var depois = scope.Track(scope.Track(report.Database).Tables);
                result["tablesAfter"] = SafeInt(delegate { return depois.Count; });
                return FinishWrite(t, req.CreateBackup, req.DryRun, result);
            });
        }

        // ------------------------------------------------------------ leitura

        private static JObject DescribeTable(CR.DatabaseTable t, int index, ComScope scope, bool includeFields)
        {
            var tj = new JObject();
            tj["index"] = index;
            tj["name"] = SafeStr(delegate { return t.Name; });
            tj["location"] = SafeStr(delegate { return t.Location; });
            tj["subLocation"] = SafeStr(delegate { return t.SubLocation; });
            tj["dllName"] = SafeStr(delegate { return t.DllName; });
            tj["databaseType"] = Safe(delegate { return t.DatabaseType.ToString(); }, (string)null);
            tj["logOnServerName"] = SafeStr(delegate { return t.LogOnServerName; });
            tj["logOnDatabaseName"] = SafeStr(delegate { return t.LogOnDatabaseName; });
            tj["logOnUserID"] = SafeStr(delegate { return t.LogOnUserID; });
            tj["connectBufferString"] = SafeStr(delegate { return t.ConnectBufferString; });

            if (includeFields)
            {
                var flds = Safe(delegate { return scope.Track(t.Fields); }, (CR.DatabaseFieldDefinitions)null);
                if (flds != null)
                {
                    var fa = new JArray();
                    int fn = SafeInt(delegate { return flds.Count; });
                    for (int k = 1; k <= fn; k++)
                    {
                        int kk = k;
                        var fd = Safe(delegate { return scope.Track(flds[kk]); }, (CR.DatabaseFieldDefinition)null);
                        if (fd == null) continue;
                        var fj = new JObject();
                        fj["name"] = SafeStr(delegate { return fd.DatabaseFieldName; });
                        fj["valueType"] = Safe(delegate { return fd.ValueType.ToString(); }, (string)null);
                        fj["lengthBytes"] = Safe(delegate { return (int)fd.NumberOfBytes; }, 0);
                        fa.Add(fj);
                    }
                    tj["fields"] = fa;
                }
            }
            return tj;
        }

        private static JArray BuildTableList(CR.Database db, ComScope scope, bool includeFields)
        {
            var arr = new JArray();
            var tables = Safe(delegate { return scope.Track(db.Tables); }, (CR.DatabaseTables)null);
            if (tables == null) return arr;

            var usoLinks = LinksPerTable(db, scope);
            int n = SafeInt(delegate { return tables.Count; });
            for (int i = 1; i <= n; i++)
            {
                int ii = i;
                var t = Safe(delegate { return scope.Track(tables[ii]); }, (CR.DatabaseTable)null);
                if (t == null) continue;
                var tj = DescribeTable(t, i, scope, includeFields);
                if (!includeFields)
                {
                    var flds = Safe(delegate { return scope.Track(t.Fields); }, (CR.DatabaseFieldDefinitions)null);
                    tj["fieldCount"] = flds == null ? 0 : SafeInt(delegate { return flds.Count; });
                }
                List<string> ls;
                string nome = (string)tj["name"] ?? "";
                tj["links"] = new JArray(usoLinks.TryGetValue(nome, out ls) ? ls.ToArray() : new string[0]);
                arr.Add(tj);
            }
            return arr;
        }

        /// <summary>Para cada alias de tabela, os links em que ela participa ("origem->destino").</summary>
        private static Dictionary<string, List<string>> LinksPerTable(CR.Database db, ComScope scope)
        {
            var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var links = Safe(delegate { return scope.Track(db.Links); }, (CR.TableLinks)null);
            if (links == null) return map;

            int n = SafeInt(delegate { return links.Count; });
            for (int i = 1; i <= n; i++)
            {
                int ii = i;
                var l = Safe(delegate { return scope.Track(links[ii]); }, (CR.TableLink)null);
                if (l == null) continue;
                var st = Safe(delegate { return scope.Track(l.SourceTable); }, (CR.DatabaseTable)null);
                var dt = Safe(delegate { return scope.Track(l.DestinationTable); }, (CR.DatabaseTable)null);
                string sn = st == null ? null : SafeStr(delegate { return st.Name; });
                string dn = dt == null ? null : SafeStr(delegate { return dt.Name; });
                string rotulo = i + ":" + sn + "->" + dn;
                foreach (string nome in new[] { sn, dn })
                {
                    if (string.IsNullOrEmpty(nome)) continue;
                    List<string> ls;
                    if (!map.TryGetValue(nome, out ls)) map[nome] = ls = new List<string>();
                    if (!ls.Contains(rotulo)) ls.Add(rotulo);
                }
            }
            return map;
        }

        /// <summary>Localiza a tabela por indice (base 1) ou alias; devolve o indice.</summary>
        private static int ResolveTableIndex(CR.DatabaseTables tables, int? index, string name, ComScope scope)
        {
            int total = SafeInt(delegate { return tables.Count; });
            if (index.HasValue)
            {
                if (index.Value < 1 || index.Value > total)
                    throw new CrystalException("tableIndex " + index.Value + " fora do intervalo (1.." + total + ").");
                return index.Value;
            }
            if (string.IsNullOrWhiteSpace(name))
                throw new CrystalException("Informe 'tableIndex' ou 'tableName'.");

            string alvo = name.Trim();
            var nomes = new List<string>();
            for (int i = 1; i <= total; i++)
            {
                int ii = i;
                var t = Safe(delegate { return scope.Track(tables[ii]); }, (CR.DatabaseTable)null);
                if (t == null) continue;
                string tn = SafeStr(delegate { return t.Name; });
                nomes.Add(i + ":" + tn);
                if (string.Equals(tn, alvo, StringComparison.OrdinalIgnoreCase)) return i;
            }
            throw new CrystalException("Tabela '" + name + "' nao existe no relatorio.",
                                       "Tabelas (indice:alias): " + string.Join(", ", nomes.ToArray()));
        }

        // ------------------------------------------------------------ escrita

        private static object Opt(string s)
        {
            return string.IsNullOrEmpty(s) ? Type.Missing : (object)s;
        }

        private static void DoAddTable(CR.Database db, CR.DatabaseTables tables, TableRequest req,
                                       ComScope scope, JObject result)
        {
            if (string.IsNullOrWhiteSpace(req.Location))
                throw new CrystalException("'location' (nome fisico da tabela) e obrigatorio para add.");
            string location = req.Location.Trim();

            // Conexao herdada: a nova tabela nasce no mesmo DSN/driver de uma que ja funciona.
            int total = SafeInt(delegate { return tables.Count; });
            CR.DatabaseTable modelo = null;
            if (!string.IsNullOrWhiteSpace(req.TemplateTable))
                modelo = scope.Track(tables[ResolveTableIndex(tables, null, req.TemplateTable, scope)]);
            else if (total > 0)
                modelo = scope.Track(tables[1]);

            string dll = req.DllName ?? (modelo == null ? null : SafeStr(delegate { return modelo.DllName; }));
            string server = req.ServerName ?? (modelo == null ? null : SafeStr(delegate { return modelo.LogOnServerName; }));
            string database = req.DatabaseName ?? (modelo == null ? null : SafeStr(delegate { return modelo.LogOnDatabaseName; }));
            string user = req.UserId ?? (modelo == null ? null : SafeStr(delegate { return modelo.LogOnUserID; }));
            string conn = req.ConnectBufferString ?? (modelo == null ? null : SafeStr(delegate { return modelo.ConnectBufferString; }));
            // Nas tabelas SQL do RDC, SubLocation repete o nome fisico.
            string sub = req.SubLocation ?? location;

            if (string.IsNullOrEmpty(dll))
                throw new CrystalException("Nao foi possivel determinar o driver (dllName).",
                    "Informe 'dllName' (ex.: crdb_odbc.dll) ou 'templateTable'.");

            result["connection"] = new JObject
            {
                ["inheritedFrom"] = modelo == null ? null : SafeStr(delegate { return modelo.Name; }),
                ["dllName"] = dll,
                ["serverName"] = server,
                ["databaseName"] = database,
                ["userId"] = user,
                ["connectBufferString"] = conn
            };

            var antes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i <= total; i++)
            {
                int ii = i;
                var t = Safe(delegate { return scope.Track(tables[ii]); }, (CR.DatabaseTable)null);
                if (t != null) antes.Add(SafeStr(delegate { return t.Name; }) ?? "");
            }

            try
            {
                tables.Add(location, Opt(sub), Opt(conn), Type.Missing, Opt(dll), Opt(server),
                           Type.Missing, Opt(database), Opt(user), Opt(req.Password));
            }
            catch (COMException ex) { throw LicenseAware(ex, "adicionar a tabela '" + location + "'"); }
            catch (ArgumentException ex)
            {
                throw new CrystalException("O motor recusou a tabela '" + location + "': " + ex.Message,
                    "Confira o nome fisico e a conexao herdada (veja 'connection' com action=list).", 0, ex);
            }

            // Add nao devolve a tabela: a nova e a ultima da colecao.
            int novoTotal = SafeInt(delegate { return tables.Count; });
            if (novoTotal <= total)
                throw new CrystalException("DatabaseTables.Add nao incluiu a tabela '" + location + "'.",
                    "O motor nao reportou erro; nada foi gravado.");
            var nova = scope.Track(tables[novoTotal]);

            // Add ignora pConnectInfo com driver ODBC: monta "DSN=<server>;;UseDSNProperties=0"
            // a partir do serverName, mesmo quando a tabela modelo usa FILEDSN (medido em
            // runtime). Forcamos a connect string herdada para a nova apontar para o mesmo lugar.
            string connNova = SafeStr(delegate { return nova.ConnectBufferString; });
            if (!string.IsNullOrEmpty(conn) && !string.Equals(connNova, conn, StringComparison.OrdinalIgnoreCase))
            {
                string c = conn;
                try
                {
                    nova.SetTableLocation(SafeStr(delegate { return nova.Location; }) ?? location,
                                          SafeStr(delegate { return nova.SubLocation; }) ?? sub, c);
                    SafeDo(delegate { nova.ConnectBufferString = c; });
                    // Relata o que o motor DE FATO gravou, nao o que pedimos.
                    string lido = SafeStr(delegate { return nova.ConnectBufferString; });
                    result["connectBufferFixed"] = new JObject
                    {
                        ["engineSet"] = connNova,
                        ["requested"] = c,
                        ["final"] = lido
                    };
                    if (!string.Equals(lido, c, StringComparison.OrdinalIgnoreCase))
                        result["warning"] = "O motor normalizou a connect string para '" + lido +
                                            "' (herdada: '" + c + "').";
                }
                catch (COMException ex)
                {
                    result["warning"] = "O motor gravou a connect string '" + connNova + "' em vez da herdada '" +
                                        c + "' e recusou a correcao: " + ex.Message;
                }
            }

            string aliasPedido = string.IsNullOrWhiteSpace(req.Alias) ? null : req.Alias.Trim();
            if (aliasPedido != null)
            {
                if (antes.Contains(aliasPedido))
                    throw new CrystalException("Ja existe uma tabela com o alias '" + aliasPedido + "'.",
                        "Escolha outro alias; nada foi gravado.");
                try { nova.Name = aliasPedido; }
                catch (COMException ex) { throw LicenseAware(ex, "definir o alias '" + aliasPedido + "'"); }
            }

            var jo = DescribeTable(nova, novoTotal, scope, req.IncludeFields);
            if (!req.IncludeFields)
            {
                var flds = Safe(delegate { return scope.Track(nova.Fields); }, (CR.DatabaseFieldDefinitions)null);
                int fc = flds == null ? 0 : SafeInt(delegate { return flds.Count; });
                jo["fieldCount"] = fc;
                if (fc == 0)
                    result["warning"] = "A tabela entrou sem nenhum campo - o motor pode nao ter achado '" +
                                        location + "' no banco. Confira o nome antes de usar.";
            }
            result["added"] = jo;

            // O Crystal renomeia sozinho quando o alias colide (con_obras -> con_obras_1).
            string final = (string)jo["name"];
            if (aliasPedido == null && antes.Contains(location))
                result["note"] = "Ja havia uma tabela '" + location + "'; o motor atribuiu o alias '" + final + "'.";
            result["hint"] = "Tabela nova nao tem join. Ligue-a com crystal9_mcp_manage_link (action=add), " +
                             "senao o Crystal faz produto cartesiano.";
        }

        private static void DoDeleteTable(CR.Database db, CR.DatabaseTables tables, TableRequest req,
                                          ComScope scope, JObject result)
        {
            int ix = ResolveTableIndex(tables, req.TableIndex, req.TableName, scope);
            var alvo = scope.Track(tables[ix]);
            var desc = DescribeTable(alvo, ix, scope, false);
            string nome = (string)desc["name"] ?? "";

            List<string> ls;
            var links = LinksPerTable(db, scope);
            if (links.TryGetValue(nome, out ls)) desc["links"] = new JArray(ls.ToArray());
            result["removed"] = desc;

            try { tables.Delete(ix); }
            catch (COMException ex) { throw LicenseAware(ex, "remover a tabela '" + nome + "'"); }
            catch (ArgumentException ex)
            {
                throw new CrystalException("O motor recusou remover '" + nome + "': " + ex.Message,
                    "Campos dessa tabela em uso no layout, em formulas ou na selecao impedem a remocao.", 0, ex);
            }

            if (ls != null && ls.Count > 0)
                result["note"] = "Os links da tabela removida (" + string.Join(", ", ls.ToArray()) +
                                 ") saem junto. Confira com crystal9_mcp_manage_link action=list.";
        }

        /// <summary>
        /// Reaponta tabelas. Nada aqui exige a Report Creation API: SetTableLocation,
        /// o setter de Name, DllName e SetLogOnInfo sao runtime.
        /// </summary>
        private static void DoModifyTable(CR.Database db, CR.DatabaseTables tables, TableRequest req,
                                          ComScope scope, JObject result)
        {
            bool mudaLocal = req.Location != null || req.SubLocation != null;
            bool mudaConn = req.ConnectBufferString != null;
            bool mudaDll = !string.IsNullOrEmpty(req.DllName);
            bool mudaLogon = req.ServerName != null || req.DatabaseName != null ||
                             req.UserId != null || req.Password != null;
            bool mudaAlias = !string.IsNullOrWhiteSpace(req.Alias);

            if (!mudaLocal && !mudaConn && !mudaDll && !mudaLogon && !mudaAlias)
                throw new CrystalException("Nenhuma propriedade informada para modify.",
                    "Use location, subLocation, connectBufferString, dllName, alias ou " +
                    "serverName/databaseName/userId/password.");

            var alvos = new List<int>();
            if (req.AllTables)
            {
                if (mudaLocal || mudaAlias)
                    throw new CrystalException("allTables nao combina com location/subLocation/alias.",
                        "Com allTables so a conexao (connectBufferString, dllName, logon) e aplicada; " +
                        "cada tabela mantem a propria localizacao.");
                int n = SafeInt(delegate { return tables.Count; });
                for (int i = 1; i <= n; i++) alvos.Add(i);
            }
            else
            {
                alvos.Add(ResolveTableIndex(tables, req.TableIndex, req.TableName, scope));
            }

            var antes = new JArray();
            var depois = new JArray();
            var aplicados = new JArray();

            foreach (int ix in alvos)
            {
                int ii = ix;
                var t = scope.Track(tables[ii]);
                antes.Add(DescribeTable(t, ix, scope, false));

                if (mudaAlias)
                {
                    string a = req.Alias.Trim();
                    try { t.Name = a; }
                    catch (COMException ex) { throw LicenseAware(ex, "renomear o alias para '" + a + "'"); }
                    if (ix == alvos[0]) aplicados.Add("alias");
                }

                if (mudaDll)
                {
                    string d = req.DllName;
                    try { t.DllName = d; }
                    catch (COMException ex) { throw LicenseAware(ex, "trocar o driver para '" + d + "'"); }
                    if (ix == alvos[0]) aplicados.Add("dllName");
                }

                if (mudaLocal || mudaConn)
                {
                    // SetTableLocation exige os tres argumentos: os omitidos mantem o valor atual.
                    string loc = req.Location ?? SafeStr(delegate { return t.Location; }) ?? "";
                    string sub = req.SubLocation ??
                                 (req.Location != null ? req.Location : SafeStr(delegate { return t.SubLocation; })) ?? "";
                    string conn = req.ConnectBufferString ?? SafeStr(delegate { return t.ConnectBufferString; }) ?? "";
                    try { t.SetTableLocation(loc, sub, conn); }
                    catch (COMException ex) { throw LicenseAware(ex, "reapontar a tabela para '" + loc + "'"); }
                    catch (ArgumentException ex)
                    {
                        throw new CrystalException("O motor recusou a nova localizacao '" + loc + "': " + ex.Message,
                            "Nada foi gravado.", 0, ex);
                    }
                    if (ix == alvos[0])
                    {
                        if (mudaLocal) aplicados.Add("location");
                        if (mudaConn) aplicados.Add("connectBufferString");
                    }
                }

                if (mudaLogon)
                {
                    string srv = req.ServerName ?? SafeStr(delegate { return t.LogOnServerName; }) ?? "";
                    string bd = req.DatabaseName ?? SafeStr(delegate { return t.LogOnDatabaseName; }) ?? "";
                    string us = req.UserId ?? SafeStr(delegate { return t.LogOnUserID; }) ?? "";
                    string pw = req.Password ?? "";
                    try { t.SetLogOnInfo(srv, bd, us, pw); }
                    catch (COMException ex) { throw LicenseAware(ex, "aplicar o logon"); }
                    if (ix == alvos[0]) aplicados.Add("logon");
                }

                depois.Add(DescribeTable(t, ix, scope, false));
            }

            result["applied"] = aplicados;
            result["before"] = antes;
            result["after"] = depois;
            if (req.Password != null)
                result["note"] = "O RDC nao grava senha no .rpt; ela vale so para esta sessao. " +
                                 "Em runtime a aplicacao precisa informar o logon.";
        }
    }
}
