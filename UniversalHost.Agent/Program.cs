using System.Globalization;
using System.Reflection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using UniversalHost.Agent;
using UniversalHost.Localization;

if (args is [])
{
    LanguageCatalog.Select(null, CultureInfo.CurrentUICulture);
    Console.WriteLine(Strings.AgentManualLaunch);
    if (!Console.IsInputRedirected)
    {
        Console.WriteLine(Strings.PressAnyKeyToExit);
        Console.ReadKey(intercept: true);
    }
    return 0;
}

if (args is not ["--stdio"])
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
