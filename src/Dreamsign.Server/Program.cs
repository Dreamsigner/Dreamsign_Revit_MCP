using System.Text.Json;
using Dreamsign.Contracts;

namespace Dreamsign.Server;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            var options = CommandOptions.Parse(args);
            if (options.Command == "help")
            {
                Console.WriteLine(Help);
                return 0;
            }
            return await Commands.RunAsync(options, new StateStore(options.DataDirectory));
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException or JsonException or System.Xml.XmlException)
        {
            Console.Error.WriteLine(e.Message);
            return 2;
        }
    }

    public const string Help = """
        Dreamsign Revit Code Mode 0.7.0 — C# / .NET 10 / Revit 2027
        run         FILE.csx [--preview | --apply PLAN_ID] [--max-output 256..100000] [--data-dir DIR]
                                                     Run, preview or apply a C# script in Revit
        status      [--data-dir DIR]                 Target, revision and document token
        api         [WORD]                           Print script helper signatures
        install-skill [--client Claude|Codex|All] [--skills-dir ABSOLUTE_DIR]
                                                     Install the assistant skill (default All)
        configure   --document TITLE --path ABSOLUTE_REVIT_PATH [--pid PID] [--data-dir DIR]
        doctor      [--data-dir DIR]                 Read-only target/bridge check
        install     [--plugin-dir DIR] [--replace-existing] [--data-dir DIR]
        uninstall   [--data-dir DIR]                 Remove only this manifest
        migrate-user [--data-dir DIR]                Back up and remove this user's legacy override; never run elevated
        help, --help

        Default command: help.
        Data: --data-dir, DREAMSIGN_MCP_DATA_DIR, or LOCALAPPDATA/DreamsignRevitMCP.
        install never closes or restarts Revit. Keep the distribution in a stable folder.
        """;
}
