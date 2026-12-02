using System.Security.Cryptography;
using System.Text;

namespace Launcher;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.FirstOrDefault() == "--apply")
            return UpdateInstaller.Apply(args);

        var testRun = ReleaseFeed.CanVerify && args.Contains("--test-run");
        var updated = args.FirstOrDefault() == "--updated";
        try
        {
            if (updated && (args.Length < 3 || !Guid.TryParseExact(args[1], "N", out _) ||
                args[2] != ReleaseFeed.Installed.ToString()))
                return 2;

            if (ReleaseFeed.Configured && !testRun && !ReleaseFeed.IsTest && !updated && InstallIfNeeded())
                return 0;

            var identity = Convert.ToHexString(SHA256.HashData(
                Encoding.UTF8.GetBytes(UpdateInstaller.Executable.ToUpperInvariant())));
            using var instance = new Mutex(true, $@"Local\FastFoodTrainer-{identity}", out var created);
            if (!created)
                return 4;

            UpdateInstaller.ClearCompletedStages();
            ApplicationConfiguration.Initialize();
            using var main = new LauncherWindow(
                updated ? Guid.ParseExact(args[1], "N") : null, args.Contains("--no-update"), testRun);
            Application.Run(main);
            return 0;
        }
        catch (Exception ex)
        {
            UpdateInstaller.Log(UpdateInstaller.DirectoryPath, ex.Message);
            if (!testRun && !updated)
                MessageBox.Show(ex.Message, "Fast Food Trainer", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    private static bool InstallIfNeeded()
    {
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FastFoodTrainer");
        var target = Path.Combine(directory, ReleaseFeed.Asset);
        if (string.Equals(UpdateInstaller.Executable, target, StringComparison.OrdinalIgnoreCase))
            return false;

        Directory.CreateDirectory(directory);
        var staging = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".installing");
        if (!File.Exists(target))
        {
            try
            {
                File.Copy(UpdateInstaller.Executable, staging);
                try { File.Move(staging, target); }
                catch (IOException) when (File.Exists(target)) { }
            }
            finally { File.Delete(staging); }
        }

        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType is not null)
        {
            dynamic shell = Activator.CreateInstance(shellType)!;
            var shortcutPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                "Fast Food Trainer.lnk");
            dynamic shortcut = shell.CreateShortcut(shortcutPath);
            shortcut.TargetPath = target;
            shortcut.WorkingDirectory = directory;
            shortcut.Save();
        }
        using var installed = UpdateInstaller.Start(target, []);
        return true;
    }
}
