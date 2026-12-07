using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Crystal9Mcp.Crystal;
using Crystal9Mcp.Logging;

namespace Crystal9Mcp.Mcp
{
    /// <summary>
    /// Implementa os metodos MCP sobre JSON-RPC 2.0 e expoe as 12 tools do Crystal 9.
    /// </summary>
    internal sealed class McpServer
    {
        public const string ServerName = "crystal9-mcp";
        public const string ServerVersion = "1.0.0";

        /// <summary>Versao do protocolo usada quando o cliente nao informa uma.</summary>
        private const string DefaultProtocolVersion = "2024-11-05";

        /// <summary>
        /// Descricao compartilhada do parametro subreportName. Um subrelatorio aberto pelo
        /// RDC e um Report completo, entao TODA tool de edicao funciona dentro dele.
        /// </summary>
        private const string SubreportHint =
            "Opcional: nome do subrelatorio onde a operacao deve ocorrer (ex.: 'logotipo.rpt'). " +
            "Omitir opera no relatorio principal. Os nomes disponiveis vem em 'subreports' no " +
            "crystal9_mcp_inspect_report. A gravacao continua sendo feita no arquivo principal - " +
            "subrelatorio nao tem arquivo proprio dentro do .rpt.";

        private readonly Crystal9Service _crystal = new Crystal9Service();

        // ------------------------------------------------------------- dispatch

        /// <summary>Processa uma mensagem. Devolve null quando nao ha resposta (notificacao).</summary>
        public JObject Handle(RpcRequest req)
        {
            switch (req.Method)
            {
                case "initialize":
                    return RpcResponse.Success(req.Id, Initialize(req.Params));

                case "notifications/initialized":
                case "initialized":
                    Log.Info("Cliente concluiu o handshake.");
                    return null;

                case "ping":
                    return RpcResponse.Success(req.Id, new JObject());

                case "tools/list":
                    return RpcResponse.Success(req.Id, new JObject { ["tools"] = ToolSchemas() });

                case "tools/call":
                    return RpcResponse.Success(req.Id, CallTool(req.Params));

                // Metodos opcionais do MCP: responder vazio evita erro no cliente.
                case "resources/list":
                    return RpcResponse.Success(req.Id, new JObject { ["resources"] = new JArray() });
                case "prompts/list":
                    return RpcResponse.Success(req.Id, new JObject { ["prompts"] = new JArray() });

                case "shutdown":
                    return RpcResponse.Success(req.Id, new JObject());

                default:
                    if (req.IsNotification) return null; // notificacao desconhecida: ignorar
                    return RpcResponse.Failure(req.Id, JsonRpcError.MethodNotFound,
                                               "Metodo nao suportado: " + req.Method);
            }
        }

        private JObject Initialize(JToken prms)
        {
            string requested = null;
            var p = prms as JObject;
            if (p != null && p["protocolVersion"] != null) requested = p["protocolVersion"].ToString();

            Log.Info("initialize: cliente pediu protocolo " + (requested ?? "(nao informado)"));

            return new JObject
            {
                ["protocolVersion"] = requested ?? DefaultProtocolVersion,
                ["capabilities"] = new JObject { ["tools"] = new JObject() },
                ["serverInfo"] = new JObject
                {
                    ["name"] = ServerName,
                    ["version"] = ServerVersion
                },
                ["instructions"] =
                    "Automacao de Crystal Reports 9 via RDC/COM (" + Crystal9Service.CrystalLibName + ", processo x86). " +
                    "Comece sempre por crystal9_mcp_inspect_report: o JSON devolvido traz os 'index'/'name' de secoes e " +
                    "objetos exigidos pelas demais tools. Coordenadas em twips (1 cm = 567, 1 pol = 1440); " +
                    "as tools tambem aceitam sufixos Mm/Cm. Toda gravacao cria .bak automaticamente."
            };
        }

        // ---------------------------------------------------------- tool schemas

