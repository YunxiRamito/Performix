using System;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PreySense.Core.Mcp;

namespace Performix.Mcp;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        Console.InputEncoding = utf8NoBom;
        Console.OutputEncoding = utf8NoBom;

        string version = GetServerVersion();
        string pipeName = PerformixMcpProtocol.PipeName;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg is "--version" or "-v")
            {
                Console.Out.WriteLine(version);
                return 0;
            }

            if (arg == "--pipe")
            {
                if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]))
                {
                    Console.Error.WriteLine("Error: --pipe requires a non-empty pipe name.");
                    return 2;
                }
                pipeName = args[++i].Trim();
                continue;
            }

            if (arg.StartsWith("--pipe=", StringComparison.Ordinal))
            {
                string value = arg["--pipe=".Length..].Trim();
                if (string.IsNullOrWhiteSpace(value))
                {
                    Console.Error.WriteLine("Error: --pipe requires a non-empty pipe name.");
                    return 2;
                }
                pipeName = value;
                continue;
            }

            Console.Error.WriteLine($"Unknown argument: {arg}");
            return 2;
        }

        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };
        Console.CancelKeyPress += onCancel;

        try
        {
            var bridge = new NamedPipePerformixBridgeClient(pipeName);
            var server = new McpStdioServer(Console.In, Console.Out, bridge, version, Console.Error);
            await server.RunAsync(cts.Token).ConfigureAwait(false);
            return 0;
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[PerformixMcp] Fatal error: {ex.Message}");
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    private static string GetServerVersion()
    {
        try
        {
            string? info = typeof(Program).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                ?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(info))
            {
                int plus = info.IndexOf('+');
                return plus > 0 ? info[..plus] : info;
            }
        }
        catch
        {
            // Fall through to AssemblyVersion.
        }

        return typeof(Program).Assembly.GetName().Version?.ToString() ?? "0.0.0";
    }
}
