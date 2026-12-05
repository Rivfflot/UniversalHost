using System.Reflection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using UniversalHost.Agent;

if (args is not ([] or ["--stdio"]))
{
    Console.Error.WriteLine("Usage: UniversalHost.Agent --stdio");
    return 2;
}
using var connection = new DesktopConnection();
var tools = new DesktopTools(connection);
var options = new McpServerOptions
{
    ServerInfo = new Implementation { Name = "UniversalHost", Version = "1.0" },
    ToolCollection = []
};
foreach (var method in typeof(DesktopTools).GetMethods().Where(m => m.IsDefined(typeof(McpServerToolAttribute))))
    options.ToolCollection.Add(McpServerTool.Create(method, tools));

await using var server = McpServer.Create(new StdioServerTransport("UniversalHost"), options);
await server.RunAsync();
return 0;