        private static JArray ToolSchemas()
        {
            var tools = new JArray();

            tools.Add(Tool("crystal9_mcp_inspect_report",
                "Radiografia completa de um .rpt do Crystal 9: formulas, expressoes SQL, parametros, " +
                "tabelas/conexao, SQL gerado e a arvore de secoes com todos os objetos visuais " +
                "(posicao em twips E milimetros, texto, campo, fonte). Somente leitura. " +
                "Use esta tool ANTES de qualquer alteracao para obter os identificadores corretos. " +
                "Nenhum dado e lido do banco, mas a etapa 'database' contata a fonte para resolver o " +
                "SQL; se o DSN estiver fora do ar ela pode travar - nesse caso use includeDatabase=false.",
                new JObject
                {
                    ["filePath"] = Prop("string", "Caminho absoluto do arquivo .rpt."),
                    ["subreportName"] = Prop("string", SubreportHint),
                    ["includeFields"] = PropDefault("boolean",
                        "Incluir a lista de campos de cada tabela do banco. Deixa a saida bem maior.", false),
                    ["includeDatabase"] = PropDefault("boolean",
                        "Incluir tabelas/conexao/SQL. Passe false para inspecionar layout e formulas " +
                        "sem tocar na fonte de dados (util com DSN indisponivel).", true)
                },
                new JArray { "filePath" }));

            tools.Add(Tool("crystal9_mcp_manage_formula",
                "Lista, cria, altera e remove FORMULAS do relatorio. " +
                "Em add e modify a sintaxe e validada pelo motor nativo do Crystal " +
                "(FormulaFieldDefinition.Check); se invalida, o texto anterior e restaurado e nada e " +
                "gravado. Cria backup .bak automaticamente. add e delete exigem a Report Creation API.",
                new JObject
                {
                    ["filePath"] = Prop("string", "Caminho absoluto do arquivo .rpt."),
                    ["subreportName"] = Prop("string", SubreportHint),
                    ["action"] = PropDefault("string", "list | add | modify | delete", "modify"),
                    ["formulaName"] = Prop("string",
                        "Nome da formula. Aceita 'Total', '@Total' ou '{@Total}'."),
                    ["newFormulaText"] = Prop("string",
                        "Corpo da formula, na sintaxe Crystal do relatorio. Exigido em add e modify."),
                    ["validate"] = PropDefault("boolean",
                        "Validar sintaxe antes de gravar. Se invalida, reverte e falha.", true),
                    ["createBackup"] = PropDefault("boolean", "Gravar copia .bak antes de salvar.", true),
                    ["dryRun"] = PropDefault("boolean",
                        "Aplicar e validar sem gravar em disco. Util para testar sintaxe.", false)
                },
                new JArray { "filePath" }));

            tools.Add(Tool("crystal9_mcp_manage_sql_expression",
                "Lista, cria, altera e remove SQL EXPRESSIONS do relatorio. " +
                "O corpo e SQL DO BANCO (nao sintaxe Crystal): vai literalmente para dentro do SELECT " +
                "gerado pelo relatorio, entao use o dialeto do driver em uso. " +
                "Valida contra o servidor quando possivel e, se invalido, reverte sem gravar. " +
                "Cria backup .bak. add e delete exigem a Report Creation API.",
                new JObject
                {
                    ["filePath"] = Prop("string", "Caminho absoluto do arquivo .rpt."),
                    ["subreportName"] = Prop("string", SubreportHint),
                    ["action"] = PropDefault("string", "list | add | modify | delete", "modify"),
                    ["expressionName"] = Prop("string",
                        "Nome da SQL Expression. Aceita 'Saldo', '%Saldo' ou '{%Saldo}'."),
                    ["newExpressionText"] = Prop("string",
                        "Corpo SQL da expression. Exigido em add e modify."),
                    ["validate"] = PropDefault("boolean",
                        "Validar contra o banco antes de gravar. Se invalido, reverte e falha. " +
                        "Sem acesso ao servidor a validacao e pulada e isso e informado na resposta.", true),
                    ["createBackup"] = PropDefault("boolean", "Gravar copia .bak antes de salvar.", true),
                    ["dryRun"] = PropDefault("boolean", "Aplicar e validar sem gravar em disco.", false)
                },
                new JArray { "filePath" }));

            tools.Add(Tool("crystal9_mcp_manage_parameter",
                "Lista, cria, altera e remove PARAMETROS do relatorio, incluindo prompt, tipo, " +
                "valores padrao e as flags de multiplos valores / permitir nulo. " +
                "add e delete exigem a Report Creation API.",
                new JObject
                {
                    ["filePath"] = Prop("string", "Caminho absoluto do arquivo .rpt."),
                    ["subreportName"] = Prop("string", SubreportHint),
                    ["action"] = PropDefault("string", "list | add | modify | delete", "list"),
                    ["parameterName"] = Prop("string", "Nome do parametro. Aceita 'dt', '?dt' ou '{?dt}'."),
                    ["valueType"] = PropDefault("string",
                        "Tipo do valor (so em add): crStringField, crNumberField, crDateField, " +
                        "crDateTimeField, crBooleanField, crCurrencyField... Aceita a forma curta: " +
                        "String, Number, Date.", "crStringField"),
                    ["prompt"] = Prop("string", "Texto do prompt exibido ao usuario."),
                    ["defaultValues"] = new JObject
                    {
                        ["type"] = "array",
                        ["items"] = new JObject { ["type"] = "string" },
                        ["description"] = "Lista de valores padrao. Substitui a lista atual por completo."
                    },
                    ["allowMultipleValues"] = Prop("boolean", "Permitir selecao de multiplos valores."),
                    ["allowNull"] = Prop("boolean", "Permitir valor nulo."),
                    ["createBackup"] = PropDefault("boolean", "Gravar copia .bak antes de salvar.", true),
                    ["dryRun"] = PropDefault("boolean", "Aplicar sem gravar em disco.", false)
                },
                new JArray { "filePath" }));

            tools.Add(Tool("crystal9_mcp_manage_object",
                "Lista, CRIA e remove objetos de uma secao: texto, linha, caixa, campo de dados, " +
                "campo especial (numero de pagina, data de impressao...), imagem e subrelatorio. " +
                "Para ALTERAR um objeto existente use crystal9_mcp_update_visual_object. " +
                "Coordenadas em twips (1 cm = 567, 1 pol = 1440). " +
                "add e delete exigem a Report Creation API.",
                new JObject
                {
                    ["filePath"] = Prop("string", "Caminho absoluto do arquivo .rpt."),
                    ["subreportName"] = Prop("string", SubreportHint),
                    ["action"] = PropDefault("string", "list | add | delete", "list"),
                    ["sectionIndex"] = Prop("integer", "Indice da secao (base 1), vindo do inspect."),
                    ["sectionName"] = Prop("string", "Nome da secao. Alternativa a sectionIndex."),
                    ["objectName"] = Prop("string", "Nome do objeto. Exigido em delete."),
                    ["objectType"] = Prop("string",
                        "Exigido em add: text | line | box | field | special | picture | subreport."),
                    ["text"] = Prop("string", "Conteudo, para objectType=text."),
                    ["fieldName"] = Prop("string",
                        "Campo a inserir, para objectType=field. Use 'con_nf.vlr_total' para campo de " +
                        "banco, '@nome' para formula ou '?nome' para parametro."),
                    ["specialType"] = Prop("string",
                        "Para objectType=special: crSVTPageNumber, crSVTPrintDate, crSVTTotalPageCount, " +
                        "crSVTRecordNumber, crSVTPageNofM... Aceita a forma curta: PageNumber."),
                    ["imagePath"] = Prop("string", "Caminho da imagem, para objectType=picture."),
                    ["subreportPath"] = Prop("string", "Caminho do .rpt, para objectType=subreport."),
                    ["leftTwips"] = Prop("integer", "Posicao horizontal em twips."),
                    ["topTwips"] = Prop("integer", "Posicao vertical em twips."),
                    ["widthTwips"] = Prop("integer", "Largura em twips."),
                    ["heightTwips"] = Prop("integer", "Altura em twips."),
                    ["leftMm"] = Prop("number", "Posicao horizontal em mm."),
                    ["topMm"] = Prop("number", "Posicao vertical em mm."),
                    ["widthMm"] = Prop("number", "Largura em mm."),
                    ["heightMm"] = Prop("number", "Altura em mm."),
                    ["leftCm"] = Prop("number", "Posicao horizontal em cm."),
                    ["topCm"] = Prop("number", "Posicao vertical em cm."),
                    ["widthCm"] = Prop("number", "Largura em cm."),
                    ["heightCm"] = Prop("number", "Altura em cm."),
                    ["endSectionIndex"] = Prop("integer",
                        "Para line/box: secao onde o objeto TERMINA, quando atravessa secoes (ex.: divisoria " +
                        "de coluna do cabecalho ate o detalhe). Omitir = a propria secao. Com secao final " +
                        "diferente, height e medido a partir do topo DELA (Bottom e relativo a secao final)."),
                    ["endSectionName"] = Prop("string", "Nome da secao final. Alternativa a endSectionIndex."),
                    ["extendToBottomOfSection"] = Prop("boolean",
                        "Para line/box: estica ate o fim da secao quando ela cresce (CanGrow). Util para " +
                        "divisorias verticais de coluna ao lado de campos com varias linhas."),
                    ["createBackup"] = PropDefault("boolean", "Gravar copia .bak antes de salvar.", true),
                    ["dryRun"] = PropDefault("boolean", "Aplicar sem gravar em disco.", false)
                },
                new JArray { "filePath" }));

            tools.Add(Tool("crystal9_mcp_manage_table",
                "Lista, adiciona, remove e reaponta as TABELAS do relatorio - a aba Data do Database " +
                "Expert. add herda driver/DSN/conexao de uma tabela existente (templateTable, ou a " +
                "primeira) e CONTATA o banco para ler os campos. Tabela nova nasce sem join: ligue-a " +
                "com crystal9_mcp_manage_link. modify troca localizacao (SetTableLocation), alias, driver, " +
                "connect string ou logon - com allTables=true aplica a conexao a todas. " +
                "add/delete exigem a Report Creation API; list e modify nao.",
                new JObject
                {
                    ["filePath"] = Prop("string", "Caminho absoluto do arquivo .rpt."),
                    ["subreportName"] = Prop("string", SubreportHint),
                    ["action"] = PropDefault("string", "list | add | delete | modify", "list"),
                    ["tableIndex"] = Prop("integer",
                        "Indice da tabela (base 1), vindo do list. Identifica a tabela em delete/modify."),
                    ["tableName"] = Prop("string", "Alias da tabela. Alternativa a tableIndex."),
                    ["location"] = Prop("string",
                        "add: nome FISICO da tabela no banco (obrigatorio). modify: nova localizacao."),
                    ["subLocation"] = Prop("string", "Sublocalizacao. Omitida = igual a location."),
                    ["alias"] = Prop("string",
                        "add: alias da nova tabela (padrao: o nome fisico). modify: novo alias - campos " +
                        "e formulas passam a referenciar {alias.campo}."),
                    ["templateTable"] = Prop("string",
                        "add: alias da tabela cuja conexao a nova herda. Omitir = a primeira do relatorio."),
                    ["dllName"] = Prop("string", "Driver do Crystal (ex.: crdb_odbc.dll). Padrao: herdado."),
                    ["connectBufferString"] = Prop("string",
                        "Connect string do driver (ex.: 'FILEDSN=topsys.dsn;;UseDSNProperties=-1'). Padrao: herdada."),
                    ["serverName"] = Prop("string", "Servidor / DSN do logon."),
                    ["databaseName"] = Prop("string", "Banco do logon."),
                    ["userId"] = Prop("string", "Usuario do logon."),
                    ["password"] = Prop("string", "Senha do logon. Nao e gravada no .rpt."),
                    ["allTables"] = PropDefault("boolean",
                        "modify: aplica dllName/connectBufferString/logon a TODAS as tabelas, mantendo a " +
                        "localizacao de cada uma (ex.: trocar o DSN do relatorio).", false),
                    ["includeFields"] = PropDefault("boolean", "Incluir a lista de campos de cada tabela.", false),
                    ["createBackup"] = PropDefault("boolean", "Gravar copia .bak antes de salvar.", true),
                    ["dryRun"] = PropDefault("boolean", "Aplicar em memoria e reportar sem gravar.", false)
                },
                new JArray { "filePath" }));

            tools.Add(Tool("crystal9_mcp_manage_section",
                "Lista, cria, altera e remove SECOES do relatorio (altura, supressao, quebra de pagina, " +
                "manter junto). add e delete exigem a Report Creation API.",
                new JObject
                {
                    ["filePath"] = Prop("string", "Caminho absoluto do arquivo .rpt."),
                    ["subreportName"] = Prop("string", SubreportHint),
                    ["action"] = PropDefault("string", "list | add | modify | delete", "list"),
                    ["sectionIndex"] = Prop("integer",
                        "Indice da secao (base 1). Em add, indica a secao cuja area recebera a nova."),
                    ["sectionName"] = Prop("string", "Nome da secao. Alternativa a sectionIndex."),
                    ["sectionHeightTwips"] = Prop("integer", "Nova altura em twips."),
                    ["sectionHeightMm"] = Prop("number", "Nova altura em milimetros."),
                    ["suppress"] = Prop("boolean", "Suprimir a secao."),
                    ["newPageBefore"] = Prop("boolean", "Quebrar pagina antes."),
                    ["newPageAfter"] = Prop("boolean", "Quebrar pagina depois."),
                    ["keepTogether"] = Prop("boolean", "Manter a secao junta na mesma pagina."),
                    ["createBackup"] = PropDefault("boolean", "Gravar copia .bak antes de salvar.", true),
                    ["dryRun"] = PropDefault("boolean", "Aplicar sem gravar em disco.", false)
                },
                new JArray { "filePath" }));

            tools.Add(Tool("crystal9_mcp_manage_group",
                "Lista, cria e remove GRUPOS do relatorio. Criar um grupo tambem cria as areas de " +
                "cabecalho e rodape correspondentes. add e delete exigem a Report Creation API.",
                new JObject
                {
                    ["filePath"] = Prop("string", "Caminho absoluto do arquivo .rpt."),
                    ["subreportName"] = Prop("string", SubreportHint),
                    ["action"] = PropDefault("string", "list | add | delete", "list"),
                    ["groupNumber"] = Prop("integer",
                        "Em add: POSICAO de insercao, entre 0 e o numero de grupos existentes; " +
                        "omitir insere no fim. Em delete: numero do grupo a remover (base 1)."),
                    ["fieldName"] = Prop("string",
                        "Campo de agrupamento, para add. Use 'con_nf.usina', '@formula' ou '?param'."),
                    ["sortDirection"] = PropDefault("string",
                        "crAscendingOrder | crDescendingOrder | crOriginalOrder | crSpecifiedOrder",
                        "crAscendingOrder"),
                    ["groupCondition"] = PropDefault("string",
                        "Condicao de agrupamento: crGCAnyValue (padrao), crGCDaily, crGCMonthly, " +
                        "crGCAnnually...", "crGCAnyValue"),
                    ["createBackup"] = PropDefault("boolean", "Gravar copia .bak antes de salvar.", true),
                    ["dryRun"] = PropDefault("boolean", "Aplicar sem gravar em disco.", false)
                },
                new JArray { "filePath" }));

            tools.Add(Tool("crystal9_mcp_update_report_settings",
                "Altera configuracoes do relatorio como um todo: titulo, autor, assunto, comentarios, " +
                "formula de selecao de registros e de grupos, tamanho e orientacao do papel e margens. " +
                "Nao exige a Report Creation API - sao todas alteracoes de propriedade.",
                new JObject
                {
                    ["filePath"] = Prop("string", "Caminho absoluto do arquivo .rpt."),
                    ["subreportName"] = Prop("string", SubreportHint),
                    ["title"] = Prop("string", "Titulo do relatorio."),
                    ["author"] = Prop("string", "Autor."),
                    ["subject"] = Prop("string", "Assunto."),
                    ["comments"] = Prop("string", "Comentarios."),
                    ["recordSelectionFormula"] = Prop("string",
                        "Formula de selecao de registros, em sintaxe Crystal. String vazia remove o filtro."),
                    ["groupSelectionFormula"] = Prop("string", "Formula de selecao de grupos."),
                    ["paperSize"] = Prop("string", "crPaperA4, crPaperLetter, crPaperLegal... ou A4, Letter."),
                    ["paperOrientation"] = Prop("string", "crPortrait | crLandscape (ou Portrait/Landscape)."),
                    ["marginLeftTwips"] = Prop("integer", "Margem esquerda em twips."),
                    ["marginRightTwips"] = Prop("integer", "Margem direita em twips."),
                    ["marginTopTwips"] = Prop("integer", "Margem superior em twips."),
                    ["marginBottomTwips"] = Prop("integer", "Margem inferior em twips."),
                    ["marginLeftMm"] = Prop("number", "Margem esquerda em mm."),
                    ["marginRightMm"] = Prop("number", "Margem direita em mm."),
                    ["marginTopMm"] = Prop("number", "Margem superior em mm."),
                    ["marginBottomMm"] = Prop("number", "Margem inferior em mm."),
                    ["createBackup"] = PropDefault("boolean", "Gravar copia .bak antes de salvar.", true),
                    ["dryRun"] = PropDefault("boolean", "Aplicar sem gravar em disco.", false)
                },
                new JArray { "filePath" }));

            tools.Add(Tool("crystal9_mcp_update_visual_object",
                "Altera posicao, tamanho, texto e fonte de um objeto de uma secao e grava o .rpt. " +
                "Coordenadas em twips (leftTwips) ou em milimetros/centimetros (leftMm/leftCm) - " +
                "1 cm = 567 twips, 1 polegada = 1440 twips. " +
                "Observacao do modelo RDC: objetos Linha e Caixa nao tem largura/altura proprias; " +
                "width/height informados viram Right/Bottom. Cria backup .bak automaticamente.",
                new JObject
                {
                    ["filePath"] = Prop("string", "Caminho absoluto do arquivo .rpt."),
                    ["subreportName"] = Prop("string", SubreportHint),
                    ["sectionIndex"] = Prop("integer",
                        "Indice da secao (base 1), conforme 'sections[].index' do inspect."),
                    ["sectionName"] = Prop("string",
                        "Nome da secao (ex.: 'Section3'). Alternativa a sectionIndex."),
                    ["objectName"] = Prop("string", "Nome do objeto dentro da secao."),

                    ["leftTwips"] = Prop("integer", "Nova posicao horizontal em twips."),
                    ["topTwips"] = Prop("integer", "Nova posicao vertical em twips."),
                    ["widthTwips"] = Prop("integer", "Nova largura em twips."),
                    ["heightTwips"] = Prop("integer", "Nova altura em twips."),
                    ["leftMm"] = Prop("number", "Nova posicao horizontal em milimetros."),
                    ["topMm"] = Prop("number", "Nova posicao vertical em milimetros."),
                    ["widthMm"] = Prop("number", "Nova largura em milimetros."),
                    ["heightMm"] = Prop("number", "Nova altura em milimetros."),
                    ["leftCm"] = Prop("number", "Nova posicao horizontal em centimetros."),
                    ["topCm"] = Prop("number", "Nova posicao vertical em centimetros."),
                    ["widthCm"] = Prop("number", "Nova largura em centimetros."),
                    ["heightCm"] = Prop("number", "Nova altura em centimetros."),

                    ["newText"] = Prop("string", "Novo conteudo, apenas para objetos de texto (TextObject)."),
                    ["fontName"] = Prop("string", "Nome da fonte (ex.: 'Arial')."),
                    ["fontSize"] = Prop("number", "Tamanho da fonte em pontos."),
                    ["isBold"] = Prop("boolean", "Negrito."),
                    ["isItalic"] = Prop("boolean", "Italico."),
                    ["isUnderline"] = Prop("boolean", "Sublinhado."),
                    ["suppress"] = Prop("boolean", "Suprimir (ocultar) o objeto."),
                    ["hyperlinkFormula"] = Prop("string",
                        "Hyperlink do objeto. E uma FORMULA Crystal que retorna a URL, nao texto puro: " +
                        "para URL fixa use aspas simples ('http://servidor/pagina') ou passe a URL crua " +
                        "que ela e envolvida em aspas automaticamente (reportado na resposta). " +
                        "Expressoes como \"'http://x/?id=' + {con_nf.id}\" tambem valem. " +
                        "String vazia remove o link."),

                    ["createBackup"] = PropDefault("boolean", "Gravar copia .bak antes de salvar.", true),
                    ["dryRun"] = PropDefault("boolean", "Aplicar em memoria e reportar sem gravar.", false)
                },
                new JArray { "filePath", "objectName" }));

            tools.Add(Tool("crystal9_mcp_manage_link",
                "Lista, cria, remove e altera os LINKS (joins) entre tabelas do relatorio - a aba " +
                "Links do Database Expert. " +
                "Observacao do modelo RDC: TableLink nao tem setters, entao 'modify' e implementado " +
                "como remover + recriar; se a recriacao falhar, o link original e restaurado e nada " +
                "e gravado. Campos e joinType omitidos em 'modify' sao herdados do link atual. " +
                "add/delete/modify exigem a Report Creation API (keycode); 'list' nao exige nada.",
                new JObject
                {
                    ["filePath"] = Prop("string", "Caminho absoluto do arquivo .rpt."),
                    ["subreportName"] = Prop("string", SubreportHint),
                    ["action"] = PropDefault("string", "list | add | delete | modify", "list"),
                    ["linkIndex"] = Prop("integer",
                        "Indice do link (base 1), conforme 'index' retornado por list. " +
                        "Alternativa a sourceTable+targetTable em delete/modify."),
                    ["sourceTable"] = Prop("string", "Tabela de origem do join."),
                    ["targetTable"] = Prop("string", "Tabela de destino do join."),
                    ["sourceFields"] = new JObject
                    {
                        ["type"] = "array",
                        ["items"] = new JObject { ["type"] = "string" },
                        ["description"] = "Campos da origem. Aceita 'cod', 'gg_cap.cod' ou '{gg_cap.cod}'."
                    },
                    ["targetFields"] = new JObject
                    {
                        ["type"] = "array",
                        ["items"] = new JObject { ["type"] = "string" },
                        ["description"] = "Campos do destino, na mesma ordem dos de origem."
                    },
                    ["joinType"] = Prop("string",
                        "crJTEqual (padrao), crJTLeftOuter, crJTRightOutter, crJROuter, crJTGreaterThan, " +
                        "crJTLessThan, crJTGreaterOrEqual, crJTLessOrEqual, crJTNotEqual, crJTAdvance. " +
                        "Aceita a forma curta: Equal, LeftOuter..."),
                    ["createBackup"] = PropDefault("boolean", "Gravar copia .bak antes de salvar.", true),
                    ["dryRun"] = PropDefault("boolean", "Aplicar em memoria e reportar sem gravar.", false)
                },
                new JArray { "filePath" }));

            tools.Add(Tool("crystal9_mcp_export_preview_image",
                "Renderiza o relatorio para arquivo, dando feedback visual das alteracoes. " +
                "Formatos nativos do RDC 9: pdf (padrao), rtf, doc, xls, html, txt, csv, xml. " +
                "ATENCAO: o RDC 9 nao possui export de imagem; pedir 'png' gera o PDF e tenta converter " +
                "a pagina via Ghostscript ou pdftoppm, se instalados. " +
                "O export EXECUTA o relatorio de fato, entao exige acesso ao banco e parametros - " +
                "use 'logon' e 'parameters', ou um .rpt com dados salvos. " +
                "IMPORTANTE: sem 'recordSelectionFormula'/'parameters' o Crystal varre as tabelas " +
                "INTEIRAS (limitar a pagina 1 nao evita isso - o motor le tudo para paginar). " +
                "Em base de producao, sempre passe o mesmo filtro que a aplicacao usa.",
                new JObject
                {
                    ["filePath"] = Prop("string", "Caminho absoluto do arquivo .rpt."),
                    ["recordSelectionFormula"] = Prop("string",
                        "Filtro em sintaxe Crystal aplicado antes de executar, equivalente ao que a " +
                        "aplicacao injeta. Ex.: \"{con_nf.dt_emissao} in Date(2026,09,01) to Date(2026,09,11)\"."),
                    ["outputPath"] = Prop("string",
                        "Caminho de saida. Se omitido, grava em %TEMP%\\Crystal9Mcp."),
                    ["format"] = PropDefault("string",
                        "pdf | rtf | doc | xls | html | txt | csv | xml | png", "pdf"),
                    ["firstPage"] = PropDefault("integer", "Primeira pagina (1 = so a primeira).", 1),
                    ["lastPage"] = PropDefault("integer",
                        "Ultima pagina. Use 0 em firstPage e lastPage para exportar tudo.", 1),
                    ["parameters"] = new JObject
                    {
                        ["type"] = "object",
                        ["description"] = "Valores dos parametros do relatorio, no formato {\"NomeParam\": valor}.",
                        ["additionalProperties"] = true
                    },
                    ["logon"] = new JObject
                    {
                        ["type"] = "object",
                        ["description"] = "Credenciais aplicadas a todas as tabelas do relatorio.",
                        ["properties"] = new JObject
                        {
                            ["server"] = Prop("string", "Servidor / DSN."),
                            ["database"] = Prop("string", "Banco de dados."),
                            ["user"] = Prop("string", "Usuario."),
                            ["password"] = Prop("string", "Senha.")
                        }
                    }
                },
                new JArray { "filePath" }));

            return tools;
        }

