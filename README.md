# Sendify Tracking MCP

## 1) Set up the environment
Prerequisites:
- .NET SDK 10.0 or newer
- Playwright browser binaries for Chromium (used by the tracking fetch service)

### Install .NET SDK
Install from Microsoft docs (choose your OS and install the latest .NET SDK):
- https://learn.microsoft.com/dotnet/core/install/

Verify installation:

```bash
dotnet --version
```

### Install Playwright browser binaries
After the first successful build, install Playwright browsers using one of these options.

Option A (`pwsh`):

```bash
pwsh Sendify.Tracking/bin/Debug/net10.0/playwright.ps1 install
```

Option B (without `pwsh`, using .NET tool):

```bash
dotnet tool install --global Microsoft.Playwright.CLI
playwright install chromium
```

Notes:
- If `Sendify.Tracking/bin/Debug/net10.0/playwright.ps1` does not exist yet, run section 2 first and retry.

## 2) Build and install dependencies
Restore/build all projects:

```bash
dotnet build SendifyMain.slnx
```

This command restores NuGet dependencies automatically and builds the solution.

## 3) Run the MCP server
Start the server:

```bash
dotnet run --project Sendify.McpServer
```

Endpoints:
- MCP endpoint: `/mcp`
- Debug endpoint: `GET /debug/fetch/{referenceNumber}`

Pin a port explicitly (recommended so examples are stable):

```bash
dotnet run --project Sendify.McpServer --urls http://127.0.0.1:5088
```

## 4) Use the MCP server
The MCP is intended to be called by an AI client (for example Codex/Claude Desktop) through the MCP endpoint.

### Step 1: run the MCP server
Start and keep it running:

```bash
dotnet run --project Sendify.McpServer --urls http://127.0.0.1:5088
```

### Step 2: configure your AI client MCP connection
Set the MCP server URL to:
- `http://127.0.0.1:5088/mcp`

Codex (through the local config file):
1. Open `~/.codex/config.toml`.
2. Add:

```toml
[mcp_servers.sendify-local]
url = "http://127.0.0.1:5088/mcp"

[mcp_servers.sendify-local.tools.get_db_schenker_tracking]
approval_mode = "approve"
```

3. Start Codex so it loads with the MCP servers.

Claude (MCP client):
1. Add a remote MCP server entry named `sendify-local`.
2. Set URL to `http://127.0.0.1:5088/mcp`.
3. Restart the client/session and verify `GetDbSchenkerTracking` appears in available tools.

Note:
- Claude MCP setup location differs by client version (Desktop vs Code vs hosted environments), but the server URL and tool name remain the same.

### Step 3: invoke the tool in the AI client
Use a normal natural-language prompt. Examples:
- `Track shipment 1806290829 and return sender, receiver, package details, shipment history, and package events.`
- `Get DB Schenker tracking for VAN5022058 and display the full result.`
- `Fetch tracking for 1806290829 and summarize latest status per package.`
