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
    internal sealed partial class Crystal9Service
    {
        /// <summary>
        /// Manipulacao dos links (joins) do Database Expert.
        ///
        /// TableLink nao tem setter nenhum no RDC 9, entao "alterar" um link e sempre
        /// Delete + Add. Isso torna a operacao perigosa: se o Add falhar depois do Delete,
        /// o relatorio fica com um join a menos. Por isso todo caminho de escrita aqui
        /// captura o link inteiro antes de remover e o recria em caso de falha.
        ///
        /// Exige a Report Creation API (ver CrystalLicense).
        /// </summary>
        public JObject ManageLink(string filePath, string subreportName, string action, int? linkIndex,
                                  string sourceTable, string targetTable,
                                  string[] sourceFields, string[] targetFields,
                                  string joinType, bool createBackup, bool dryRun)
        {
            string full = ResolveReportPath(filePath, true);
            string act = (action ?? "list").Trim().ToLowerInvariant();

            return WithReport(filePath, subreportName, delegate (CR.Report report, EditTarget t, ComScope scope)
            {
                var db = scope.Track(report.Database);
                var links = scope.Track(db.Links);

                var result = new JObject();
                result["filePath"] = full;
                result["action"] = act;
                result["linksBefore"] = SafeInt(delegate { return links.Count; });

                switch (act)
                {
                    case "list":
                        result["links"] = BuildTableLinks(db, scope);
                        return result;

                    case "delete":
                        DoDeleteLink(report, links, linkIndex, sourceTable, targetTable, scope, result);
                        break;

                    case "add":
                        DoAddLink(report, db, links, sourceTable, targetTable,
                                  sourceFields, targetFields, joinType, scope, result);
                        break;

                    case "modify":
                        DoModifyLink(report, db, links, linkIndex, sourceTable, targetTable,
                                     sourceFields, targetFields, joinType, scope, result);
                        break;

                    default:
                        throw new CrystalException(
                            "action invalida: '" + action + "'.",
                            "Use list, add, delete ou modify.");
                }

                var linksDepois = scope.Track(report.Database.Links);
                result["linksAfter"] = SafeInt(delegate { return linksDepois.Count; });
                result["dryRun"] = dryRun;

                if (dryRun) { result["saved"] = false; return result; }

                if (createBackup) result["backupPath"] = MakeBackup(full);
                SaveReport(t.Root, t.Path);
                result["saved"] = true;
                return result;
            });
        }

        /// <summary>Snapshot de um link, suficiente para recria-lo identico.</summary>
        private sealed class LinkSnapshot
        {
            public CR.DatabaseTable Source, Target;
            public string SourceName, TargetName;
            public List<string> SourceFields = new List<string>();
            public List<string> TargetFields = new List<string>();
            public CR.CRLinkJoinType JoinType;
            public CR.CRLinkLookUpType LookupType;
            public bool PartialMatch;
            public short IndexUsed;

            public JObject ToJson()
            {
                var jo = new JObject();
                jo["sourceTable"] = SourceName;
                jo["targetTable"] = TargetName;
                jo["sourceFields"] = new JArray(SourceFields.ToArray());
                jo["targetFields"] = new JArray(TargetFields.ToArray());
                jo["joinType"] = JoinType.ToString();
                jo["lookupType"] = LookupType.ToString();
                jo["partialMatch"] = PartialMatch;
                return jo;
            }
        }

        private static LinkSnapshot Capture(CR.TableLink l, ComScope scope)
        {
            var s = new LinkSnapshot();
            s.Source = scope.Track(l.SourceTable);
            s.Target = scope.Track(l.DestinationTable);
            s.SourceName = SafeStr(delegate { return s.Source.Name; });
            s.TargetName = SafeStr(delegate { return s.Target.Name; });
            s.JoinType = Safe(delegate { return l.JoinType; }, CR.CRLinkJoinType.crJTEqual);
            s.LookupType = Safe(delegate { return l.LookupType; }, CR.CRLinkLookUpType.crLTLookupParallel);
            s.PartialMatch = SafeBool(delegate { return l.PartialMatchEnabled; });
            s.IndexUsed = Safe(delegate { return l.IndexUsed; }, (short)(-1));

            var sf = scope.Track(l.SourceFields);
            int n = SafeInt(delegate { return sf.Count; });
            for (int i = 1; i <= n; i++)
            {
                int ii = i;
                var f = Safe(delegate { return scope.Track(sf[ii]); }, (CR.DatabaseFieldDefinition)null);
                if (f != null) s.SourceFields.Add(SafeStr(delegate { return f.Name; }));
            }
            var df = scope.Track(l.DestinationFields);
            n = SafeInt(delegate { return df.Count; });
            for (int i = 1; i <= n; i++)
            {
                int ii = i;
                var f = Safe(delegate { return scope.Track(df[ii]); }, (CR.DatabaseFieldDefinition)null);
                if (f != null) s.TargetFields.Add(SafeStr(delegate { return f.Name; }));
            }
            return s;
        }

        /// <summary>Localiza o link por indice (base 1) ou pelo par origem/destino.</summary>
        private static int ResolveLinkIndex(CR.TableLinks links, int? index,
                                            string sourceTable, string targetTable, ComScope scope)
        {
            int total = SafeInt(delegate { return links.Count; });

            if (index.HasValue)
            {
                if (index.Value < 1 || index.Value > total)
                    throw new CrystalException("linkIndex " + index.Value + " fora do intervalo (1.." + total + ").");
                return index.Value;
            }

            if (string.IsNullOrWhiteSpace(sourceTable) || string.IsNullOrWhiteSpace(targetTable))
                throw new CrystalException("Informe 'linkIndex' ou o par 'sourceTable'+'targetTable'.");

            var disponiveis = new List<string>();
            for (int i = 1; i <= total; i++)
            {
                int ii = i;
                var l = Safe(delegate { return scope.Track(links[ii]); }, (CR.TableLink)null);
                if (l == null) continue;
                var st = Safe(delegate { return scope.Track(l.SourceTable); }, (CR.DatabaseTable)null);
                var dt = Safe(delegate { return scope.Track(l.DestinationTable); }, (CR.DatabaseTable)null);
                string sn = st == null ? null : SafeStr(delegate { return st.Name; });
                string dn = dt == null ? null : SafeStr(delegate { return dt.Name; });
                disponiveis.Add(i + ":" + sn + "->" + dn);
                if (string.Equals(sn, sourceTable, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(dn, targetTable, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            throw new CrystalException(
                "Link " + sourceTable + " -> " + targetTable + " nao encontrado.",
                "Links existentes: " + string.Join(", ", disponiveis.ToArray()));
        }

        private static void DoDeleteLink(CR.Report report, CR.TableLinks links, int? index,
                                         string sourceTable, string targetTable,
                                         ComScope scope, JObject result)
        {
            int ix = ResolveLinkIndex(links, index, sourceTable, targetTable, scope);
            var alvo = scope.Track(links[ix]);
            result["removed"] = Capture(alvo, scope).ToJson();

            try { links.Delete(ix); }
            catch (COMException ex) { throw LicenseAware(ex, "remover o link"); }
        }

        /// <summary>
        /// O RDC exige os campos na forma "{tabela.campo}" - passar o objeto
        /// DatabaseFieldDefinition devolve "Invalid Name" (verificado em runtime).
        /// </summary>
        private static string NormalizeFieldName(string table, string field)
        {
            string f = (field ?? string.Empty).Trim();
            if (f.StartsWith("{") && f.EndsWith("}")) return f;
            if (f.IndexOf('.') < 0 && !string.IsNullOrEmpty(table)) f = table + "." + f;
            return "{" + f + "}";
        }

        private static object BuildFieldArg(string table, string[] fields)
        {
            if (fields == null || fields.Length == 0)
                throw new CrystalException("Informe ao menos um campo de ligacao.");
            // O RDC aceita string unica; para multiplos campos, um array de strings.
            if (fields.Length == 1) return NormalizeFieldName(table, fields[0]);
            var arr = new string[fields.Length];
            for (int i = 0; i < fields.Length; i++) arr[i] = NormalizeFieldName(table, fields[i]);
            return arr;
        }

        private static CR.DatabaseTable FindTable(CR.Database db, string name, ComScope scope)
        {
            var tables = scope.Track(db.Tables);
            int n = SafeInt(delegate { return tables.Count; });
            var nomes = new List<string>();
            for (int i = 1; i <= n; i++)
            {
                int ii = i;
                var t = Safe(delegate { return scope.Track(tables[ii]); }, (CR.DatabaseTable)null);
                if (t == null) continue;
                string tn = SafeStr(delegate { return t.Name; });
                nomes.Add(tn);
                if (string.Equals(tn, name, StringComparison.OrdinalIgnoreCase)) return t;
            }
            throw new CrystalException("Tabela '" + name + "' nao existe no relatorio.",
                                       "Tabelas: " + string.Join(", ", nomes.ToArray()));
        }

        private static CR.CRLinkJoinType ParseJoin(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return CR.CRLinkJoinType.crJTEqual;
            string v = s.Trim();
            foreach (CR.CRLinkJoinType jt in Enum.GetValues(typeof(CR.CRLinkJoinType)))
            {
                if (string.Equals(jt.ToString(), v, StringComparison.OrdinalIgnoreCase)) return jt;
                // aceita apelidos amigaveis: "equal", "leftouter", "rightouter"...
                string curto = jt.ToString().Replace("crJT", "").Replace("crJR", "");
                if (string.Equals(curto, v.Replace(" ", ""), StringComparison.OrdinalIgnoreCase)) return jt;
            }
            var validos = new List<string>();
            foreach (CR.CRLinkJoinType jt in Enum.GetValues(typeof(CR.CRLinkJoinType))) validos.Add(jt.ToString());
            throw new CrystalException("joinType '" + s + "' invalido.",
                                       "Valores: " + string.Join(", ", validos.ToArray()));
        }

        private static void DoAddLink(CR.Report report, CR.Database db, CR.TableLinks links,
                                      string sourceTable, string targetTable,
                                      string[] sourceFields, string[] targetFields,
                                      string joinType, ComScope scope, JObject result)
        {
            if (string.IsNullOrWhiteSpace(sourceTable) || string.IsNullOrWhiteSpace(targetTable))
                throw new CrystalException("'sourceTable' e 'targetTable' sao obrigatorios para add.");

            var st = FindTable(db, sourceTable, scope);
            var dt = FindTable(db, targetTable, scope);
            object sf = BuildFieldArg(sourceTable, sourceFields);
            object tf = BuildFieldArg(targetTable, targetFields);
            var jt = ParseJoin(joinType);

            try
            {
                links.Add(st, dt, sf, tf, jt, CR.CRLinkLookUpType.crLTLookupParallel, false, -1);
            }
            catch (COMException ex) { throw LicenseAware(ex, "criar o link"); }

            var jo = new JObject();
            jo["sourceTable"] = sourceTable;
            jo["targetTable"] = targetTable;
            jo["sourceFields"] = new JArray(sourceFields);
            jo["targetFields"] = new JArray(targetFields);
            jo["joinType"] = jt.ToString();
            result["added"] = jo;
        }

        /// <summary>
        /// Alterar = Delete + Add, com restauracao do link original se o Add falhar.
        /// Campos e join nao informados sao herdados do link existente.
        /// </summary>
        private static void DoModifyLink(CR.Report report, CR.Database db, CR.TableLinks links,
                                         int? index, string sourceTable, string targetTable,
                                         string[] sourceFields, string[] targetFields,
                                         string joinType, ComScope scope, JObject result)
        {
            int ix = ResolveLinkIndex(links, index, sourceTable, targetTable, scope);
            var antigo = Capture(scope.Track(links[ix]), scope);
            result["before"] = antigo.ToJson();

            string[] sf = sourceFields != null && sourceFields.Length > 0
                        ? sourceFields : antigo.SourceFields.ToArray();
            string[] tf = targetFields != null && targetFields.Length > 0
                        ? targetFields : antigo.TargetFields.ToArray();
            var jt = string.IsNullOrWhiteSpace(joinType) ? antigo.JoinType : ParseJoin(joinType);

            try { links.Delete(ix); }
            catch (COMException ex) { throw LicenseAware(ex, "remover o link para altera-lo"); }

            try
            {
                links.Add(antigo.Source, antigo.Target,
                          BuildFieldArg(antigo.SourceName, sf), BuildFieldArg(antigo.TargetName, tf),
                          jt, antigo.LookupType, antigo.PartialMatch, antigo.IndexUsed);
            }
            catch (Exception ex)
            {
                // Recria o link original para nao deixar o relatorio pior do que estava.
                bool restaurado = false;
                try
                {
                    links.Add(antigo.Source, antigo.Target,
                              BuildFieldArg(antigo.SourceName, antigo.SourceFields.ToArray()),
                              BuildFieldArg(antigo.TargetName, antigo.TargetFields.ToArray()),
                              antigo.JoinType, antigo.LookupType, antigo.PartialMatch, antigo.IndexUsed);
                    restaurado = true;
                }
                catch (Exception rex) { Log.Error("Falha ao restaurar o link original: " + rex.Message); }

                throw new CrystalException(
                    "Nao foi possivel recriar o link com os novos valores: " + (ex.Message ?? "").Trim(),
                    restaurado
                        ? "O link original foi restaurado e nada foi gravado."
                        : "ATENCAO: o link original NAO pode ser restaurado nesta sessao. " +
                          "Como nada foi salvo em disco, o arquivo original segue intacto.");
            }

            var jo = new JObject();
            jo["sourceTable"] = antigo.SourceName;
            jo["targetTable"] = antigo.TargetName;
            jo["sourceFields"] = new JArray(sf);
            jo["targetFields"] = new JArray(tf);
            jo["joinType"] = jt.ToString();
            result["after"] = jo;
        }

        /// <summary>Converte COMException de licenca em orientacao acionavel.</summary>
        internal static CrystalException LicenseAware(COMException ex, string oQue)
        {
            string msg = (ex.Message ?? "").Trim();
            if (msg.IndexOf("Report Creation API", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("valid license", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return new CrystalException(
                    "Sem licenca para " + oQue + ": " + msg,
                    "Esta operacao exige a Report Creation API. Defina CRYSTAL9MCP_KEYCODE com um " +
                    "keycode que a habilite e reinicie o servidor. Keycode atual: " +
                    CrystalLicense.Describe(),
                    ex.ErrorCode, ex);
            }
            return new CrystalException(
                "Falha ao " + oQue + ": 0x" + ((uint)ex.ErrorCode).ToString("X8") + " - " + msg,
                null, ex.ErrorCode, ex);
        }
    }
}