        private static JObject Prop(string type, string description)
        {
            return new JObject { ["type"] = type, ["description"] = description };
        }

        private static JObject PropDefault(string type, string description, JToken def)
        {
            return new JObject { ["type"] = type, ["description"] = description, ["default"] = def };
        }

        private static JObject Tool(string name, string description, JObject properties, JArray required)
        {
            return new JObject
            {
                ["name"] = name,
                ["description"] = description,
                ["inputSchema"] = new JObject
                {
                    ["type"] = "object",
                    ["properties"] = properties,
                    ["required"] = required
                }
            };
        }

        // ------------------------------------------------------------ tools/call

        private JObject CallTool(JToken prms)
        {
            var p = prms as JObject;
            if (p == null || p["name"] == null)
                return ToolError("Chamada invalida: 'name' ausente em tools/call.", null);

            string name = p["name"].ToString();
            var args = p["arguments"] as JObject ?? new JObject();

            Log.Info("tools/call -> " + name);

            try
            {
                JObject payload;
                switch (name)
                {
                    case "crystal9_mcp_inspect_report":
                        payload = _crystal.InspectReport(
                            Str(args, "filePath"),
                            Str(args, "subreportName"),
                            Bool(args, "includeFields") ?? false,
                            Bool(args, "includeDatabase") ?? true);
                        break;

                    case "crystal9_mcp_manage_formula":
                        payload = _crystal.ManageFormula(
                            Str(args, "filePath"),
                            Str(args, "subreportName"),
                            Str(args, "action"),
                            Str(args, "formulaName"),
                            Str(args, "newFormulaText"),
                            Bool(args, "validate") ?? true,
                            Bool(args, "createBackup") ?? true,
                            Bool(args, "dryRun") ?? false);
                        break;

                    case "crystal9_mcp_manage_sql_expression":
                        payload = _crystal.ManageSqlExpression(
                            Str(args, "filePath"),
                            Str(args, "subreportName"),
                            Str(args, "action"),
                            Str(args, "expressionName"),
                            Str(args, "newExpressionText"),
                            Bool(args, "validate") ?? true,
                            Bool(args, "createBackup") ?? true,
                            Bool(args, "dryRun") ?? false);
                        break;

                    case "crystal9_mcp_manage_parameter":
                        payload = _crystal.ManageParameter(
                            Str(args, "filePath"),
                            Str(args, "subreportName"),
                            Str(args, "action"),
                            Str(args, "parameterName"),
                            Str(args, "valueType"),
                            Str(args, "prompt"),
                            StrArray(args, "defaultValues"),
                            Bool(args, "allowMultipleValues"),
                            Bool(args, "allowNull"),
                            Bool(args, "createBackup") ?? true,
                            Bool(args, "dryRun") ?? false);
                        break;

                    case "crystal9_mcp_manage_object":
                        payload = _crystal.ManageObject(
                            Str(args, "filePath"),
                            Str(args, "subreportName"),
                            Str(args, "action"),
                            Int(args, "sectionIndex"),
                            Str(args, "sectionName"),
                            Str(args, "objectName"),
                            Str(args, "objectType"),
                            Str(args, "text"),
                            Str(args, "fieldName"),
                            Str(args, "specialType"),
                            Str(args, "imagePath"),
                            Str(args, "subreportPath"),
                            Measure(args, "left"),
                            Measure(args, "top"),
                            Measure(args, "width"),
                            Measure(args, "height"),
                            Int(args, "endSectionIndex"),
                            Str(args, "endSectionName"),
                            Bool(args, "extendToBottomOfSection"),
                            Bool(args, "createBackup") ?? true,
                            Bool(args, "dryRun") ?? false);
                        break;

                    case "crystal9_mcp_manage_table":
                        payload = _crystal.ManageTable(new TableRequest
                        {
                            FilePath = Str(args, "filePath"),
                            SubreportName = Str(args, "subreportName"),
                            Action = Str(args, "action"),
                            TableIndex = Int(args, "tableIndex"),
                            TableName = Str(args, "tableName"),
                            Location = Str(args, "location"),
                            SubLocation = Str(args, "subLocation"),
                            Alias = Str(args, "alias"),
                            TemplateTable = Str(args, "templateTable"),
                            DllName = Str(args, "dllName"),
                            ConnectBufferString = Str(args, "connectBufferString"),
                            ServerName = Str(args, "serverName"),
                            DatabaseName = Str(args, "databaseName"),
                            UserId = Str(args, "userId"),
                            Password = Str(args, "password"),
                            AllTables = Bool(args, "allTables") ?? false,
                            IncludeFields = Bool(args, "includeFields") ?? false,
                            CreateBackup = Bool(args, "createBackup") ?? true,
                            DryRun = Bool(args, "dryRun") ?? false
                        });
                        break;

                    case "crystal9_mcp_manage_section":
                        payload = _crystal.ManageSection(
                            Str(args, "filePath"),
                            Str(args, "subreportName"),
                            Str(args, "action"),
                            Int(args, "sectionIndex"),
                            Str(args, "sectionName"),
                            Measure(args, "sectionHeight"),
                            Bool(args, "suppress"),
                            Bool(args, "newPageBefore"),
                            Bool(args, "newPageAfter"),
                            Bool(args, "keepTogether"),
                            Bool(args, "createBackup") ?? true,
                            Bool(args, "dryRun") ?? false);
                        break;

                    case "crystal9_mcp_manage_group":
                        payload = _crystal.ManageGroup(
                            Str(args, "filePath"),
                            Str(args, "subreportName"),
                            Str(args, "action"),
                            Int(args, "groupNumber"),
                            Str(args, "fieldName"),
                            Str(args, "sortDirection"),
                            Str(args, "groupCondition"),
                            Bool(args, "createBackup") ?? true,
                            Bool(args, "dryRun") ?? false);
                        break;

                    case "crystal9_mcp_update_report_settings":
                        payload = _crystal.UpdateReportSettings(
                            Str(args, "filePath"),
                            Str(args, "subreportName"),
                            Str(args, "title"),
                            Str(args, "author"),
                            Str(args, "subject"),
                            Str(args, "comments"),
                            Str(args, "recordSelectionFormula"),
                            Str(args, "groupSelectionFormula"),
                            Str(args, "paperSize"),
                            Str(args, "paperOrientation"),
                            Measure(args, "marginLeft"),
                            Measure(args, "marginRight"),
                            Measure(args, "marginTop"),
                            Measure(args, "marginBottom"),
                            Bool(args, "createBackup") ?? true,
                            Bool(args, "dryRun") ?? false);
                        break;

                    case "crystal9_mcp_update_visual_object":
                        payload = _crystal.UpdateVisualObject(BuildVisualRequest(args));
                        break;

                    case "crystal9_mcp_manage_link":
                        payload = _crystal.ManageLink(
                            Str(args, "filePath"),
                            Str(args, "subreportName"),
                            Str(args, "action"),
                            Int(args, "linkIndex"),
                            Str(args, "sourceTable"),
                            Str(args, "targetTable"),
                            StrArray(args, "sourceFields"),
                            StrArray(args, "targetFields"),
                            Str(args, "joinType"),
                            Bool(args, "createBackup") ?? true,
                            Bool(args, "dryRun") ?? false);
                        break;

                    case "crystal9_mcp_export_preview_image":
                        payload = _crystal.ExportPreview(
                            Str(args, "filePath"),
                            Str(args, "outputPath"),
                            Str(args, "format"),
                            Int(args, "firstPage") ?? 1,
                            Int(args, "lastPage") ?? 1,
                            args["parameters"] as JObject,
                            BuildLogon(args["logon"] as JObject),
                            Str(args, "recordSelectionFormula"));
                        break;

                    default:
                        return ToolError("Tool desconhecida: " + name, null);
                }

                return ToolSuccess(payload);
            }
            catch (CrystalException ex)
            {
                Log.Error(name + ": " + ex.Message);
                return ToolError(ex.Message, ex.Hint);
            }
            catch (Exception ex)
            {
                Log.Exception(name, ex);
                return ToolError(ex.GetType().Name + ": " + ex.Message, null);
            }
        }

