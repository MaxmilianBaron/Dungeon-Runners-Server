using System;
using System.Diagnostics;
using System.IO;

static class Launcher
{
    static int Main()
    {
        string root = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        string project = Path.Combine(root, "DungeonRunnersServer.csproj");
        string buildDir = Path.Combine(Path.GetDirectoryName(root) ?? root, "Temp", "build-launcher");
        string outDir = Path.Combine(buildDir, "publish");
        string artifactsDir = Path.Combine(buildDir, "artifacts");

        string localSdk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "Dotnet-11-x64", "dotnet.exe");
        string dotnet = File.Exists(localSdk) ? localSdk : "dotnet";
        int rc = Run(root, dotnet, "publish \"" + project + "\" -c Release -r win-x64 --self-contained true -p:UseSharedCompilation=false -p:PublishSingleFile=true -p:AssemblyName=Server --artifacts-path \"" + artifactsDir + "\" -o \"" + outDir + "\" -nologo");
        if (rc != 0)
        {
            Console.WriteLine("Build failed (exit " + rc + ").");
            Pause();
            return rc;
        }

        try
        {
            File.Copy(Path.Combine(outDir, "Server.exe"), Path.Combine(root, "Server.exe"), true);
            Console.WriteLine("Server.exe rebuilt in \"" + root + "\".");
        }
        catch (Exception e)
        {
            Console.WriteLine("Could not replace Server.exe: " + e.Message);
            Console.WriteLine("Stop a running Server.exe first, then rebuild.");
            rc = 1;
        }
        Pause();
        return rc;
    }

    static int Run(string workingDir, string file, string args)
    {
        var psi = new ProcessStartInfo(file, args) { UseShellExecute = false, WorkingDirectory = workingDir };
        using var process = Process.Start(psi);
        process.WaitForExit();
        return process.ExitCode;
    }

    static void Pause()
    {
        if (Console.IsInputRedirected) return;
        Console.WriteLine("Press any key to close...");
        Console.ReadKey(true);
    }
}
