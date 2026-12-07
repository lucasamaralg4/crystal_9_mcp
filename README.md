# Crystal9Mcp — Crystal Reports 9 MCP Server

A **Model Context Protocol (MCP)** server over **STDIO / JSON-RPC 2.0** for inspecting, editing, automating, and exporting legacy **Crystal Reports 9 (`.rpt`)** files through the native **Report Designer Component (RDC / COM)** runtime (`craxdrt9.dll` / `craxddrt9.dll`).

Designed for AI coding assistants and MCP clients (such as **Claude Desktop**, **Claude Code**, **Cursor**, **Antigravity**, and other JSON-RPC MCP hosts) that need deterministic, programmatic control over Crystal Reports 9 layouts, formulas, SQL expressions, parameters, tables, joins, sections, groups, subreports, and preview exports.

## Key Features

- **Full `.rpt` Inspection**: Reads formulas, SQL expressions, parameters, database tables/connections, generated SQL, subreports, sections, and visual objects (with coordinates in both `twips` and `mm`/`cm`).
- **Safe Report Editing**: Modifies formulas, SQL expressions, parameters, visual objects, sections, groups, tables, table links (joins), and page/report settings — with automatic `.bak` backups and `dryRun` support.
- **Native Syntax Validation**: Validates Crystal formulas and SQL expressions against the Crystal Reports 9 engine before saving to disk.
- **Subreport Support**: All inspection and editing tools work seamlessly on both the main report and embedded subreports.
- **Preview Export**: Exports report previews (e.g., PDF/image) with optional parameters, database logon credentials, and record selection formulas.
- **Deterministic COM Lifecycle**: Runs in an `[STAThread]` **x86 (32-bit)** process with explicit RCW tracking and LIFO release (`ComScope`) to prevent `.rpt` file locks.

## Project Structure

```text
.
├── Crystal9Mcp.sln                 # Visual Studio / dotnet solution
├── lib/                            # Pre-generated x86 COM Interop assemblies (TlbImp)
│   ├── Interop.CRAXDRT.dll
│   └── stdole.dll
├── tools/
│   └── regen-interop.ps1           # PowerShell script to regenerate COM Interop DLLs
└── src/
    └── Crystal9Mcp/
        ├── Crystal9Mcp.csproj      # .NET Framework 4.8 project (strictly x86)
        ├── Program.cs              # Entry point ([STAThread]), CLI flags, and STDIO loop
        ├── Crystal/                # RDC 9 COM wrapper, ComScope, licensing, units, and services
        ├── Logging/                # Diagnostic logging (strictly stderr)
        └── Mcp/                    # JSON-RPC 2.0 protocol handler and MCP tool registry
```

## Prerequisites

- **Windows** with **Crystal Reports 9 RDC (32-bit)** installed and COM-registered (`craxdrt9.dll`).
- **.NET SDK** for building (`net48` via `Microsoft.NETFramework.ReferenceAssemblies.net48`).
- **Strictly x86 (32-bit)**: Crystal Reports 9 RDC is an in-process 32-bit COM server. Running as x64 fails with `REGDB_E_CLASSNOTREG (0x80040154)`.

## Build

```powershell
# Default build (CRAXDRT / craxdrt9.dll)
dotnet build Crystal9Mcp.sln -c Release

# Alternative build using CRAXDDRT (craxddrt9.dll - Design & Runtime)
dotnet build Crystal9Mcp.sln -c Release -p:CrystalLib=CRAXDDRT
```

The compiled binary is output to `src\Crystal9Mcp\bin\Release\Crystal9Mcp.exe`.

Verify the runtime environment (bitness, STA apartment, TypeLib, and RCAPI license status):

```powershell
.\src\Crystal9Mcp\bin\Release\Crystal9Mcp.exe --info
```

To regenerate the COM Interop assemblies from the locally installed Crystal Reports 9 TypeLibs:

```powershell
.\tools\regen-interop.ps1
```

## Environment Variables

| Variable | Description |
| --- | --- |
| `CRYSTAL9MCP_VERBOSE=1` | Enables verbose diagnostic logs and stack traces on `stderr` |
| `CRYSTAL9MCP_KEYCODE` | Crystal Reports 9 Report Creation API (RCAPI) license keycode required for add/delete operations |

*(For backward compatibility, `CRYSTALMCP_VERBOSE` and `CRYSTALMCP_KEYCODE` are still accepted as fallbacks.)*

## MCP Client Configuration

Example configuration for Claude Desktop, Claude Code, Cursor, or any STDIO-based MCP client:

```json
{
  "mcpServers": {
    "crystal9-mcp": {
      "command": "D:\\Work\\g4_claude_crystal_reports_9_mcp\\src\\Crystal9Mcp\\bin\\Release\\Crystal9Mcp.exe",
      "args": [],
      "env": {
        "CRYSTAL9MCP_VERBOSE": "0"
      }
    }
  }
}
```

## Available MCP Tools (`crystal9-mcp`)

| Tool | Description |
| --- | --- |
| `crystal9_mcp_inspect_report` | Full read-only inspection of a `.rpt` file: formulas, SQL expressions, parameters, database tables/SQL, subreports, sections, and visual objects. |
| `crystal9_mcp_manage_formula` | List, add, modify, and delete report formulas with native Crystal syntax validation. |
| `crystal9_mcp_manage_sql_expression` | List, add, modify, and delete database SQL expressions. |
| `crystal9_mcp_manage_parameter` | List, add, modify, and delete report parameters (type, prompt, default values, multi-value, nullable). |
| `crystal9_mcp_manage_object` | List, add, and delete visual objects in a section (text, line, box, data field, special field, picture, subreport). |
| `crystal9_mcp_update_visual_object` | Update position (`twips`/`mm`/`cm`), size, text, font, suppression, and hyperlink formula of an existing object. |
| `crystal9_mcp_manage_table` | List, add, update location/connection (`SetTableLocation`), and remove database tables. |
| `crystal9_mcp_manage_link` | List, add, and delete table links (SQL joins). |
| `crystal9_mcp_manage_section` | List and configure report sections (height, suppress, page breaks, keep together). |
| `crystal9_mcp_manage_group` | List, add, modify, and delete report groups and sort order. |
| `crystal9_mcp_update_report_settings` | Update report metadata, record/group selection formulas, paper size, orientation, and margins. |
| `crystal9_mcp_export_preview_image` | Export report previews with optional parameters, logon info, and record selection filter. |

## Keywords

`crystal-reports` `crystal-reports-9` `crystal9` `mcp` `mcp-server` `model-context-protocol` `rpt` `rpt-editor` `rdc` `craxdrt` `craxdrt9` `craxddrt9` `com-interop` `dotnet-framework` `net48` `x86` `csharp` `json-rpc` `stdio` `report-automation` `legacy-reporting` `claude-mcp` `ai-agent-tools`
