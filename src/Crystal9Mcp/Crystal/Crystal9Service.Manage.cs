using System;
using System.Collections.Generic;
using System.Globalization;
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
        /// <summary>Fecha uma operacao de escrita: dryRun, backup e SaveAs.</summary>
        private static JObject FinishWrite(EditTarget t, bool createBackup, bool dryRun, JObject result)
        {
            if (t.IsSubreport) result["subreport"] = t.SubreportName;
            result["dryRun"] = dryRun;
            if (dryRun) { result["saved"] = false; return result; }
            if (createBackup) result["backupPath"] = MakeBackup(t.Path);
            // Subrelatorio nao tem SaveAs proprio ("Not supported"): quem grava e a raiz.
            SaveReport(t.Root, t.Path);
            result["saved"] = true;
            return result;
        }

        private static string NormalizeAction(string action, string padrao)
        {
            return string.IsNullOrWhiteSpace(action) ? padrao : action.Trim().ToLowerInvariant();
        }

        private static CrystalException AcaoInvalida(string action, string validas)
        {
            return new CrystalException("action invalida: '" + action + "'.", "Use " + validas + ".");
        }

        // ============================================================ FORMULAS

        public JObject ManageFormula(string filePath, string subreportName, string action, string formulaName, string newText,
                                     bool validate, bool createBackup, bool dryRun)
        {
            string full = ResolveReportPath(filePath, true);
            string act = NormalizeAction(action, "modify");

            return WithReport(filePath, subreportName, delegate (CR.Report report, EditTarget t, ComScope scope)
            {
                var result = new JObject();
                result["filePath"] = full;
                result["action"] = act;

                if (act == "list")
                {
                    result["formulas"] = BuildFormulas(report, scope);
                    return result;
                }

                var coll = scope.Track(report.FormulaFields);
                string nome = (formulaName ?? string.Empty).Trim().Trim('{', '}').TrimStart('@');

                switch (act)
                {
                    case "add":
                        {
                            if (string.IsNullOrWhiteSpace(nome))
                                throw new CrystalException("'formulaName' e obrigatorio para add.");
                            if (newText == null)
                                throw new CrystalException("'newFormulaText' e obrigatorio para add.");

                            List<string> existentes;
                            if (FindFormula(report, scope, nome, out existentes) != null)
                                throw new CrystalException("A formula '" + nome + "' ja existe.",
                                                           "Use action=modify para alterar o texto.");
                            CR.FormulaFieldDefinition nova;
                            try { nova = scope.Track(coll.Add(nome, newText)); }
                            catch (COMException ex) { throw LicenseAware(ex, "criar a formula"); }

                            // FormulaFields.Add NAO valida sintaxe - aceita qualquer texto e o
                            // relatorio so quebra na execucao. Validamos e desfazemos, para nao
                            // deixar o .rpt com uma formula que nunca vai compilar.
                            if (validate)
                            {
                                bool ok = true; string err = null; bool checkRan = true;
                                try { nova.Check(out ok, out err); }
                                catch (COMException) { checkRan = false; }

                                result["syntaxChecked"] = checkRan;
                                if (checkRan)
                                {
                                    result["syntaxValid"] = ok;
                                    if (!ok)
                                    {
                                        result["syntaxError"] = err;
                                        SafeDo(delegate { coll.Delete(nome); });
                                        result["saved"] = false;
                                        result["reverted"] = true;
                                        throw new CrystalException(
                                            "Sintaxe invalida na formula '" + nome + "': " + err,
                                            "A formula foi removida e nada foi gravado.");
                                    }
                                }
                            }

                            result["created"] = new JObject
                            {
                                ["name"] = SafeStr(delegate { return nova.FormulaFieldName; }),
                                ["text"] = SafeStr(delegate { return nova.Text; }),
                                ["valueType"] = Safe(delegate { return nova.ValueType.ToString(); }, (string)null)
                            };
                            break;
                        }

                    case "delete":
                        {
                            List<string> existentes;
                            var f = FindFormula(report, scope, nome, out existentes);
                            if (f == null)
                                throw new CrystalException("Formula '" + formulaName + "' nao encontrada.",
                                    "Existentes: " + string.Join(", ", existentes.ToArray()));

                            result["removed"] = new JObject
                            {
                                ["name"] = SafeStr(delegate { return f.FormulaFieldName; }),
                                ["text"] = SafeStr(delegate { return f.Text; })
                            };
                            try { coll.Delete(SafeStr(delegate { return f.FormulaFieldName; })); }
                            catch (COMException ex) { throw LicenseAware(ex, "remover a formula"); }
                            break;
                        }

                    case "modify":
                        DoModifyFormula(report, scope, formulaName, newText, validate, result);
                        break;

                    default:
                        throw AcaoInvalida(action, "list, add, modify ou delete");
                }

                return FinishWrite(t, createBackup, dryRun, result);
            });
        }

        /// <summary>Nucleo do modify: aplica, valida pelo motor e reverte se invalido.</summary>
        private static void DoModifyFormula(CR.Report report, ComScope scope, string formulaName,
                                            string newText, bool validate, JObject result)
        {
            if (newText == null) throw new CrystalException("'newFormulaText' e obrigatorio.");

            List<string> available;
            var formula = FindFormula(report, scope, formulaName, out available);
            if (formula == null)
                throw new CrystalException(
                    "Formula '" + formulaName + "' nao encontrada.",
                    available.Count > 0
                        ? "Formulas disponiveis: " + string.Join(", ", available.ToArray())
                        : "O relatorio nao possui formulas.");

            string resolvedName = SafeStr(delegate { return formula.FormulaFieldName; });
            string oldText = SafeStr(delegate { return formula.Text; });
            result["formulaName"] = resolvedName;
            result["oldText"] = oldText;
            result["newText"] = newText;

            try { formula.Text = newText; }
            catch (COMException ex)
            {
                throw new CrystalException(
                    "Nao foi possivel atribuir o texto da formula '" + resolvedName + "': " +
                    (ex.Message ?? "").Trim(),
                    "Sintaxe invalida costuma ser rejeitada ja na atribuicao pelo RDC 9.",
                    ex.ErrorCode, ex);
            }

            if (!validate) return;

            bool ok = true; string err = null; bool checkRan = true;
            try { formula.Check(out ok, out err); }
            catch (COMException) { checkRan = false; }

            result["syntaxChecked"] = checkRan;
            if (!checkRan) return;

            result["syntaxValid"] = ok;
            if (ok) return;

            result["syntaxError"] = err;
            SafeDo(delegate { formula.Text = oldText; });
            result["saved"] = false;
            result["reverted"] = true;
            throw new CrystalException(
                "Sintaxe invalida na formula '" + resolvedName + "': " + err,
                "Nada foi gravado; o texto anterior foi restaurado.");
        }

        // ===================================================== SQL EXPRESSIONS

        public JObject ManageSqlExpression(string filePath, string subreportName, string action, string expressionName,
                                           string newText, bool validate, bool createBackup, bool dryRun)
        {
            string full = ResolveReportPath(filePath, true);
            string act = NormalizeAction(action, "modify");

            return WithReport(filePath, subreportName, delegate (CR.Report report, EditTarget t, ComScope scope)
            {
                var result = new JObject();
                result["filePath"] = full;
                result["action"] = act;

                if (act == "list")
                {
                    result["sqlExpressions"] = BuildSqlExpressions(report, scope);
                    return result;
                }

                var coll = scope.Track(report.SQLExpressionFields);
                string nome = (expressionName ?? string.Empty).Trim().Trim('{', '}').TrimStart('%');

                switch (act)
                {
                    case "add":
                        {
                            if (string.IsNullOrWhiteSpace(nome))
                                throw new CrystalException("'expressionName' e obrigatorio para add.");
                            if (newText == null)
                                throw new CrystalException("'newExpressionText' e obrigatorio para add.");
                            CR.SQLExpressionFieldDefinition nova;
                            try { nova = scope.Track(coll.Add(nome, newText)); }
                            catch (COMException ex) { throw LicenseAware(ex, "criar a SQL Expression"); }

                            // Mesmo comportamento das formulas: Add nao valida nada sozinho.
                            if (validate)
                            {
                                bool ok = true; string err = null; bool checkRan = true;
                                try { nova.Check(out ok, out err); }
                                catch (COMException) { checkRan = false; }

                                result["syntaxChecked"] = checkRan;
                                if (!checkRan)
                                {
                                    result["note"] = "Validacao indisponivel (sem acesso ao banco). " +
                                                     "A expression foi criada sem verificacao.";
                                }
                                else
                                {
                                    result["syntaxValid"] = ok;
                                    if (!ok)
                                    {
                                        result["syntaxError"] = err;
                                        SafeDo(delegate { coll.Delete(nome); });
                                        result["saved"] = false;
                                        result["reverted"] = true;
                                        throw new CrystalException(
                                            "SQL invalido na expression '" + nome + "': " + err,
                                            "A expression foi removida e nada foi gravado.");
                                    }
                                }
                            }

                            result["created"] = new JObject
                            {
                                ["name"] = SafeStr(delegate { return nova.SQLExpressionFieldName; }),
                                ["text"] = SafeStr(delegate { return nova.Text; })
                            };
                            break;
                        }

                    case "delete":
                        {
                            List<string> existentes;
                            var e = FindSqlExpression(report, scope, nome, out existentes);
                            if (e == null)
                                throw new CrystalException("SQL Expression '" + expressionName + "' nao encontrada.",
                                    "Existentes: " + string.Join(", ", existentes.ToArray()));
                            result["removed"] = new JObject
                            {
                                ["name"] = SafeStr(delegate { return e.SQLExpressionFieldName; }),
                                ["text"] = SafeStr(delegate { return e.Text; })
                            };
                            try { coll.Delete(SafeStr(delegate { return e.SQLExpressionFieldName; })); }
                            catch (COMException ex) { throw LicenseAware(ex, "remover a SQL Expression"); }
                            break;
                        }

                    case "modify":
                        DoModifySqlExpression(report, scope, expressionName, newText, validate, result);
                        break;

                    default:
                        throw AcaoInvalida(action, "list, add, modify ou delete");
                }

                return FinishWrite(t, createBackup, dryRun, result);
            });
        }

        private static void DoModifySqlExpression(CR.Report report, ComScope scope, string expressionName,
                                                  string newText, bool validate, JObject result)
        {
            if (newText == null) throw new CrystalException("'newExpressionText' e obrigatorio.");

            List<string> available;
            var expr = FindSqlExpression(report, scope, expressionName, out available);
            if (expr == null)
                throw new CrystalException(
                    "SQL Expression '" + expressionName + "' nao encontrada.",
                    available.Count > 0
                        ? "Disponiveis: " + string.Join(", ", available.ToArray())
                        : "O relatorio nao possui SQL Expressions. Use action=add para criar.");

            string nome = SafeStr(delegate { return expr.SQLExpressionFieldName; });
            string oldText = SafeStr(delegate { return expr.Text; });
            result["expressionName"] = nome;
            result["oldText"] = oldText;
            result["newText"] = newText;

            try { expr.Text = newText; }
            catch (COMException ex)
            {
                throw new CrystalException(
                    "Nao foi possivel atribuir o texto da SQL Expression '" + nome + "': " +
                    (ex.Message ?? "").Trim(),
                    "O texto precisa ser SQL valido para o driver do relatorio.",
                    ex.ErrorCode, ex);
            }

            if (!validate) return;

            bool ok = true; string err = null; bool checkRan = true;
            try { expr.Check(out ok, out err); }
            catch (COMException) { checkRan = false; }

            result["syntaxChecked"] = checkRan;
            if (!checkRan)
            {
                result["note"] = "Validacao indisponivel (o motor nao conseguiu consultar o banco). " +
                                 "O texto foi gravado sem verificacao.";
                return;
            }

            result["syntaxValid"] = ok;
            if (ok) return;

            result["syntaxError"] = err;
            SafeDo(delegate { expr.Text = oldText; });
            result["saved"] = false;
            result["reverted"] = true;
            throw new CrystalException("SQL invalido na expression '" + nome + "': " + err,
                                       "Nada foi gravado; o texto anterior foi restaurado.");
        }

        // ========================================================== PARAMETROS

        private static CR.CRFieldValueType ParseValueType(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return CR.CRFieldValueType.crStringField;
            string v = s.Trim();
            foreach (CR.CRFieldValueType t in Enum.GetValues(typeof(CR.CRFieldValueType)))
            {
                if (string.Equals(t.ToString(), v, StringComparison.OrdinalIgnoreCase)) return t;
                string curto = t.ToString().Replace("cr", "").Replace("Field", "");
                if (string.Equals(curto, v, StringComparison.OrdinalIgnoreCase)) return t;
            }
            var validos = new List<string>();
            foreach (CR.CRFieldValueType t in Enum.GetValues(typeof(CR.CRFieldValueType))) validos.Add(t.ToString());
            throw new CrystalException("valueType '" + s + "' invalido.",
                                       "Valores: " + string.Join(", ", validos.ToArray()));
        }

        private static CR.ParameterFieldDefinition FindParameter(
            CR.Report report, ComScope scope, string name, out List<string> available)
        {
            available = new List<string>();
            var coll = scope.Track(report.ParameterFields);
            string wanted = (name ?? string.Empty).Trim().Trim('{', '}').TrimStart('?');

            var direct = Safe(delegate { return scope.Track(coll.GetItemByName(wanted, Type.Missing)); },
                              (CR.ParameterFieldDefinition)null);
            if (direct != null) return direct;

            int n = SafeInt(delegate { return coll.Count; });
            CR.ParameterFieldDefinition match = null;
            for (int i = 1; i <= n; i++)
            {
                int ii = i;
                var p = Safe(delegate { return scope.Track(coll[ii]); }, (CR.ParameterFieldDefinition)null);
                if (p == null) continue;
                string pn = SafeStr(delegate { return p.ParameterFieldName; });
                if (pn != null) available.Add(pn);
                if (match == null && string.Equals(pn, wanted, StringComparison.OrdinalIgnoreCase)) match = p;
            }
            return match;
        }

        public JObject ManageParameter(string filePath, string subreportName, string action, string parameterName,
                                       string valueType, string prompt, string[] defaultValues,
                                       bool? allowMultipleValues, bool? allowNull,
                                       bool createBackup, bool dryRun)
        {
            string full = ResolveReportPath(filePath, true);
            string act = NormalizeAction(action, "list");

            return WithReport(filePath, subreportName, delegate (CR.Report report, EditTarget t, ComScope scope)
            {
                var result = new JObject();
                result["filePath"] = full;
                result["action"] = act;

                if (act == "list")
                {
                    result["parameters"] = BuildParameters(report, scope);
                    return result;
                }

                var coll = scope.Track(report.ParameterFields);
                string nome = (parameterName ?? string.Empty).Trim().Trim('{', '}').TrimStart('?');
                if (string.IsNullOrWhiteSpace(nome))
                    throw new CrystalException("'parameterName' e obrigatorio para " + act + ".");

                CR.ParameterFieldDefinition alvo;
                List<string> existentes;

                switch (act)
                {
                    case "add":
                        if (FindParameter(report, scope, nome, out existentes) != null)
                            throw new CrystalException("O parametro '" + nome + "' ja existe.",
                                                       "Use action=modify.");
                        try { alvo = scope.Track(coll.Add(nome, ParseValueType(valueType))); }
                        catch (COMException ex) { throw LicenseAware(ex, "criar o parametro"); }
                        AplicarParametro(alvo, prompt, defaultValues, allowMultipleValues, allowNull);
                        result["created"] = DescreverParametro(alvo);
                        break;

                    case "modify":
                        alvo = FindParameter(report, scope, nome, out existentes);
                        if (alvo == null)
                            throw new CrystalException("Parametro '" + parameterName + "' nao encontrado.",
                                "Existentes: " + string.Join(", ", existentes.ToArray()));
                        result["before"] = DescreverParametro(alvo);
                        AplicarParametro(alvo, prompt, defaultValues, allowMultipleValues, allowNull);
                        result["after"] = DescreverParametro(alvo);
                        break;

                    case "delete":
                        alvo = FindParameter(report, scope, nome, out existentes);
                        if (alvo == null)
                            throw new CrystalException("Parametro '" + parameterName + "' nao encontrado.",
                                "Existentes: " + string.Join(", ", existentes.ToArray()));
                        result["removed"] = DescreverParametro(alvo);
                        try { coll.Delete(SafeStr(delegate { return alvo.ParameterFieldName; })); }
                        catch (COMException ex) { throw LicenseAware(ex, "remover o parametro"); }
                        break;

                    default:
                        throw AcaoInvalida(action, "list, add, modify ou delete");
                }

                return FinishWrite(t, createBackup, dryRun, result);
            });
        }

        private static void AplicarParametro(CR.ParameterFieldDefinition p, string prompt,
                                             string[] defaults, bool? multiplos, bool? nulo)
        {
            if (prompt != null) SafeDo(delegate { p.Prompt = prompt; });
            if (multiplos.HasValue) { bool v = multiplos.Value; SafeDo(delegate { p.EnableMultipleValues = v; }); }
            if (nulo.HasValue) { bool v = nulo.Value; SafeDo(delegate { p.EnableNullValue = v; }); }

            if (defaults != null && defaults.Length > 0)
            {
                // Limpa os defaults atuais antes de repovoar, senao eles se acumulam.
                int atuais = Safe(delegate { return (int)p.NumberOfDefaultValues; }, 0);
                for (short k = (short)atuais; k >= 1; k--)
                {
                    short kk = k;
                    SafeDo(delegate { p.DeleteNthDefaultValue(kk); });
                }
                foreach (string d in defaults)
                {
                    string dv = d;
                    SafeDo(delegate { p.AddDefaultValue(dv); });
                }
            }
        }

        private static JObject DescreverParametro(CR.ParameterFieldDefinition p)
        {
            var jo = new JObject();
            jo["name"] = SafeStr(delegate { return p.ParameterFieldName; });
            jo["prompt"] = SafeStr(delegate { return p.Prompt; });
            jo["valueType"] = Safe(delegate { return p.ValueType.ToString(); }, (string)null);
            jo["allowMultipleValues"] = SafeBool(delegate { return p.EnableMultipleValues; });
            jo["allowNull"] = SafeBool(delegate { return p.EnableNullValue; });

            int n = Safe(delegate { return (int)p.NumberOfDefaultValues; }, 0);
            if (n > 0)
            {
                var arr = new JArray();
                for (short k = 1; k <= n; k++)
                {
                    short kk = k;
                    object v = Safe(delegate { return p.GetNthDefaultValue(kk); }, (object)null);
                    if (v != null) arr.Add(Convert.ToString(v, CultureInfo.InvariantCulture));
                }
                jo["defaultValues"] = arr;
            }
            return jo;
        }

        // ============================================ CONFIGURACOES DO RELATORIO

        public JObject UpdateReportSettings(string filePath, string subreportName, string title, string author, string subject,
                                            string comments, string recordSelectionFormula,
                                            string groupSelectionFormula, string paperSize,
                                            string paperOrientation, int? marginLeft, int? marginRight,
                                            int? marginTop, int? marginBottom,
                                            bool createBackup, bool dryRun)
        {
            string full = ResolveReportPath(filePath, true);

            return WithReport(filePath, subreportName, delegate (CR.Report report, EditTarget t, ComScope scope)
            {
                var result = new JObject();
                result["filePath"] = full;
                result["before"] = BuildReportInfo(report);

                var aplicados = new JArray();

                if (title != null) { SafeDo(delegate { report.ReportTitle = title; }); aplicados.Add("title"); }
                if (author != null) { SafeDo(delegate { report.ReportAuthor = author; }); aplicados.Add("author"); }
                if (subject != null) { SafeDo(delegate { report.ReportSubject = subject; }); aplicados.Add("subject"); }
                if (comments != null) { SafeDo(delegate { report.ReportComments = comments; }); aplicados.Add("comments"); }

                if (recordSelectionFormula != null)
                {
                    try { report.RecordSelectionFormula = recordSelectionFormula; aplicados.Add("recordSelectionFormula"); }
                    catch (COMException ex)
                    {
                        throw new CrystalException(
                            "recordSelectionFormula rejeitada: " + (ex.Message ?? "").Trim(),
                            "Use sintaxe Crystal com os nomes exatos dos campos do relatorio.",
                            ex.ErrorCode, ex);
                    }
                }
                if (groupSelectionFormula != null)
                {
                    try { report.GroupSelectionFormula = groupSelectionFormula; aplicados.Add("groupSelectionFormula"); }
                    catch (COMException ex)
                    {
                        throw new CrystalException(
                            "groupSelectionFormula rejeitada: " + (ex.Message ?? "").Trim(),
                            null, ex.ErrorCode, ex);
                    }
                }

                if (!string.IsNullOrWhiteSpace(paperSize))
                {
                    var ps = ParseEnum<CR.CRPaperSize>(paperSize, "paperSize", "crPaper");
                    SafeDo(delegate { report.PaperSize = ps; });
                    aplicados.Add("paperSize");
                }
                if (!string.IsNullOrWhiteSpace(paperOrientation))
                {
                    var po = ParseEnum<CR.CRPaperOrientation>(paperOrientation, "paperOrientation", "cr");
                    SafeDo(delegate { report.PaperOrientation = po; });
                    aplicados.Add("paperOrientation");
                }

                if (marginLeft.HasValue) { int v = marginLeft.Value; SafeDo(delegate { report.LeftMargin = v; }); aplicados.Add("marginLeft"); }
                if (marginRight.HasValue) { int v = marginRight.Value; SafeDo(delegate { report.RightMargin = v; }); aplicados.Add("marginRight"); }
                if (marginTop.HasValue) { int v = marginTop.Value; SafeDo(delegate { report.TopMargin = v; }); aplicados.Add("marginTop"); }
                if (marginBottom.HasValue) { int v = marginBottom.Value; SafeDo(delegate { report.BottomMargin = v; }); aplicados.Add("marginBottom"); }

                if (aplicados.Count == 0)
                    throw new CrystalException("Nenhuma configuracao foi informada.",
                        "Passe ao menos uma: title, author, subject, comments, recordSelectionFormula, " +
                        "groupSelectionFormula, paperSize, paperOrientation ou margens.");

                result["applied"] = aplicados;
                result["after"] = BuildReportInfo(report);
                return FinishWrite(t, createBackup, dryRun, result);
            });
        }

        /// <summary>Converte string para enum do RDC, aceitando o nome completo ou a forma curta.</summary>
        private static T ParseEnum<T>(string valor, string campo, string prefixo) where T : struct
        {
            string v = (valor ?? string.Empty).Trim();
            foreach (T e in Enum.GetValues(typeof(T)))
            {
                string nome = e.ToString();
                if (string.Equals(nome, v, StringComparison.OrdinalIgnoreCase)) return e;
                if (nome.StartsWith(prefixo, StringComparison.Ordinal) &&
                    string.Equals(nome.Substring(prefixo.Length), v, StringComparison.OrdinalIgnoreCase)) return e;
            }
            var validos = new List<string>();
            foreach (T e in Enum.GetValues(typeof(T))) validos.Add(e.ToString());
            throw new CrystalException(campo + " '" + valor + "' invalido.",
                                       "Valores: " + string.Join(", ", validos.ToArray()));
        }
    }
}