        /// <summary>Le uma medida aceitando os sufixos Twips, Mm e Cm (nesta ordem de precedencia).</summary>
        private static int? Measure(JObject args, string baseName)
        {
            int? twips = Int(args, baseName + "Twips");
            if (twips.HasValue) return twips;

            double? mm = Dbl(args, baseName + "Mm");
            if (mm.HasValue) return Units.FromMm(mm.Value);

            double? cm = Dbl(args, baseName + "Cm");
            if (cm.HasValue) return Units.FromCm(cm.Value);

            return null;
        }

        private static VisualUpdateRequest BuildVisualRequest(JObject args)
        {
            return new VisualUpdateRequest
            {
                FilePath = Str(args, "filePath"),
                SectionIndex = Int(args, "sectionIndex"),
                SectionName = Str(args, "sectionName"),
                ObjectName = Str(args, "objectName"),
                SubreportName = Str(args, "subreportName"),
                Left = Measure(args, "left"),
                Top = Measure(args, "top"),
                Width = Measure(args, "width"),
                Height = Measure(args, "height"),
                NewText = Str(args, "newText"),
                FontName = Str(args, "fontName"),
                FontSize = Dbl(args, "fontSize"),
                IsBold = Bool(args, "isBold"),
                IsItalic = Bool(args, "isItalic"),
                IsUnderline = Bool(args, "isUnderline"),
                Suppress = Bool(args, "suppress"),
                HyperlinkFormula = Str(args, "hyperlinkFormula"),
                CreateBackup = Bool(args, "createBackup") ?? true,
                DryRun = Bool(args, "dryRun") ?? false
            };
        }

