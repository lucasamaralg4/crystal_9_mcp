using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using Newtonsoft.Json.Linq;
using Crystal9Mcp.Logging;

// A superficie de API das duas TypeLibs do RDC 9 e identica (verificado por diff do
// TlbImp), entao um alias resolve qual delas compila. Ver <CrystalLib> no .csproj.
#if CR_USE_CRAXDDRT
using CR = CRAXDDRT;
#else
using CR = CRAXDRT;
#endif

namespace Crystal9Mcp.Crystal
{
    /// <summary>
    /// Unico ponto do projeto que toca COM. Toda chamada ao RDC 9 passa por aqui,
    /// dentro de um <see cref="ComScope"/> que garante liberacao determinista.
    ///
    /// Regras que o RDC 9 impoe e que esta classe respeita:
    ///  - Apartment STA obrigatorio (garantido por [STAThread] no Program).
    ///  - Nenhuma UI: DisplayProgressDialog/EnableParameterPrompting desligados, senao
    ///    o servidor trava esperando um dialogo que ninguem vai fechar.
    ///  - Cada navegacao de propriedade gera um RCW novo -> tudo passa por scope.Track.
    /// </summary>
    internal sealed partial class Crystal9Service
    {
        // ---------------------------------------------------------------- helpers

        /// <summary>Le uma propriedade COM tolerando membros nao implementados no .rpt.</summary>
        private static T Safe<T>(Func<T> getter, T fallback)
        {
            try { return getter(); }
            catch (COMException) { return fallback; }
            catch (InvalidCastException) { return fallback; }
            catch (MissingMemberException) { return fallback; }
            catch (NotImplementedException) { return fallback; }
            catch (NullReferenceException) { return fallback; }
        }

        /// <summary>
        /// Cronometra uma etapa do inspect em stderr (CRYSTAL9MCP_VERBOSE=1). Chamadas COM
        /// do RDC 9 tem custo muito desigual, entao saber qual etapa domina e essencial
        /// para diagnosticar lentidao em campo.
        /// </summary>
        private static JToken Timed(string phase, Func<JToken> body)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try { return body(); }
            finally { Log.Debug("inspect/" + phase + ": " + sw.ElapsedMilliseconds + " ms"); }
        }

        private static string SafeStr(Func<string> getter) { return Safe(getter, (string)null); }
        private static int SafeInt(Func<int> getter) { return Safe(getter, 0); }
        private static bool SafeBool(Func<bool> getter) { return Safe(getter, false); }

        /// <summary>Executa uma acao COM ignorando falha de membro nao suportado.</summary>
        private static void SafeDo(Action action)
        {
            try { action(); }
            catch (COMException) { }
            catch (InvalidCastException) { }
            catch (MissingMemberException) { }
            catch (NotImplementedException) { }
        }

        /// <summary>Normaliza e valida o caminho do .rpt.</summary>
        internal static string ResolveReportPath(string filePath, bool mustExist)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new CrystalException("Parametro 'filePath' e obrigatorio.");

            string full;
            try { full = Path.GetFullPath(filePath); }
            catch (Exception ex) { throw new CrystalException("Caminho invalido: " + filePath, null, 0, ex); }

            if (mustExist && !File.Exists(full))
                throw new CrystalException("Arquivo .rpt nao encontrado: " + full,
                    "Informe caminho absoluto. Caminhos UNC exigem que o processo tenha acesso a rede.");

