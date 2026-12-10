using System.Text;
using System.Text.Json.Nodes;

namespace Dreamsign.Contracts;

public static class AtomicFile
{
    public static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, text, new UTF8Encoding(false));
            if (OperatingSystem.IsWindows() && File.Exists(path))
                System.IO.FileSystemAclExtensions.SetAccessControl(new FileInfo(temporary), System.IO.FileSystemAclExtensions.GetAccessControl(new FileInfo(path)));
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}

public static class LocalSettings
{
    public static string DefaultDirectory => Environment.GetEnvironmentVariable("DREAMSIGN_MCP_DATA_DIR") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DreamsignRevitMCP");
    public static string? InstalledServer(string dataDirectory) => InstalledServer(dataDirectory, MachineServer());
    public static string? InstalledServer(string dataDirectory, string? machineServer) =>
        ValidServer(machineServer) ? machineServer : UserInstalledServer(dataDirectory);
    public static string? MachineServer()
    {
        if (!OperatingSystem.IsWindows())
            return null;
        using var machine = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64);
        using var key = machine.OpenSubKey(@"SOFTWARE\Dreamsigner\RevitMCP");
        var executable = key?.GetValue("Server") as string;
        return ValidServer(executable) ? executable : null;
    }
    public static string? UserInstalledServer(string dataDirectory)
    {
        var path = Path.Combine(dataDirectory, "installation.json");
        if (!File.Exists(path))
            return null;
        var executable = JsonNode.Parse(File.ReadAllText(path))?["executable"]?.ToString();
        return ValidServer(executable) ? executable : null;
    }
    private static bool ValidServer(string? executable) => executable is not null && Path.IsPathFullyQualified(executable)
        && Path.GetFileName(executable) == "Dreamsign.Revit.Mcp.exe" && File.Exists(executable);
}