        private static LogonInfo BuildLogon(JObject j)
        {
            if (j == null) return null;
            return new LogonInfo
            {
                Server = Str(j, "server"),
                Database = Str(j, "database"),
                User = Str(j, "user"),
                Password = Str(j, "password")
            };
        }

        // ---------------------------------------------------------- args helpers

        private static string Str(JObject o, string key)
        {
            JToken t = o[key];
            if (t == null || t.Type == JTokenType.Null) return null;
            return t.ToString();
        }

        private static int? Int(JObject o, string key)
        {
            JToken t = o[key];
            if (t == null || t.Type == JTokenType.Null) return null;
            int v;
            if (t.Type == JTokenType.Integer || t.Type == JTokenType.Float) return (int)Math.Round(t.Value<double>());
            if (int.TryParse(t.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) return v;
            return null;
        }

        private static double? Dbl(JObject o, string key)
        {
            JToken t = o[key];
            if (t == null || t.Type == JTokenType.Null) return null;
            double v;
            if (t.Type == JTokenType.Integer || t.Type == JTokenType.Float) return t.Value<double>();
            if (double.TryParse(t.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return v;
            return null;
        }

        /// <summary>Le um array de strings, tolerando um valor escalar ou lista separada por virgula.</summary>
        private static string[] StrArray(JObject o, string key)
        {
            JToken t = o[key];
            if (t == null || t.Type == JTokenType.Null) return null;

            if (t.Type == JTokenType.Array)
            {
                var lista = new List<string>();
                foreach (JToken item in (JArray)t)
                {
                    if (item == null || item.Type == JTokenType.Null) continue;
                    string s = item.ToString().Trim();
                    if (s.Length > 0) lista.Add(s);
                }
                return lista.ToArray();
            }

            string raw = t.ToString().Trim();
            if (raw.Length == 0) return null;
            return raw.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
        }

        private static bool? Bool(JObject o, string key)
        {
            JToken t = o[key];
            if (t == null || t.Type == JTokenType.Null) return null;
            if (t.Type == JTokenType.Boolean) return t.Value<bool>();
            bool v;
            if (bool.TryParse(t.ToString(), out v)) return v;
            return null;
        }

        // --------------------------------------------------------- tool results

        private static JObject ToolSuccess(JObject payload)
        {
            return new JObject
            {
                ["content"] = new JArray
                {
                    new JObject
                    {
                        ["type"] = "text",
                        ["text"] = payload.ToString(Formatting.Indented)
                    }
                },
                ["isError"] = false
            };
        }

        private static JObject ToolError(string message, string hint)
        {
            string text = "ERRO: " + message;
            if (!string.IsNullOrEmpty(hint)) text += Environment.NewLine + "Sugestao: " + hint;

            return new JObject
            {
                ["content"] = new JArray
                {
                    new JObject { ["type"] = "text", ["text"] = text }
                },
                ["isError"] = true
            };
        }
    }
}
