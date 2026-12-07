using System;
using System.Collections.Generic;
using System.Diagnostics;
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
    /// <summary>Alteracoes de layout pedidas por crystal9_mcp_update_visual_object.</summary>
    internal sealed class VisualUpdateRequest
    {
        public string FilePath;
        public int? SectionIndex;
        public string SectionName;
        public string ObjectName;
        public string SubreportName;

        // Ja convertidos para twips pela camada MCP (aceita mm/cm na entrada).
        public int? Left, Top, Width, Height;

        public string NewText;
        public string FontName;
        public double? FontSize;
        public bool? IsBold, IsItalic, IsUnderline;
        public bool? Suppress;

        /// <summary>Fórmula do hyperlink. String vazia remove o link.</summary>
        public string HyperlinkFormula;

        public bool CreateBackup = true;
        public bool DryRun;
    }

    /// <summary>Credenciais opcionais para o export conseguir puxar dados.</summary>
    internal sealed class LogonInfo
    {
        public string Server, Database, User, Password;
        public bool HasAny
        {
            get
            {
                return !string.IsNullOrEmpty(Server) || !string.IsNullOrEmpty(Database)
                    || !string.IsNullOrEmpty(User) || !string.IsNullOrEmpty(Password);
            }
        }
    }

    internal sealed partial class Crystal9Service
    {
        // ------------------------------------------------------------- backup/save

        /// <summary>
        /// Copia o .rpt para &lt;arquivo&gt;.bak antes de gravar. O .bak guarda o estado
        /// imediatamente anterior a esta edicao (e sobrescrito a cada alteracao).
        /// </summary>
        private static string MakeBackup(string fullPath)
        {
            string bak = fullPath + ".bak";
            File.Copy(fullPath, bak, true);
            Log.Info("Backup criado: " + bak);
            return bak;
        }

        /// <summary>
        /// Grava o relatorio de volta no caminho original.
        /// crReportStandard nao existe no RDC 9 - o enum correto e CRReportFileFormat,
        /// e crDefaultFileFormat preserva a versao nativa do .rpt (9.x).
        /// </summary>
        private static void SaveReport(CR.Report report, string fullPath)
        {
            try
            {
                report.SaveAs(fullPath, CR.CRReportFileFormat.crDefaultFileFormat);
                Log.Info("Relatorio salvo: " + fullPath);
            }
            catch (COMException ex)
            {
                throw new CrystalException(
                    "SaveAs falhou em '" + fullPath + "': 0x" + ((uint)ex.ErrorCode).ToString("X8") +
                    " - " + (ex.Message ?? "").Trim(),
                    "A biblioteca runtime (craxdrt9.dll) pode recusar gravacao por licenca. " +
                    "Recompile apontando para a variante design-time: " +
                    "dotnet build -c Release -p:CrystalLib=CRAXDDRT",
                    ex.ErrorCode, ex);
            }
        }

        // --------------------------------------------------- crystal9_mcp_modify_formula

        /// <summary>Localiza a formula por nome, tolerando as grafias {@Nome}, @Nome e Nome.</summary>
        private static CR.FormulaFieldDefinition FindFormula(
            CR.Report report, ComScope scope, string name, out List<string> available)
        {
            available = new List<string>();
            var coll = scope.Track(report.FormulaFields);
            if (coll == null) return null;

            string wanted = (name ?? string.Empty).Trim().Trim('{', '}').TrimStart('@');

            // Caminho direto do RDC.
            var direct = Safe(delegate { return scope.Track(coll.GetItemByName(wanted)); },
                              (CR.FormulaFieldDefinition)null);
            if (direct != null) return direct;

            // Fallback: varredura case-insensitive (e o que resolve na pratica).
            int n = SafeInt(delegate { return coll.Count; });
            CR.FormulaFieldDefinition match = null;
            for (int i = 1; i <= n; i++)
            {
                int ii = i;
                var f = Safe(delegate { return scope.Track(coll[ii]); }, (CR.FormulaFieldDefinition)null);
                if (f == null) continue;
                string fn = SafeStr(delegate { return f.FormulaFieldName; });
                if (fn != null) available.Add(fn);
                if (match == null && fn != null && string.Equals(fn, wanted, StringComparison.OrdinalIgnoreCase))
                    match = f;
            }
            return match;
        }

        // --------------------------------------- crystal9_mcp_modify_sql_expression

        /// <summary>Localiza a SQL Expression por nome, tolerando as grafias {%Nome}, %Nome e Nome.</summary>
        private static CR.SQLExpressionFieldDefinition FindSqlExpression(
            CR.Report report, ComScope scope, string name, out List<string> available)
        {
            available = new List<string>();
            var coll = scope.Track(report.SQLExpressionFields);
            if (coll == null) return null;

            string wanted = (name ?? string.Empty).Trim().Trim('{', '}').TrimStart('%');

            var direct = Safe(delegate { return scope.Track(coll.GetItemByName(wanted)); },
                              (CR.SQLExpressionFieldDefinition)null);
            if (direct != null) return direct;

            int n = SafeInt(delegate { return coll.Count; });
            CR.SQLExpressionFieldDefinition match = null;
            for (int i = 1; i <= n; i++)
            {
                int ii = i;
                var f = Safe(delegate { return scope.Track(coll[ii]); }, (CR.SQLExpressionFieldDefinition)null);
                if (f == null) continue;
                string fn = SafeStr(delegate { return f.SQLExpressionFieldName; });
                if (fn != null) available.Add(fn);
                if (match == null && fn != null && string.Equals(fn, wanted, StringComparison.OrdinalIgnoreCase))
                    match = f;
            }
            return match;
        }

        // ---------------------------------------------- crystal9_mcp_update_visual_object

        private static CR.Section ResolveSection(CR.Report report, ComScope scope,
                                                 int? index, string name, out List<string> available)
        {
            available = new List<string>();
            var sections = scope.Track(report.Sections);
            int n = SafeInt(delegate { return sections.Count; });

            if (index.HasValue)
            {
                if (index.Value < 1 || index.Value > n)
                    throw new CrystalException(
                        "sectionIndex " + index.Value + " fora do intervalo (1.." + n + ").");
                int ix = index.Value;
                return scope.Track(sections[ix]);
            }

            CR.Section match = null;
            for (int i = 1; i <= n; i++)
            {
                int ii = i;
                var s = Safe(delegate { return scope.Track(sections[ii]); }, (CR.Section)null);
                if (s == null) continue;
                string sn = SafeStr(delegate { return s.Name; });
                if (sn != null) available.Add(i + ":" + sn);
                if (match == null && sn != null && string.Equals(sn, name, StringComparison.OrdinalIgnoreCase))
                    match = s;
            }
            return match;
        }

        private static object FindObjectInSection(CR.Section section, ComScope scope,
                                                  string objectName, out List<string> available)
        {
            available = new List<string>();
            var objs = scope.Track(section.ReportObjects);
            int n = SafeInt(delegate { return objs.Count; });
            object match = null;

            for (int i = 1; i <= n; i++)
            {
                int ii = i;
                object o = Safe(delegate { return objs[ii]; }, (object)null);
                if (o == null) continue;
                scope.Track(o);

                string nm = ObjectName(o);
                if (nm != null) available.Add(nm);
                if (match == null && nm != null && string.Equals(nm, objectName, StringComparison.OrdinalIgnoreCase))
                    match = o;
            }
            return match;
        }

        /// <summary>Nome do objeto, cobrindo Line/Box que nao implementam IReportObject.</summary>
        private static string ObjectName(object o)
        {
            var line = o as CR.LineObject;
            if (line != null) return SafeStr(delegate { return line.Name; });
            var box = o as CR.BoxObject;
            if (box != null) return SafeStr(delegate { return box.Name; });
            var ro = o as CR.IReportObject;
            if (ro != null) return SafeStr(delegate { return ro.Name; });
            return null;
        }

        public JObject UpdateVisualObject(VisualUpdateRequest req)
        {
            if (string.IsNullOrWhiteSpace(req.ObjectName))
                throw new CrystalException("Parametro 'objectName' e obrigatorio.");
            if (!req.SectionIndex.HasValue && string.IsNullOrWhiteSpace(req.SectionName))
                throw new CrystalException("Informe 'sectionIndex' ou 'sectionName'.");

            string full = ResolveReportPath(req.FilePath, true);

            return WithReport(req.FilePath, req.SubreportName, delegate (CR.Report report, EditTarget t, ComScope scope)
            {
                List<string> availSections;
                var section = ResolveSection(report, scope, req.SectionIndex, req.SectionName, out availSections);
                if (section == null)
                    throw new CrystalException(
                        "Secao '" + req.SectionName + "' nao encontrada.",
                        "Secoes disponiveis (indice:nome): " + string.Join(", ", availSections.ToArray()));

                List<string> availObjects;
                object target = FindObjectInSection(section, scope, req.ObjectName, out availObjects);
                if (target == null)
                    throw new CrystalException(
                        "Objeto '" + req.ObjectName + "' nao encontrado na secao '" +
                        SafeStr(delegate { return section.Name; }) + "'.",
                        availObjects.Count > 0
                            ? "Objetos na secao: " + string.Join(", ", availObjects.ToArray())
                            : "A secao nao possui objetos.");

                var result = new JObject();
                result["filePath"] = full;
                result["sectionName"] = SafeStr(delegate { return section.Name; });
                result["objectName"] = ObjectName(target);
                result["before"] = DescribeReportObject(target, 0, scope);

                var applied = new JArray();
                var skipped = new JArray();

                ApplyGeometry(target, req, applied, skipped);
                ApplyText(target, req, applied, skipped);
                ApplyFont(target, req, scope, applied, skipped);
                ApplyHyperlink(target, req, applied, skipped, result);

                if (req.Suppress.HasValue)
                {
                    bool v = req.Suppress.Value;
                    bool done = false;
                    var ro = target as CR.IReportObject;
                    if (ro != null) { SafeDo(delegate { ro.Suppress = v; }); done = true; }
                    else
                    {
                        var ln = target as CR.LineObject;
                        if (ln != null) { SafeDo(delegate { ln.Suppress = v; }); done = true; }
                        var bx = target as CR.BoxObject;
                        if (bx != null) { SafeDo(delegate { bx.Suppress = v; }); done = true; }
                    }
                    (done ? applied : skipped).Add("suppress");
                }

                if (applied.Count == 0)
                    throw new CrystalException(
                        "Nenhuma alteracao aplicavel foi informada.",
                        "Propriedades ignoradas para este tipo de objeto: " +
                        (skipped.Count > 0 ? string.Join(", ", skipped.ToObject<string[]>()) : "(nenhuma)"));

                result["applied"] = applied;
                result["skipped"] = skipped;
                result["after"] = DescribeReportObject(target, 0, scope);
                result["dryRun"] = req.DryRun;

                if (req.DryRun)
                {
                    result["saved"] = false;
                    return result;
                }

                if (req.CreateBackup) result["backupPath"] = MakeBackup(full);
                SaveReport(t.Root, t.Path);
                result["saved"] = true;
                return result;
            });
        }

        /// <summary>
        /// Geometria. Line/Box nao tem Width/Height: a largura/altura pedida vira
        /// Right = Left + Width e Bottom = Top + Height.
        /// </summary>
        private static void ApplyGeometry(object target, VisualUpdateRequest req, JArray applied, JArray skipped)
        {
            var line = target as CR.LineObject;
            var box = target as CR.BoxObject;

            if (line != null || box != null)
            {
                Func<int> getLeft = line != null ? (Func<int>)delegate { return line.Left; }
                                                 : delegate { return box.Left; };
                Func<int> getTop = line != null ? (Func<int>)delegate { return line.Top; }
                                                : delegate { return box.Top; };

                if (req.Left.HasValue)
                {
                    int v = req.Left.Value;
                    if (line != null) SafeDo(delegate { line.Left = v; }); else SafeDo(delegate { box.Left = v; });
                    applied.Add("left");
                }
                if (req.Top.HasValue)
                {
                    int v = req.Top.Value;
                    if (line != null) SafeDo(delegate { line.Top = v; }); else SafeDo(delegate { box.Top = v; });
                    applied.Add("top");
                }
                if (line != null)
                {
                    // O motor trava a orientacao da linha e, em vez de recusar, DESLOCA: Right
                    // numa vertical move a linha inteira; Bottom numa horizontal move o Top junto
                    // (medido em runtime). Recusamos antes para nao gravar um deslocamento mudo.
                    bool vertical = SafeInt(delegate { return line.Left; }) == SafeInt(delegate { return line.Right; });
                    if ((vertical && req.Width.HasValue && req.Width.Value != 0) ||
                        (!vertical && req.Height.HasValue && req.Height.Value != 0))
                        throw new CrystalException(
                            "Linha " + (vertical ? "vertical" : "horizontal") + " nao muda de orientacao.",
                            "Use so " + (vertical ? "heightTwips" : "widthTwips") + " para o comprimento. Para " +
                            "trocar horizontal <-> vertical, remova e recrie com crystal9_mcp_manage_object.");
                }

                try
                {
                    if (req.Width.HasValue)
                    {
                        int r = SafeInt(getLeft) + req.Width.Value;
                        if (line != null) SafeDo(delegate { line.Right = r; }); else SafeDo(delegate { box.Right = r; });
                        applied.Add("width(->right)");
                    }
                    if (req.Height.HasValue)
                    {
                        int b = SafeInt(getTop) + req.Height.Value;
                        if (line != null) SafeDo(delegate { line.Bottom = b; }); else SafeDo(delegate { box.Bottom = b; });
                        applied.Add("height(->bottom)");
                    }
                }
                catch (ArgumentException ex)
                {
                    // E_INVALIDARG. Numa linha, o motor mantem a orientacao: mexer no Bottom de
                    // uma horizontal arrasta o Top junto, e zerar a largura dela da comprimento
                    // zero. Horizontal nao vira vertical por setter (medido em runtime).
                    throw new CrystalException(
                        "O motor recusou a nova geometria: " + ex.Message,
                        line != null
                            ? "Linha nao muda de orientacao. Para trocar horizontal <-> vertical, remova e " +
                              "recrie com crystal9_mcp_manage_object (vertical: widthTwips=0)."
                            : "Confira se Right/Bottom ficam dentro da secao.", 0, ex);
                }
                return;
            }

            var ro = target as CR.IReportObject;
            if (ro == null)
            {
                if (req.Left.HasValue || req.Top.HasValue || req.Width.HasValue || req.Height.HasValue)
                    skipped.Add("geometry(tipo nao suportado)");
                return;
            }

            if (req.Left.HasValue) { int v = req.Left.Value; SafeDo(delegate { ro.Left = v; }); applied.Add("left"); }
            if (req.Top.HasValue) { int v = req.Top.Value; SafeDo(delegate { ro.Top = v; }); applied.Add("top"); }
            if (req.Width.HasValue) { int v = req.Width.Value; SafeDo(delegate { ro.Width = v; }); applied.Add("width"); }
            if (req.Height.HasValue) { int v = req.Height.Value; SafeDo(delegate { ro.Height = v; }); applied.Add("height"); }
        }

        /// <summary>
        /// Texto. TextObject.Text e somente leitura no RDC 9 - a escrita e via SetText().
        /// </summary>
        private static void ApplyText(object target, VisualUpdateRequest req, JArray applied, JArray skipped)
        {
            if (req.NewText == null) return;

            var txt = target as CR.TextObject;
            if (txt == null) { skipped.Add("newText(objeto nao e TextObject)"); return; }

            try { txt.SetText(req.NewText); applied.Add("newText"); }
            catch (COMException ex)
            {
                throw new CrystalException(
                    "SetText falhou: 0x" + ((uint)ex.ErrorCode).ToString("X8") + " - " + (ex.Message ?? "").Trim(),
                    "Objetos de texto com campos embutidos podem recusar substituicao integral.",
                    ex.ErrorCode, ex);
            }
        }

        /// <summary>
        /// Hyperlink do objeto. No RDC 9 nao e um campo de texto: e a fórmula condicional
        /// crHyperLinkConditionFormulaType, ou seja, uma expressao Crystal que RETORNA a URL.
        /// Uma URL fixa portanto precisa vir entre aspas simples ('http://...'), enquanto
        /// algo como {@LinkNF} ou "'http://x/?id=' + {con_nf.id}" e expressao valida.
        ///
        /// Como o erro de esquecer as aspas e silencioso (o Crystal trata o texto como nome
        /// de campo e falha so na execucao), uma URL crua e envolvida em aspas aqui - e a
        /// normalizacao e reportada em 'hyperlinkNormalized' para nao ser magica invisivel.
        /// </summary>
        private static void ApplyHyperlink(object target, VisualUpdateRequest req,
                                           JArray applied, JArray skipped, JObject result)
        {
            if (req.HyperlinkFormula == null) return;

            var ro = target as CR.IReportObject;
            if (ro == null) { skipped.Add("hyperlink(tipo de objeto nao suporta)"); return; }

            string value = req.HyperlinkFormula.Trim();
            string raw = value;

            if (value.Length > 0 &&
                (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                 value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                 value.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ||
                 value.StartsWith("file://", StringComparison.OrdinalIgnoreCase)))
            {
                value = "'" + value.Replace("'", "''") + "'";
                result["hyperlinkNormalized"] = "URL crua envolvida em aspas: " + raw + " -> " + value;
            }

            try
            {
                ro.ConditionFormula[CR.CRObjectFormatConditionFormulaType.crHyperLinkConditionFormulaType] = value;
                applied.Add(value.Length == 0 ? "hyperlink(removido)" : "hyperlink");
            }
            catch (COMException ex)
            {
                throw new CrystalException(
                    "Nao foi possivel gravar o hyperlink: 0x" + ((uint)ex.ErrorCode).ToString("X8") +
                    " - " + (ex.Message ?? "").Trim(),
                    "O valor e uma FORMULA Crystal que deve retornar string. " +
                    "Para URL fixa use aspas simples: 'http://servidor/pagina'.",
                    ex.ErrorCode, ex);
            }
        }

        /// <summary>Fonte via stdole.IFontDisp, mutada in-place (padrao do RDC).</summary>
        private static void ApplyFont(object target, VisualUpdateRequest req, ComScope scope,
                                      JArray applied, JArray skipped)
        {
            bool wants = req.FontSize.HasValue || req.IsBold.HasValue || req.IsItalic.HasValue
                      || req.IsUnderline.HasValue || !string.IsNullOrEmpty(req.FontName);
            if (!wants) return;

            object fontObj = null;
            var txt = target as CR.TextObject;
            if (txt != null) fontObj = Safe(delegate { return (object)txt.Font; }, (object)null);
            if (fontObj == null)
            {
                var fld = target as CR.FieldObject;
                if (fld != null) fontObj = Safe(delegate { return (object)fld.Font; }, (object)null);
            }

            var font = fontObj as stdole.IFontDisp;
            if (font == null) { skipped.Add("font(objeto sem fonte)"); return; }
            scope.Track(fontObj);

            if (!string.IsNullOrEmpty(req.FontName))
            {
                string v = req.FontName; SafeDo(delegate { font.Name = v; }); applied.Add("fontName");
            }
            if (req.FontSize.HasValue)
            {
                decimal v = (decimal)req.FontSize.Value; SafeDo(delegate { font.Size = v; }); applied.Add("fontSize");
            }
            if (req.IsBold.HasValue)
            {
                bool v = req.IsBold.Value; SafeDo(delegate { font.Bold = v; }); applied.Add("isBold");
            }
            if (req.IsItalic.HasValue)
            {
                bool v = req.IsItalic.Value; SafeDo(delegate { font.Italic = v; }); applied.Add("isItalic");
            }
            if (req.IsUnderline.HasValue)
            {
                bool v = req.IsUnderline.Value; SafeDo(delegate { font.Underline = v; }); applied.Add("isUnderline");
            }
        }

        // ------------------------------------------- crystal9_mcp_export_preview_image

        private static readonly Dictionary<string, CR.CRExportFormatType> ExportFormats =
            new Dictionary<string, CR.CRExportFormatType>(StringComparer.OrdinalIgnoreCase)
            {
                { "pdf",  CR.CRExportFormatType.crEFTPortableDocFormat },
                { "rtf",  CR.CRExportFormatType.crEFTExactRichText },
                { "doc",  CR.CRExportFormatType.crEFTWordForWindows },
                { "xls",  CR.CRExportFormatType.crEFTExcel97 },
                { "html", CR.CRExportFormatType.crEFTHTML40 },
                { "txt",  CR.CRExportFormatType.crEFTText },
                { "csv",  CR.CRExportFormatType.crEFTCommaSeparatedValues },
                { "xml",  CR.CRExportFormatType.crEFTXML },
                { "rpt",  CR.CRExportFormatType.crEFTCrystalReport }
            };

        /// <param name="recordSelectionFormula">
        /// Filtro aplicado ANTES de executar o relatorio. Importa muito: o export roda o
        /// relatorio de verdade e, sem o filtro que a aplicacao normalmente injeta, o
        /// Crystal varre as tabelas inteiras - o que em base de producao significa export
        /// lentissimo e carga desnecessaria no banco. Exportar so a pagina 1 NAO evita
        /// isso: o motor le todos os registros para paginar e calcular totais.
        /// Passe aqui a mesma clausula que o sistema usa (ex.: "{con_nf.dt_emissao} in
        /// Date(2026,09,01) to Date(2026,09,11)").
        /// </param>
        public JObject ExportPreview(string filePath, string outputPath, string format,
                                     int firstPage, int lastPage,
                                     JObject parameters, LogonInfo logon,
                                     string recordSelectionFormula)
        {
            string full = ResolveReportPath(filePath, true);

            string fmt = string.IsNullOrWhiteSpace(format) ? "pdf" : format.Trim().ToLowerInvariant();
            bool wantsPng = fmt == "png" || fmt == "jpg" || fmt == "jpeg" || fmt == "image";
            string exportFmt = wantsPng ? "pdf" : fmt;

            if (!ExportFormats.ContainsKey(exportFmt))
                throw new CrystalException(
                    "Formato '" + format + "' nao suportado.",
                    "Formatos nativos do RDC 9: " + string.Join(", ", new List<string>(ExportFormats.Keys).ToArray()) +
                    ". PNG/JPG nao existem no RDC 9 - use 'png' apenas se houver Ghostscript ou pdftoppm no PATH " +
                    "(o servidor exporta PDF e converte a 1a pagina).");

            if (string.IsNullOrWhiteSpace(outputPath))
            {
                string dir = Path.Combine(Path.GetTempPath(), "Crystal9Mcp");
                Directory.CreateDirectory(dir);
                outputPath = Path.Combine(dir,
                    Path.GetFileNameWithoutExtension(full) + "_preview." + (wantsPng ? "png" : exportFmt));
            }
            outputPath = Path.GetFullPath(outputPath);
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath));

            string pdfPath = wantsPng ? Path.ChangeExtension(outputPath, ".pdf") : outputPath;

            return WithReport(filePath, null, delegate (CR.Report report, EditTarget t, ComScope scope)
            {
                ApplyLogon(report, scope, logon);
                ApplyParameters(report, scope, parameters);

                string effectiveSelection = SafeStr(delegate { return report.RecordSelectionFormula; });
                if (!string.IsNullOrWhiteSpace(recordSelectionFormula))
                {
                    try
                    {
                        report.RecordSelectionFormula = recordSelectionFormula;
                        effectiveSelection = recordSelectionFormula;
                        Log.Info("Record selection aplicado: " + recordSelectionFormula);
                    }
                    catch (COMException ex)
                    {
                        throw new CrystalException(
                            "recordSelectionFormula rejeitada: " + (ex.Message ?? "").Trim(),
                            "Use sintaxe Crystal com os nomes de campo exatos do relatorio " +
                            "(veja 'database.tables' em crystal9_mcp_inspect_report).",
                            ex.ErrorCode, ex);
                    }
                }

                // Crystal recusa gravar sobre arquivo existente em alguns drivers de export.
                if (File.Exists(pdfPath)) { try { File.Delete(pdfPath); } catch (IOException) { } }

                var eo = scope.Track(report.ExportOptions);
                eo.DestinationType = CR.CRExportDestinationType.crEDTDiskFile;
                eo.FormatType = ExportFormats[exportFmt];
                eo.DiskFileName = pdfPath;

                // Faixa de paginas: cada formato tem seu proprio par de propriedades.
                bool allPages = firstPage <= 0 && lastPage <= 0;
                int p1 = firstPage > 0 ? firstPage : 1;
                int p2 = lastPage > 0 ? lastPage : p1;

                switch (exportFmt)
                {
                    case "pdf":
                        SafeDo(delegate { eo.PDFExportAllPages = allPages; });
                        if (!allPages) { SafeDo(delegate { eo.PDFFirstPageNumber = p1; eo.PDFLastPageNumber = p2; }); }
                        break;
                    case "rtf":
                        SafeDo(delegate { eo.RTFExportAllPages = allPages; });
                        if (!allPages) { SafeDo(delegate { eo.RTFFirstPageNumber = p1; eo.RTFLastPageNumber = p2; }); }
                        break;
                    case "doc":
                        SafeDo(delegate { eo.WORDWExportAllPages = allPages; });
                        if (!allPages) { SafeDo(delegate { eo.WORDWFirstPageNumber = p1; eo.WORDWLastPageNumber = p2; }); }
                        break;
                    case "xls":
                        SafeDo(delegate { eo.ExcelExportAllPages = allPages; });
                        if (!allPages) { SafeDo(delegate { eo.ExcelFirstPageNumber = p1; eo.ExcelLastPageNumber = p2; }); }
                        break;
                }

                var swExport = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    report.Export(false); // false = nao exibir dialogo de opcoes
                }
                catch (COMException ex)
                {
                    throw new CrystalException(
                        "Export falhou: 0x" + ((uint)ex.ErrorCode).ToString("X8") + " - " + (ex.Message ?? "").Trim(),
                        "O export executa o relatorio de verdade: exige acesso ao banco e todos os " +
                        "parametros preenchidos. Passe 'logon' e/ou 'parameters' na chamada. " +
                        "Relatorios com dados salvos (hasSavedData=true) exportam offline.",
                        ex.ErrorCode, ex);
                }

                var result = new JObject();
                result["filePath"] = full;
                result["format"] = exportFmt;
                result["outputPath"] = pdfPath;
                result["pageRange"] = allPages ? "todas" : (p1 + "-" + p2);
                result["recordSelectionFormula"] = effectiveSelection;
                if (string.IsNullOrWhiteSpace(effectiveSelection))
                    result["warning"] = "Relatorio executado SEM filtro de registros: o Crystal leu as " +
                                        "tabelas inteiras. Passe 'recordSelectionFormula' e/ou 'parameters' " +
                                        "para restringir, como faz a aplicacao.";
                result["elapsedMs"] = swExport.ElapsedMilliseconds;
                result["fileSizeBytes"] = File.Exists(pdfPath) ? new FileInfo(pdfPath).Length : 0L;

                if (wantsPng)
                {
                    string png = TryConvertPdfToPng(pdfPath, outputPath, p1);
                    if (png != null)
                    {
                        result["outputPath"] = png;
                        result["pdfPath"] = pdfPath;
                        result["format"] = "png";
                        result["fileSizeBytes"] = new FileInfo(png).Length;
                    }
                    else
                    {
                        result["imageConversion"] = "indisponivel";
                        result["note"] = "O RDC 9 nao exporta imagem. Foi gerado PDF. " +
                                         "Instale Ghostscript (gswin32c/gswin64c) ou pdftoppm no PATH " +
                                         "para obter PNG automaticamente.";
                    }
                }
                return result;
            });
        }

        private static void ApplyLogon(CR.Report report, ComScope scope, LogonInfo logon)
        {
            if (logon == null || !logon.HasAny) return;

            var db = Safe(delegate { return scope.Track(report.Database); }, (CR.Database)null);
            if (db == null) return;
            var tbls = Safe(delegate { return scope.Track(db.Tables); }, (CR.DatabaseTables)null);
            if (tbls == null) return;

            int n = SafeInt(delegate { return tbls.Count; });
            for (int i = 1; i <= n; i++)
            {
                int ii = i;
                var t = Safe(delegate { return scope.Track(tbls[ii]); }, (CR.DatabaseTable)null);
                if (t == null) continue;
                SafeDo(delegate
                {
                    t.SetLogOnInfo(logon.Server ?? "", logon.Database ?? "", logon.User ?? "", logon.Password ?? "");
                });
            }
            Log.Info("Logon aplicado a " + n + " tabela(s).");
        }

        private static void ApplyParameters(CR.Report report, ComScope scope, JObject parameters)
        {
            if (parameters == null) return;

            var coll = Safe(delegate { return scope.Track(report.ParameterFields); },
                            (CR.ParameterFieldDefinitions)null);
            if (coll == null) return;

            foreach (var prop in parameters.Properties())
            {
                string pname = prop.Name.Trim().Trim('{', '}').TrimStart('?');
                var p = Safe(delegate { return scope.Track(coll.GetItemByName(pname, Type.Missing)); },
                             (CR.ParameterFieldDefinition)null);
                if (p == null) { Log.Warn("Parametro ignorado (nao existe no relatorio): " + pname); continue; }

                object value = prop.Value.Type == JTokenType.Null ? null : ((JValue)prop.Value).Value;
                SafeDo(delegate { p.ClearCurrentValueAndRange(); });
                SafeDo(delegate { p.AddCurrentValue(value); });
            }
        }

        /// <summary>
        /// Converte a 1a pagina do PDF em PNG usando um conversor externo, se houver.
        /// Nao ha export de imagem no RDC 9 - este e o unico caminho honesto.
        /// </summary>
        private static string TryConvertPdfToPng(string pdfPath, string pngPath, int page)
        {
            string[][] candidates = new string[][]
            {
                new string[] { "gswin64c", "-dNOPAUSE -dBATCH -dQUIET -sDEVICE=png16m -r150 -dFirstPage={P} -dLastPage={P} -sOutputFile=\"{OUT}\" \"{IN}\"" },
                new string[] { "gswin32c", "-dNOPAUSE -dBATCH -dQUIET -sDEVICE=png16m -r150 -dFirstPage={P} -dLastPage={P} -sOutputFile=\"{OUT}\" \"{IN}\"" },
                new string[] { "pdftoppm", "-png -r 150 -f {P} -l {P} -singlefile \"{IN}\" \"{OUTNOEXT}\"" },
                new string[] { "magick",   "-density 150 \"{IN}\"[{P0}] \"{OUT}\"" }
            };

            foreach (var c in candidates)
            {
                string exe = ResolveOnPath(c[0]);
                if (exe == null) continue;

                string args = c[1]
                    .Replace("{P}", page.ToString())
                    .Replace("{P0}", (page - 1).ToString())
                    .Replace("{IN}", pdfPath)
                    .Replace("{OUTNOEXT}", Path.Combine(Path.GetDirectoryName(pngPath),
                                                        Path.GetFileNameWithoutExtension(pngPath)))
                    .Replace("{OUT}", pngPath);

                try
                {
                    var psi = new ProcessStartInfo(exe, args)
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardError = true,
                        RedirectStandardOutput = true
                    };
                    using (var proc = Process.Start(psi))
                    {
                        proc.StandardOutput.ReadToEnd();
                        string err = proc.StandardError.ReadToEnd();
                        proc.WaitForExit(60000);
                        if (proc.ExitCode == 0 && File.Exists(pngPath))
                        {
                            Log.Info("PDF convertido para PNG via " + c[0]);
                            return pngPath;
                        }
                        Log.Warn("Conversor " + c[0] + " retornou " + proc.ExitCode + ": " + err);
                    }
                }
                catch (Exception ex) { Log.Warn("Conversor " + c[0] + " falhou: " + ex.Message); }
            }
            return null;
        }

        private static string ResolveOnPath(string exeName)
        {
            string path = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string dir in path.Split(';'))
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                try
                {
                    string candidate = Path.Combine(dir.Trim(), exeName + ".exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch (ArgumentException) { /* entrada invalida no PATH */ }
            }
            return null;
        }
    }
}