            return full;
        }

        /// <summary>
        /// Alvo de uma operacao: onde editar e quem sabe gravar.
        ///
        /// Um subrelatorio aberto por OpenSubreport e um Report completo e aceita toda a
        /// edicao, mas o SaveAs dele responde "Not supported" - quem persiste e sempre o
        /// relatorio raiz. Por isso os dois ponteiros andam juntos.
        /// </summary>
        private sealed class EditTarget
        {
            /// <summary>Relatorio onde a edicao acontece (o subrelatorio, quando houver).</summary>
            public CR.Report Report;
            /// <summary>Relatorio raiz - o unico que grava em disco.</summary>
            public CR.Report Root;
            public string Path;
            public string SubreportName;

            public bool IsSubreport { get { return !string.IsNullOrEmpty(SubreportName); } }
        }

        /// <summary>
        /// Abre o relatorio (ou um subrelatorio dele), executa o corpo e libera tudo.
        ///
        /// Usa crOpenReportByTempCopy: o RDC trabalha sobre uma copia temporaria, o que
        /// deixa o .rpt original livre de lock durante a operacao. SaveAs de volta para o
        /// caminho original continua funcionando (e o padrao recomendado para edicao).
        /// </summary>
        private static T WithReport<T>(string filePath, string subreportName,
                                       Func<CR.Report, EditTarget, ComScope, T> body)
        {
            string full = ResolveReportPath(filePath, true);

            using (var scope = new ComScope())
            {
                try
                {
                    var app = scope.Track(new CR.ApplicationClass());
                    SafeDo(delegate { app.SetMorePrintEngineErrorMessages(true); });

                    // Apresenta o keycode ANTES de abrir: e o portao da Report Creation API.
                    CrystalLicense.Apply(delegate (string code) { app.SetLicenseKeycode(code); });

                    Log.Debug("OpenReport (crOpenReportByTempCopy): " + full);
                    CR.Report root = scope.Track(
                        app.OpenReport(full, CR.CROpenReportMethod.crOpenReportByTempCopy));

                    // Headless: nada pode abrir janela ou esperar input.
                    SafeDo(delegate { root.DisplayProgressDialog = false; });
                    SafeDo(delegate { root.EnableParameterPrompting = false; });
                    SafeDo(delegate { root.MorePrintEngineErrorMessages = true; });

                    var target = new EditTarget { Report = root, Root = root, Path = full };

                    if (!string.IsNullOrWhiteSpace(subreportName))
                    {
                        target.SubreportName = subreportName.Trim();
                        target.Report = OpenSubreport(root, scope, target.SubreportName);
                        SafeDo(delegate { target.Report.EnableParameterPrompting = false; });
                        Log.Debug("Operando dentro do subrelatorio '" + target.SubreportName + "'");
                    }

                    T result = body(target.Report, target, scope);
                    Log.Debug("Operacao concluida; ponteiros COM rastreados: " + scope.TrackedCount);
                    return result;
                }
                catch (COMException ex)
                {
                    Log.Exception("COM", ex);
                    throw CrystalException.FromCom(ex, "Falha ao operar o relatorio '" + full + "'");
                }
            }
        }

        /// <summary>Abre o subrelatorio pelo nome, com erro util quando nao existe.</summary>
        private static CR.Report OpenSubreport(CR.Report root, ComScope scope, string nome)
        {
            var direto = Safe(delegate { return scope.Track(root.OpenSubreport(nome)); }, (CR.Report)null);
            if (direto != null) return direto;

            var disponiveis = ListSubreportNames(root, scope);
            throw new CrystalException(
                "Subrelatorio '" + nome + "' nao encontrado.",
                disponiveis.Count > 0
                    ? "Subrelatorios do arquivo: " + string.Join(", ", disponiveis.ToArray())
                    : "Este relatorio nao possui subrelatorios.");
        }

        /// <summary>Varre as secoes atras dos SubreportObject e devolve seus nomes.</summary>
        private static List<string> ListSubreportNames(CR.Report root, ComScope scope)
        {
            var nomes = new List<string>();
            var sections = Safe(delegate { return scope.Track(root.Sections); }, (CR.Sections)null);
            if (sections == null) return nomes;

            int n = SafeInt(delegate { return sections.Count; });
            for (int i = 1; i <= n; i++)
            {
                int ii = i;
                var s = Safe(delegate { return scope.Track(sections[ii]); }, (CR.Section)null);
                if (s == null) continue;
                var objs = Safe(delegate { return scope.Track(s.ReportObjects); }, (CR.ReportObjects)null);
                if (objs == null) continue;
                int on = SafeInt(delegate { return objs.Count; });
                for (int k = 1; k <= on; k++)
                {
                    int kk = k;
                    var sub = Safe(delegate { return objs[kk]; }, (object)null) as CR.SubreportObject;
                    if (sub == null) continue;
                    string nome = SafeStr(delegate { return sub.SubreportName; });
                    if (!string.IsNullOrEmpty(nome) && !nomes.Contains(nome)) nomes.Add(nome);
                }
            }
            return nomes;
        }

        // ---------------------------------------------------- descricao de objetos

        private static JObject Geometry(int left, int top, int width, int height)
        {
            return new JObject
            {
                ["twips"] = new JObject { ["left"] = left, ["top"] = top, ["width"] = width, ["height"] = height },
                ["mm"] = new JObject
                {
                    ["left"] = Units.ToMm(left),
                    ["top"] = Units.ToMm(top),
                    ["width"] = Units.ToMm(width),
                    ["height"] = Units.ToMm(height)
                }
            };
        }

        /// <summary>Extrai o nome legivel de um FieldDefinition qualquer (banco, formula, parametro...).</summary>
        private static string DescribeField(object field, ComScope scope)
        {
            if (field == null) return null;
            scope.Track(field);

            var dbf = field as CR.DatabaseFieldDefinition;
            if (dbf != null)
            {
                string alias = SafeStr(delegate { return dbf.TableAliasName; });
                string name = SafeStr(delegate { return dbf.DatabaseFieldName; });
                if (string.IsNullOrEmpty(name)) name = SafeStr(delegate { return dbf.Name; });
                return string.IsNullOrEmpty(alias) ? name : alias + "." + name;
            }

            var ffd = field as CR.FormulaFieldDefinition;
            if (ffd != null) return "@" + SafeStr(delegate { return ffd.FormulaFieldName; });

            var pfd = field as CR.ParameterFieldDefinition;
            if (pfd != null) return "?" + SafeStr(delegate { return pfd.ParameterFieldName; });

            var gen = field as CR.IFieldDefinition;
            if (gen != null) return SafeStr(delegate { return gen.Name; });

            return null;
        }

        /// <summary>Serializa a fonte (stdole.IFontDisp) de um objeto de texto/campo.</summary>
        private static JObject DescribeFont(object fontDisp, ComScope scope)
        {
            var f = fontDisp as stdole.IFontDisp;
            if (f == null) return null;
            scope.Track(fontDisp);

            return new JObject
            {
                ["name"] = SafeStr(delegate { return f.Name; }),
                ["size"] = Safe(delegate { return (double)f.Size; }, 0d),
                ["bold"] = SafeBool(delegate { return f.Bold; }),
                ["italic"] = SafeBool(delegate { return f.Italic; }),
                ["underline"] = SafeBool(delegate { return f.Underline; }),
                ["strikethrough"] = SafeBool(delegate { return f.Strikethrough; })
            };
        }

        /// <summary>
        /// ConditionFormula no RDC 9 e uma propriedade INDEXADA: existe uma formula por
        /// tipo de condicao (suprimir, crescer, tooltip, hyperlink...). Devolve so as
        /// preenchidas, ou null se nao houver nenhuma.
        /// </summary>
        private static JObject DescribeConditionFormulas(CR.IReportObject ro)
        {
            JObject result = null;
            foreach (CR.CRObjectFormatConditionFormulaType ct in
                     Enum.GetValues(typeof(CR.CRObjectFormatConditionFormulaType)))
            {
                CR.CRObjectFormatConditionFormulaType c = ct;
                string text = SafeStr(delegate { return ro.ConditionFormula[c]; });
                if (string.IsNullOrEmpty(text)) continue;
                if (result == null) result = new JObject();
                result[c.ToString()] = text;
            }
            return result;
        }

        /// <summary>
        /// Converte um ReportObject em JSON.
        ///
        /// Atencao ao modelo do RDC: LineObject e BoxObject NAO implementam IReportObject e
        /// nao possuem Width/Height - a geometria deles e Left/Top/Right/Bottom. Por isso
        /// sao tratados antes do caso geral, com largura/altura derivadas.
        /// </summary>
        private static JObject DescribeReportObject(object obj, int index, ComScope scope)
        {
            scope.Track(obj);
            var jo = new JObject();
            jo["index"] = index;

            // --- LineObject: geometria por extremos
            var line = obj as CR.LineObject;
            if (line != null)
            {
                int l = SafeInt(delegate { return line.Left; }), t = SafeInt(delegate { return line.Top; });
                int r = SafeInt(delegate { return line.Right; }), b = SafeInt(delegate { return line.Bottom; });
                jo["name"] = SafeStr(delegate { return line.Name; });
                jo["kind"] = "crLineObject";
                var g = Geometry(l, t, r - l, b - t);
                ((JObject)g["twips"])["right"] = r;
                ((JObject)g["twips"])["bottom"] = b;
                jo["geometry"] = g;
                jo["lineThicknessTwips"] = SafeInt(delegate { return line.LineThickness; });
                jo["lineStyle"] = Safe(delegate { return line.LineStyle.ToString(); }, (string)null);
                jo["extendToBottomOfSection"] = SafeBool(delegate { return line.ExtendToBottomOfSection; });
                // Linha que atravessa secoes: Bottom e relativo a esta secao final.
                var fim = Safe(delegate { return scope.Track(line.EndSection); }, (CR.Section)null);
                if (fim != null) jo["endSection"] = SafeStr(delegate { return fim.Name; });
                jo["suppress"] = SafeBool(delegate { return line.Suppress; });
                return jo;
            }

            // --- BoxObject: idem
            var box = obj as CR.BoxObject;
            if (box != null)
            {
                int l = SafeInt(delegate { return box.Left; }), t = SafeInt(delegate { return box.Top; });
                int r = SafeInt(delegate { return box.Right; }), b = SafeInt(delegate { return box.Bottom; });
                jo["name"] = SafeStr(delegate { return box.Name; });
                jo["kind"] = "crBoxObject";
                var g = Geometry(l, t, r - l, b - t);
                ((JObject)g["twips"])["right"] = r;
                ((JObject)g["twips"])["bottom"] = b;
                jo["geometry"] = g;
                jo["lineThicknessTwips"] = SafeInt(delegate { return box.LineThickness; });
                jo["lineStyle"] = Safe(delegate { return box.LineStyle.ToString(); }, (string)null);
                jo["suppress"] = SafeBool(delegate { return box.Suppress; });
                return jo;
            }

            // --- Caso geral (Field, Text, Subreport, Ole, Graph, CrossTab, Blob, Map, OlapGrid)
            var ro = obj as CR.IReportObject;
            if (ro != null)
            {
                jo["name"] = SafeStr(delegate { return ro.Name; });
                jo["kind"] = Safe(delegate { return ro.Kind.ToString(); }, "desconhecido");
                jo["geometry"] = Geometry(
                    SafeInt(delegate { return ro.Left; }), SafeInt(delegate { return ro.Top; }),
                    SafeInt(delegate { return ro.Width; }), SafeInt(delegate { return ro.Height; }));
                jo["suppress"] = SafeBool(delegate { return ro.Suppress; });
                JObject conds = DescribeConditionFormulas(ro);
                if (conds != null) jo["conditionFormulas"] = conds;
            }
            else
            {
                jo["kind"] = "desconhecido";
            }

            // --- Especializacoes
            var txt = obj as CR.TextObject;
            if (txt != null)
            {
                jo["kind"] = "crTextObject";
                jo["text"] = SafeStr(delegate { return txt.Text; });
                jo["font"] = DescribeFont(Safe(delegate { return (object)txt.Font; }, (object)null), scope);
                jo["canGrow"] = SafeBool(delegate { return txt.CanGrow; });
                jo["horAlignment"] = Safe(delegate { return txt.HorAlignment.ToString(); }, (string)null);

                // Campos embutidos dentro do texto (ex.: "Total: {@Valor}")
                var els = Safe(delegate { return scope.Track(txt.FieldElements); }, (CR.FieldElements)null);
                if (els != null)
                {
                    int n = SafeInt(delegate { return els.Count; });
                    var arr = new JArray();
                    for (int k = 1; k <= n; k++)
                    {
                        int kk = k;
                        var el = Safe(delegate { return scope.Track(els[kk]); }, (CR.FieldElement)null);
                        if (el == null) continue;
                        string fn = DescribeField(Safe(delegate { return (object)el.FieldDefinition; }, (object)null), scope);
                        if (fn != null) arr.Add(fn);
                    }
                    if (arr.Count > 0) jo["embeddedFields"] = arr;
                }
                return jo;
            }

            var fld = obj as CR.FieldObject;
            if (fld != null)
            {
                jo["kind"] = "crFieldObject";
                jo["field"] = DescribeField(Safe(delegate { return fld.Field; }, (object)null), scope);
                jo["font"] = DescribeFont(Safe(delegate { return (object)fld.Font; }, (object)null), scope);
                jo["canGrow"] = SafeBool(delegate { return fld.CanGrow; });
                jo["horAlignment"] = Safe(delegate { return fld.HorAlignment.ToString(); }, (string)null);
                jo["decimalPlaces"] = Safe(delegate { return (int)fld.DecimalPlaces; }, 0);
                return jo;
            }

            var sub = obj as CR.SubreportObject;
            if (sub != null)
            {
                jo["kind"] = "crSubreportObject";
                jo["subreportName"] = SafeStr(delegate { return sub.SubreportName; });
                return jo;
            }

            return jo;
        }

        // ------------------------------------------------- crystal9_mcp_inspect_report

        /// <summary>
        /// Radiografia completa do .rpt em JSON, sem gravar nada.
        ///
        /// Aviso operacional: a etapa 'database' e a unica que pode CONTATAR a fonte de
        /// dados (SQLQueryString faz o motor resolver a query). Com DSN indisponivel ou
        /// lento, ela fica bloqueada no driver ODBC - ja foi observado stall de minutos.
        /// Chamadas COM em STA nao sao canceláveis, entao a valvula de escape e
        /// includeDatabase=false, que inspeciona layout e formulas sem tocar no banco.
        /// </summary>
        public JObject InspectReport(string filePath, string subreportName, bool includeFields, bool includeDatabase)
        {
            string full = ResolveReportPath(filePath, true);
            return WithReport(filePath, subreportName, delegate (CR.Report report, EditTarget t, ComScope scope)
            {
                var root = new JObject();
                root["filePath"] = full;
                root["crystalLib"] = CrystalLibName;

                if (t.IsSubreport)
                {
                    root["subreport"] = t.SubreportName;
                }
                else
                {
                    // Os subrelatorios sao editaveis com as mesmas tools: basta repetir a
                    // chamada passando 'subreportName'. Listar aqui poupa uma varredura.
                    var subs = ListSubreportNames(report, scope);
                    if (subs.Count > 0) root["subreports"] = new JArray(subs.ToArray());
                }

                root["reportInfo"] = Timed("reportInfo", delegate { return (JToken)BuildReportInfo(report); });
                root["formulas"] = Timed("formulas", delegate { return (JToken)BuildFormulas(report, scope); });
                root["sqlExpressions"] = Timed("sqlExpressions", delegate { return (JToken)BuildSqlExpressions(report, scope); });
                root["parameters"] = Timed("parameters", delegate { return (JToken)BuildParameters(report, scope); });
                root["database"] = includeDatabase
                    ? Timed("database", delegate { return (JToken)BuildDatabase(report, scope, includeFields); })
                    : (JToken)new JObject { ["skipped"] = "includeDatabase=false" };
                root["sections"] = Timed("sections", delegate { return (JToken)BuildSections(report, scope); });
                return root;
            });
        }

        private static JObject BuildReportInfo(CR.Report report)
        {
            int ml = SafeInt(delegate { return report.LeftMargin; });
            int mr = SafeInt(delegate { return report.RightMargin; });
            int mt = SafeInt(delegate { return report.TopMargin; });
            int mb = SafeInt(delegate { return report.BottomMargin; });

            var margins = new JObject();
            margins["twips"] = new JObject { ["left"] = ml, ["right"] = mr, ["top"] = mt, ["bottom"] = mb };
            margins["mm"] = new JObject
            {
                ["left"] = Units.ToMm(ml),
                ["right"] = Units.ToMm(mr),
                ["top"] = Units.ToMm(mt),
                ["bottom"] = Units.ToMm(mb)
            };

            var jo = new JObject();
            jo["title"] = SafeStr(delegate { return report.ReportTitle; });
            jo["author"] = SafeStr(delegate { return report.ReportAuthor; });
            jo["subject"] = SafeStr(delegate { return report.ReportSubject; });
            jo["comments"] = SafeStr(delegate { return report.ReportComments; });
            jo["kind"] = Safe(delegate { return report.Kind.ToString(); }, (string)null);
            jo["formulaSyntax"] = Safe(delegate { return report.FormulaSyntax.ToString(); }, (string)null);
            jo["paperSize"] = Safe(delegate { return report.PaperSize.ToString(); }, (string)null);
            jo["paperOrientation"] = Safe(delegate { return report.PaperOrientation.ToString(); }, (string)null);
            jo["hasSavedData"] = SafeBool(delegate { return report.HasSavedData; });
            jo["numberOfGroups"] = SafeInt(delegate { return report.NumberOfGroup; });
            jo["recordSelectionFormula"] = SafeStr(delegate { return report.RecordSelectionFormula; });
            jo["groupSelectionFormula"] = SafeStr(delegate { return report.GroupSelectionFormula; });
            jo["margins"] = margins;
            return jo;
        }

        private static JArray BuildFormulas(CR.Report report, ComScope scope)
        {
            var arr = new JArray();
            var coll = Safe(delegate { return scope.Track(report.FormulaFields); }, (CR.FormulaFieldDefinitions)null);
            if (coll == null) return arr;

            int n = SafeInt(delegate { return coll.Count; });
            for (int i = 1; i <= n; i++)
            {
                int ii = i;
                var f = Safe(delegate { return scope.Track(coll[ii]); }, (CR.FormulaFieldDefinition)null);
                if (f == null) continue;
                var jo = new JObject();
                jo["index"] = i;
                jo["name"] = SafeStr(delegate { return f.FormulaFieldName; });
                jo["fullName"] = SafeStr(delegate { return f.Name; });
                jo["valueType"] = Safe(delegate { return f.ValueType.ToString(); }, (string)null);
                jo["text"] = SafeStr(delegate { return f.Text; });
                arr.Add(jo);
            }
            return arr;
        }

        private static JArray BuildSqlExpressions(CR.Report report, ComScope scope)
        {
            var arr = new JArray();
            var coll = Safe(delegate { return scope.Track(report.SQLExpressionFields); },
                            (CR.SQLExpressionFieldDefinitions)null);
            if (coll == null) return arr;

            int n = SafeInt(delegate { return coll.Count; });
            for (int i = 1; i <= n; i++)
            {
                int ii = i;
                var f = Safe(delegate { return scope.Track(coll[ii]); }, (CR.SQLExpressionFieldDefinition)null);
                if (f == null) continue;
                var jo = new JObject();
                jo["name"] = SafeStr(delegate { return f.SQLExpressionFieldName; });
                jo["valueType"] = Safe(delegate { return f.ValueType.ToString(); }, (string)null);
                jo["text"] = SafeStr(delegate { return f.Text; });
                arr.Add(jo);
            }
            return arr;
        }

        private static JArray BuildParameters(CR.Report report, ComScope scope)
        {
            var arr = new JArray();
            var coll = Safe(delegate { return scope.Track(report.ParameterFields); },
                            (CR.ParameterFieldDefinitions)null);
            if (coll == null) return arr;

            int n = SafeInt(delegate { return coll.Count; });
            for (int i = 1; i <= n; i++)
            {
                int ii = i;
                var p = Safe(delegate { return scope.Track(coll[ii]); }, (CR.ParameterFieldDefinition)null);
                if (p == null) continue;

                var jo = new JObject();
                jo["index"] = i;
                jo["name"] = SafeStr(delegate { return p.ParameterFieldName; });
                jo["fullName"] = SafeStr(delegate { return p.Name; });
                jo["prompt"] = SafeStr(delegate { return p.Prompt; });
                jo["valueType"] = Safe(delegate { return p.ValueType.ToString(); }, (string)null);
                jo["parameterType"] = Safe(delegate { return p.ParameterType.ToString(); }, (string)null);
                jo["reportName"] = SafeStr(delegate { return p.ReportName; });
                jo["allowMultipleValues"] = SafeBool(delegate { return p.EnableMultipleValues; });
                jo["allowNull"] = SafeBool(delegate { return p.EnableNullValue; });
                jo["discreteOrRange"] = Safe(delegate { return p.DiscreteOrRangeKind.ToString(); }, (string)null);
                jo["editMask"] = SafeStr(delegate { return p.EditMask; });

                int defCount = Safe(delegate { return (int)p.NumberOfDefaultValues; }, 0);
                if (defCount > 0)
                {
                    var defs = new JArray();
                    for (short k = 1; k <= defCount; k++)
                    {
                        short kk = k;
                        object v = Safe(delegate { return p.GetNthDefaultValue(kk); }, (object)null);
                        defs.Add(v == null
                            ? (JToken)JValue.CreateNull()
                            : (JToken)new JValue(Convert.ToString(v, CultureInfo.InvariantCulture)));
                    }
                    jo["defaultValues"] = defs;
                }
                arr.Add(jo);
            }
            return arr;
        }

        private static JObject BuildDatabase(CR.Report report, ComScope scope, bool includeFields)
        {
            var jo = new JObject();

            // SQLQueryString so existe para fontes SQL; em .rpt sobre driver nativo/dicionario lanca.
            jo["sqlQueryString"] = SafeStr(delegate { return report.SQLQueryString; });

            var tables = new JArray();
            var db = Safe(delegate { return scope.Track(report.Database); }, (CR.Database)null);
            if (db != null)
            {
                var tbls = Safe(delegate { return scope.Track(db.Tables); }, (CR.DatabaseTables)null);
                if (tbls != null)
                {
                    int n = SafeInt(delegate { return tbls.Count; });
                    for (int i = 1; i <= n; i++)
                    {
                        int ii = i;
                        var t = Safe(delegate { return scope.Track(tbls[ii]); }, (CR.DatabaseTable)null);
                        if (t == null) continue;

                        tables.Add(DescribeTable(t, i, scope, includeFields));
                    }
                }
            }
            jo["tables"] = tables;
            if (db != null) jo["links"] = BuildTableLinks(db, scope);
            return jo;
        }

        private static JArray FieldNames(CR.DatabaseFieldDefinitions fields, ComScope scope)
        {
            var arr = new JArray();
            if (fields == null) return arr;
            int n = SafeInt(delegate { return fields.Count; });
            for (int i = 1; i <= n; i++)
            {
                int ii = i;
                var f = Safe(delegate { return scope.Track(fields[ii]); }, (CR.DatabaseFieldDefinition)null);
                if (f == null) continue;
                string nm = SafeStr(delegate { return f.Name; });
                if (nm != null) arr.Add(nm);
            }
            return arr;
        }

        /// <summary>
        /// Links (joins) do Database Expert, somente leitura. Para alterar, ver ManageLink
        /// (Delete + Add, que exigem a Report Creation API).
        /// </summary>
        private static JArray BuildTableLinks(CR.Database db, ComScope scope)
        {
            var arr = new JArray();
            var links = Safe(delegate { return scope.Track(db.Links); }, (CR.TableLinks)null);
            if (links == null) return arr;

            int n = SafeInt(delegate { return links.Count; });
            for (int i = 1; i <= n; i++)
            {
                int ii = i;
                var l = Safe(delegate { return scope.Track(links[ii]); }, (CR.TableLink)null);
                if (l == null) continue;

                var st = Safe(delegate { return scope.Track(l.SourceTable); }, (CR.DatabaseTable)null);
                var dt = Safe(delegate { return scope.Track(l.DestinationTable); }, (CR.DatabaseTable)null);

                var jo = new JObject();
                jo["index"] = i;
                jo["sourceTable"] = st == null ? null : SafeStr(delegate { return st.Name; });
                jo["destinationTable"] = dt == null ? null : SafeStr(delegate { return dt.Name; });
                jo["joinType"] = Safe(delegate { return l.JoinType.ToString(); }, (string)null);
                jo["lookupType"] = Safe(delegate { return l.LookupType.ToString(); }, (string)null);
                jo["partialMatch"] = SafeBool(delegate { return l.PartialMatchEnabled; });
                jo["sourceFields"] = FieldNames(
                    Safe(delegate { return scope.Track(l.SourceFields); }, (CR.DatabaseFieldDefinitions)null), scope);
                jo["destinationFields"] = FieldNames(
                    Safe(delegate { return scope.Track(l.DestinationFields); }, (CR.DatabaseFieldDefinitions)null), scope);
                arr.Add(jo);
            }
            return arr;
        }

        private static JArray BuildSections(CR.Report report, ComScope scope)
        {
            var arr = new JArray();
            var sections = Safe(delegate { return scope.Track(report.Sections); }, (CR.Sections)null);
            if (sections == null) return arr;

            int n = SafeInt(delegate { return sections.Count; });
            for (int i = 1; i <= n; i++)
            {
                int ii = i;
                var s = Safe(delegate { return scope.Track(sections[ii]); }, (CR.Section)null);
                if (s == null) continue;

                int h = SafeInt(delegate { return s.Height; });
                var sj = new JObject();
                // 'index' e o identificador aceito por crystal9_mcp_update_visual_object.
                sj["index"] = i;
                sj["name"] = SafeStr(delegate { return s.Name; });
                sj["number"] = Safe(delegate { return (int)s.Number; }, 0);
                sj["heightTwips"] = h;
                sj["heightMm"] = Units.ToMm(h);
                sj["widthTwips"] = SafeInt(delegate { return s.Width; });
                sj["suppress"] = SafeBool(delegate { return s.Suppress; });

                var area = Safe(delegate { return scope.Track(s.Parent); }, (CR.Area)null);
                if (area != null)
                {
                    sj["areaKind"] = Safe(delegate { return area.Kind.ToString(); }, (string)null);
                    sj["areaName"] = SafeStr(delegate { return area.Name; });
                }

                var objs = Safe(delegate { return scope.Track(s.ReportObjects); }, (CR.ReportObjects)null);
                var oa = new JArray();
                if (objs != null)
                {
                    int on = SafeInt(delegate { return objs.Count; });
                    for (int k = 1; k <= on; k++)
                    {
                        int kk = k;
                        object o = Safe(delegate { return objs[kk]; }, (object)null);
                        if (o == null) continue;
                        oa.Add(DescribeReportObject(o, k, scope));
                    }
                }
                sj["objectCount"] = oa.Count;
                sj["objects"] = oa;
                arr.Add(sj);
            }
            return arr;
        }

        internal static string CrystalLibName
        {
            get
            {
#if CR_USE_CRAXDDRT
                return "CRAXDDRT (craxddrt9.dll)";
#else
                return "CRAXDRT (craxdrt9.dll)";
#endif
            }
        }
    }
}
