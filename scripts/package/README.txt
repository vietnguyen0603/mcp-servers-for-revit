Revit MCP - install package
===========================

1. Close Revit.
2. Unzip this folder anywhere and double-click Install.cmd.
   It installs for every Revit version in the package found on this PC.
   To pick versions: powershell -ExecutionPolicy Bypass -File install.ps1 -Years 2025,2026
3. Start Revit. If asked about an unknown add-in, click "Always Load".
4. Restart Claude Code / Claude Desktop. The server is registered as "revit".

What goes where
  Plugin + commands : %AppData%\Autodesk\Revit\Addins\<year>\revit_mcp_plugin
  MCP server        : %LocalAppData%\revit-mcp\revit-mcp.exe (no Node.js needed)

Other MCP clients: add a stdio server whose command is
  %LocalAppData%\revit-mcp\revit-mcp.exe

Running the installer again upgrades in place and keeps commands you disabled
in the Revit Settings dialog.

Build info: see version.txt
