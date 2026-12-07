using System;
using System.Collections.Generic;
using System.IO;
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
        // ================================================= resolucao de campos

        /// <summary>
        /// Resolve uma referencia de campo textual para o FieldDefinition do RDC.
        ///
        /// Aceita as tres familias que o Crystal usa:
        ///   {con_nf.vlr_total} / con_nf.vlr_total  -> campo de banco
        ///   {@total} / @total                      -> formula
        ///   {?periodo} / ?periodo                  -> parametro
        /// </summary>
        private static object ResolveFieldByName(CR.Report report, ComScope scope, string spec)
        {
            if (string.IsNullOrWhiteSpace(spec))
                throw new CrystalException("'fieldName' e obrigatorio.");

            string s = spec.Trim();
            if (s.StartsWith("{") && s.EndsWith("}")) s = s.Substring(1, s.Length - 2).Trim();

            if (s.StartsWith("@"))
            {
                string nome = s.Substring(1);
                List<string> disp;
                var f = FindFormula(report, scope, nome, out disp);
                if (f == null)
                    throw new CrystalException("Formula '" + nome + "' nao encontrada.",
                        "Formulas: " + string.Join(", ", disp.ToArray()));
                return f;
            }

            if (s.StartsWith("?"))
            {
                string nome = s.Substring(1);
                List<string> disp;
                var p = FindParameter(report, scope, nome, out disp);
                if (p == null)
                    throw new CrystalException("Parametro '" + nome + "' nao encontrado.",
                        "Parametros: " + string.Join(", ", disp.ToArray()));
                return p;
            }

            // Campo de banco: exige "tabela.campo".
            int ponto = s.LastIndexOf('.');
            if (ponto <= 0)
                throw new CrystalException("Campo de banco precisa vir como 'tabela.campo': " + spec,
                    "Para formula use '@nome'; para parametro use '?nome'.");

            string tabela = s.Substring(0, ponto);
            var db = scope.Track(report.Database);
            var t = FindTable(db, tabela, scope);
            var fields = scope.Track(t.Fields);

            // GetItemByName do RDC espera a forma com chaves.
            var fd = Safe(delegate { return scope.Track(fields.GetItemByName("{" + s + "}")); },
                          (CR.DatabaseFieldDefinition)null);
            if (fd != null) return fd;

            // Fallback: varredura, util quando o alias difere do nome fisico.
            int n = SafeInt(delegate { return fields.Count; });
            var nomes = new List<string>();
            for (int i = 1; i <= n; i++)
            {
                int ii = i;
                var c = Safe(delegate { return scope.Track(fields[ii]); }, (CR.DatabaseFieldDefinition)null);
                if (c == null) continue;
                string cn = SafeStr(delegate { return c.Name; });
                string dn = SafeStr(delegate { return c.DatabaseFieldName; });
                nomes.Add(dn ?? cn);
                if (string.Equals(cn, "{" + s + "}", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(dn, s.Substring(ponto + 1), StringComparison.OrdinalIgnoreCase))
                    return c;
            }
            throw new CrystalException("Campo '" + spec + "' nao existe na tabela '" + tabela + "'.",
                "Campos: " + string.Join(", ", nomes.GetRange(0, Math.Min(40, nomes.Count)).ToArray()) +
                (nomes.Count > 40 ? " ... (+" + (nomes.Count - 40) + ")" : ""));
        }

        // ====================================================== OBJETOS

        public JObject ManageObject(string filePath, string subreportName, string action, int? sectionIndex, string sectionName,
                                    string objectName, string objectType, string text, string fieldName,
                                    string specialType, string imagePath, string subreportPath,
                                    int? left, int? top, int? width, int? height,
                                    int? endSectionIndex, string endSectionName, bool? extendToBottom,
                                    bool createBackup, bool dryRun)
        {
            string full = ResolveReportPath(filePath, true);
            string act = NormalizeAction(action, "list");

            return WithReport(filePath, subreportName, delegate (CR.Report report, EditTarget t, ComScope scope)
            {
                var result = new JObject();
                result["filePath"] = full;
                result["action"] = act;

                if (act == "list" && !sectionIndex.HasValue && string.IsNullOrWhiteSpace(sectionName))
                {
                    result["sections"] = BuildSections(report, scope);
                    return result;
                }

                List<string> secoes;
                var section = ResolveSection(report, scope, sectionIndex, sectionName, out secoes);
                if (section == null)
                    throw new CrystalException("Secao '" + sectionName + "' nao encontrada.",
                        "Secoes (indice:nome): " + string.Join(", ", secoes.ToArray()));

                result["sectionName"] = SafeStr(delegate { return section.Name; });

                if (act == "list")
                {
                    var objs = scope.Track(section.ReportObjects);
                    var arr = new JArray();
                    int n = SafeInt(delegate { return objs.Count; });
                    for (int i = 1; i <= n; i++)
                    {
                        int ii = i;
                        object o = Safe(delegate { return objs[ii]; }, (object)null);
                        if (o != null) arr.Add(DescribeReportObject(o, i, scope));
                    }
                    result["objects"] = arr;
                    return result;
                }

                switch (act)
                {
                    case "add":
                        {
                            // Secao final de linha/caixa que atravessa secoes (ex.: divisoria de
                            // coluna do cabecalho ate o rodape). Omitida = a propria secao.
                            CR.Section fim = null;
                            if (endSectionIndex.HasValue || !string.IsNullOrWhiteSpace(endSectionName))
                            {
                                List<string> dispFim;
                                fim = ResolveSection(report, scope, endSectionIndex, endSectionName, out dispFim);
                                if (fim == null)
                                    throw new CrystalException("Secao final '" + endSectionName + "' nao encontrada.",
                                        "Secoes (indice:nome): " + string.Join(", ", dispFim.ToArray()));
                                result["endSectionName"] = SafeStr(delegate { return fim.Name; });
                            }
                            result["created"] = AddObject(report, section, fim, scope, objectType, text, fieldName,
                                                          specialType, imagePath, subreportPath,
                                                          left, top, width, height, extendToBottom);
                            break;
                        }

                    case "delete":
                        {
                            if (string.IsNullOrWhiteSpace(objectName))
                                throw new CrystalException("'objectName' e obrigatorio para delete.");
                            List<string> disponiveis;
                            object alvo = FindObjectInSection(section, scope, objectName, out disponiveis);
                            if (alvo == null)
                                throw new CrystalException(
                                    "Objeto '" + objectName + "' nao existe na secao.",
                                    "Objetos: " + string.Join(", ", disponiveis.ToArray()));
                            result["removed"] = DescribeReportObject(alvo, 0, scope);
                            try { section.DeleteObject(alvo); }
                            catch (COMException ex) { throw LicenseAware(ex, "remover o objeto"); }
                            break;
                        }

                    default:
                        throw AcaoInvalida(action, "list, add ou delete");
                }

                return FinishWrite(t, createBackup, dryRun, result);
            });
        }

        /// <summary>
        /// Cria o objeto conforme o tipo. Line e Box recebem extremos (Right/Bottom);
        /// os demais recebem canto superior esquerdo e, opcionalmente, tamanho.
        /// </summary>
        private static JObject AddObject(CR.Report report, CR.Section section, CR.Section endSection,
                                         ComScope scope, string objectType, string text, string fieldName,
                                         string specialType, string imagePath, string subreportPath,
                                         int? left, int? top, int? width, int? height, bool? extendToBottom)
        {
            string tipo = (objectType ?? string.Empty).Trim().ToLowerInvariant();
            int l = left ?? 0, t = top ?? 0;
            object criado;

            try
            {
                switch (tipo)
                {
                    case "text":
                        if (text == null) throw new CrystalException("'text' e obrigatorio para objectType=text.");
                        criado = scope.Track(section.AddTextObject(text, l, t, Type.Missing));
                        break;

                    case "line":
                        {
                            // Linha do Crystal e so horizontal ou vertical. Sem largura e com
                            // altura, o pedido e de uma vertical - antes caia no default de
                            // 1440 e virava uma diagonal que o motor recusa.
                            int w = width ?? ((height ?? 0) != 0 ? 0 : 1440);
                            int h = height ?? 0;
                            if (w != 0 && h != 0)
                                throw new CrystalException(
                                    "Linha diagonal nao existe no Crystal (width=" + w + ", height=" + h + ").",
                                    "Para linha horizontal use heightTwips=0; para vertical, widthTwips=0 (ou omita).");
                            if (w == 0 && h == 0)
                                throw new CrystalException("Linha de comprimento zero.",
                                    "Informe widthTwips (horizontal) ou heightTwips (vertical).");

                            // pEndSection: secao onde a linha termina (a propria, se omitida).
                            // Com secao final diferente, Bottom e relativo ao topo DELA - entao
                            // height vira o Bottom direto, e nao Top + height.
                            bool outraSecao = endSection != null &&
                                !string.Equals(SafeStr(delegate { return endSection.Name; }),
                                               SafeStr(delegate { return section.Name; }), StringComparison.OrdinalIgnoreCase);
                            int b = outraSecao ? h : t + h;
                            criado = scope.Track(section.AddLineObject(l, t, l + w, b, endSection ?? section));
                            if (extendToBottom.HasValue)
                            {
                                var ln = (CR.LineObject)criado; bool v = extendToBottom.Value;
                                SafeDo(delegate { ln.ExtendToBottomOfSection = v; });
                            }
                            break;
                        }

                    case "box":
                        {
                            bool outraSecao = endSection != null &&
                                !string.Equals(SafeStr(delegate { return endSection.Name; }),
                                               SafeStr(delegate { return section.Name; }), StringComparison.OrdinalIgnoreCase);
                            int hb = height ?? 240;
                            criado = scope.Track(section.AddBoxObject(l, t, l + (width ?? 1440),
                                                                      outraSecao ? hb : t + hb, endSection ?? section));
                            if (extendToBottom.HasValue)
                            {
                                var bx = (CR.BoxObject)criado; bool v = extendToBottom.Value;
                                SafeDo(delegate { bx.ExtendToBottomOfSection = v; });
                            }
                            break;
                        }

                    case "field":
                        {
                            object campo = ResolveFieldByName(report, scope, fieldName);
                            criado = scope.Track(section.AddFieldObject(campo, l, t));
                            break;
                        }

                    case "special":
                        {
                            var sv = ParseEnum<CR.CRSpecialVarType>(specialType, "specialType", "crSVT");
                            criado = scope.Track(section.AddSpecialVarFieldObject(sv, l, t));
                            break;
                        }

                    case "picture":
                        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
                            throw new CrystalException("imagePath invalido ou inexistente: " + imagePath);
                        criado = scope.Track(section.AddPictureObject(imagePath, l, t));
                        break;

                    case "subreport":
                        if (string.IsNullOrWhiteSpace(subreportPath) || !File.Exists(subreportPath))
                            throw new CrystalException("subreportPath invalido ou inexistente: " + subreportPath);
                        criado = scope.Track(section.ImportSubreport(subreportPath, l, t));
                        break;

                    default:
                        throw new CrystalException("objectType invalido: '" + objectType + "'.",
                            "Use text, line, box, field, special, picture ou subreport.");
                }
            }
            catch (COMException ex) { throw LicenseAware(ex, "criar o objeto '" + tipo + "'"); }
            catch (ArgumentException ex)
            {
                // E_INVALIDARG chega como ArgumentException, nao COMException.
                throw new CrystalException(
                    "O motor recusou a geometria do objeto '" + tipo + "': " + ex.Message,
                    "Confira se Left/Top/Right/Bottom cabem na largura do papel e na altura da secao " +
                    "(ou da secao final, em endSection*: la o Bottom e relativo a ela).", 0, ex);
            }

            // Line/Box ja nasceram com a geometria final (Right/Bottom); os demais aceitam
            // Width/Height. ATENCAO: LineObject TAMBEM responde a IReportObject, e Width=0 numa
            // linha vertical devolve E_INVALIDARG - era isso que impedia criar linha vertical
            // (a linha nascia certa e o ajuste seguinte a recusava). Por isso o filtro de tipo.
            var ro = (criado is CR.LineObject || criado is CR.BoxObject) ? null : criado as CR.IReportObject;
            if (ro != null)
            {
                if (width.HasValue) { int v = width.Value; SafeDo(delegate { ro.Width = v; }); }
                if (height.HasValue) { int v = height.Value; SafeDo(delegate { ro.Height = v; }); }
            }

            return DescribeReportObject(criado, 0, scope);
        }

        // ======================================================== SECOES

        public JObject ManageSection(string filePath, string subreportName, string action, int? sectionIndex, string sectionName,
                                     int? sectionHeight, bool? suppress, bool? newPageBefore,
                                     bool? newPageAfter, bool? keepTogether,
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
                    result["sections"] = BuildSections(report, scope);
                    return result;
                }

                var sections = scope.Track(report.Sections);

                if (act == "add")
                {
                    // Secao nova pertence sempre a uma AREA. Report.Sections e a lista plana
                    // de todas as secoes e recusa Add ("valor fora do intervalo esperado");
                    // quem aceita e Area.Sections. Por isso resolvemos a area da secao dada.
                    List<string> disp;
                    var referencia = ResolveSection(report, scope, sectionIndex, sectionName, out disp);
                    if (referencia == null)
                        throw new CrystalException(
                            "Informe 'sectionIndex' ou 'sectionName' de uma secao da area desejada.",
                            "Secoes (indice:nome): " + string.Join(", ", disp.ToArray()));

                    var area = scope.Track(referencia.Parent);
                    result["area"] = SafeStr(delegate { return area.Name; });

                    try
                    {
                        var areaSections = scope.Track(area.Sections);
                        var nova = scope.Track(areaSections.Add(Type.Missing));
                        result["created"] = new JObject
                        {
                            ["name"] = SafeStr(delegate { return nova.Name; }),
                            ["heightTwips"] = SafeInt(delegate { return nova.Height; })
                        };
                    }
                    catch (COMException ex) { throw LicenseAware(ex, "criar a secao"); }
                    result["sectionsAfter"] = SafeInt(delegate { return scope.Track(report.Sections).Count; });
                    return FinishWrite(t, createBackup, dryRun, result);
                }

                List<string> secoes;
                var section = ResolveSection(report, scope, sectionIndex, sectionName, out secoes);
                if (section == null)
                    throw new CrystalException("Secao '" + sectionName + "' nao encontrada.",
                        "Secoes (indice:nome): " + string.Join(", ", secoes.ToArray()));

                switch (act)
                {
                    case "delete":
                        result["removed"] = new JObject
                        {
                            ["name"] = SafeStr(delegate { return section.Name; }),
                            ["objectCount"] = SafeInt(delegate { return scope.Track(section.ReportObjects).Count; })
                        };
                        try { sections.Delete(sectionIndex.HasValue ? (object)sectionIndex.Value : section); }
                        catch (COMException ex) { throw LicenseAware(ex, "remover a secao"); }
                        break;

                    case "modify":
                        {
                            var antes = new JObject();
                            antes["name"] = SafeStr(delegate { return section.Name; });
                            antes["heightTwips"] = SafeInt(delegate { return section.Height; });
                            antes["suppress"] = SafeBool(delegate { return section.Suppress; });
                            result["before"] = antes;

                            var aplicados = new JArray();
                            if (sectionHeight.HasValue)
                            { int v = sectionHeight.Value; SafeDo(delegate { section.Height = v; }); aplicados.Add("height"); }
                            if (suppress.HasValue)
                            { bool v = suppress.Value; SafeDo(delegate { section.Suppress = v; }); aplicados.Add("suppress"); }
                            if (newPageBefore.HasValue)
                            { bool v = newPageBefore.Value; SafeDo(delegate { section.NewPageBefore = v; }); aplicados.Add("newPageBefore"); }
                            if (newPageAfter.HasValue)
                            { bool v = newPageAfter.Value; SafeDo(delegate { section.NewPageAfter = v; }); aplicados.Add("newPageAfter"); }
                            if (keepTogether.HasValue)
                            { bool v = keepTogether.Value; SafeDo(delegate { section.KeepTogether = v; }); aplicados.Add("keepTogether"); }

                            if (aplicados.Count == 0)
                                throw new CrystalException("Nenhuma propriedade informada para modify.",
                                    "Use sectionHeight, suppress, newPageBefore, newPageAfter ou keepTogether.");

                            result["applied"] = aplicados;
                            var depois = new JObject();
                            depois["heightTwips"] = SafeInt(delegate { return section.Height; });
                            depois["suppress"] = SafeBool(delegate { return section.Suppress; });
                            result["after"] = depois;
                            break;
                        }

                    default:
                        throw AcaoInvalida(action, "list, add, modify ou delete");
                }

                return FinishWrite(t, createBackup, dryRun, result);
            });
        }

        // ======================================================== GRUPOS

        public JObject ManageGroup(string filePath, string subreportName, string action, int? groupNumber, string fieldName,
                                   string sortDirection, string groupCondition,
                                   bool createBackup, bool dryRun)
        {
            string full = ResolveReportPath(filePath, true);
            string act = NormalizeAction(action, "list");

            return WithReport(filePath, subreportName, delegate (CR.Report report, EditTarget t, ComScope scope)
            {
                var result = new JObject();
                result["filePath"] = full;
                result["action"] = act;
                result["groupCount"] = SafeInt(delegate { return report.NumberOfGroup; });

                if (act == "list")
                {
                    result["areas"] = BuildGroupAreas(report, scope);
                    return result;
                }

                switch (act)
                {
                    case "add":
                        {
                            object campo = ResolveFieldByName(report, scope, fieldName);

                            // AddGroup recebe a POSICAO de insercao, e o RDC so aceita
                            // 0..NumberOfGroup (verificado em runtime: com 5 grupos, 6 devolve
                            // "Invalid group number"). Omitir insere na ultima posicao.
                            int totalGrupos = SafeInt(delegate { return report.NumberOfGroup; });
                            int pos = groupNumber ?? totalGrupos;
                            if (pos < 0 || pos > totalGrupos)
                                throw new CrystalException(
                                    "groupNumber " + pos + " invalido.",
                                    "O relatorio tem " + totalGrupos + " grupo(s); a posicao de insercao " +
                                    "deve ficar entre 0 e " + totalGrupos + ". Omita para inserir no fim.");
                            short n = (short)pos;
                            var dir = string.IsNullOrWhiteSpace(sortDirection)
                                    ? CR.CRSortDirection.crAscendingOrder
                                    : ParseEnum<CR.CRSortDirection>(sortDirection, "sortDirection", "cr");
                            var cond = string.IsNullOrWhiteSpace(groupCondition)
                                     ? CR.CRGroupCondition.crGCAnyValue
                                     : ParseEnum<CR.CRGroupCondition>(groupCondition, "groupCondition", "crGC");
                            try { report.AddGroup(n, campo, cond, dir); }
                            catch (COMException ex) { throw LicenseAware(ex, "criar o grupo"); }
                            result["created"] = new JObject
                            {
                                ["groupNumber"] = n,
                                ["field"] = fieldName,
                                ["sortDirection"] = dir.ToString(),
                                ["condition"] = cond.ToString()
                            };
                            break;
                        }

                    case "delete":
                        {
                            if (!groupNumber.HasValue)
                                throw new CrystalException("'groupNumber' e obrigatorio para delete.");
                            try { report.DeleteGroup((short)groupNumber.Value); }
                            catch (COMException ex) { throw LicenseAware(ex, "remover o grupo"); }
                            result["removed"] = new JObject { ["groupNumber"] = groupNumber.Value };
                            break;
                        }

                    default:
                        throw AcaoInvalida(action, "list, add ou delete");
                }

                result["groupCountAfter"] = SafeInt(delegate { return report.NumberOfGroup; });
                return FinishWrite(t, createBackup, dryRun, result);
            });
        }

        private static JArray BuildGroupAreas(CR.Report report, ComScope scope)
        {
            var arr = new JArray();
            var areas = Safe(delegate { return scope.Track(report.Areas); }, (CR.Areas)null);
            if (areas == null) return arr;

            int n = SafeInt(delegate { return areas.Count; });
            for (int i = 1; i <= n; i++)
            {
                int ii = i;
                var a = Safe(delegate { return scope.Track(areas[ii]); }, (CR.Area)null);
                if (a == null) continue;
                var jo = new JObject();
                jo["index"] = i;
                jo["name"] = SafeStr(delegate { return a.Name; });
                jo["kind"] = Safe(delegate { return a.Kind.ToString(); }, (string)null);
                jo["groupNumber"] = Safe(delegate { return (int)a.GroupNumber; }, 0);
                jo["sortDirection"] = Safe(delegate { return a.SortDirection.ToString(); }, (string)null);
                var gcf = Safe(delegate { return a.GroupConditionField; }, (object)null);
                if (gcf != null) jo["groupField"] = DescribeField(gcf, scope);
                arr.Add(jo);
            }
            return arr;
        }
    }
}
