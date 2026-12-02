using System.Diagnostics;
using System.Security.Cryptography;

namespace Launcher;

internal static class UpdateInstaller
{
    private const string StagePrefix = ".trainer-update-";
    private const string Candidate = "candidate.exe";
    private const string Backup = "previous.exe";
    private const string Helper = "apply.exe";
    internal static readonly string Executable = Environment.ProcessPath!;
    internal static readonly string DirectoryPath = Path.GetDirectoryName(Executable)!;

    internal static async Task PrepareAsync(ReleaseFeed feed, ReleasePackage release, bool testRun,
        CancellationToken cancellation)
    {
        var id = Guid.NewGuid().ToString("N");
        var stage = Directory.CreateDirectory(Path.Combine(DirectoryPath, StagePrefix + id)).FullName;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromMinutes(8));
            await feed.DownloadAsync(release, Path.Combine(stage, Candidate), timeout.Token);
            cancellation.ThrowIfCancellationRequested();
            File.Copy(Executable, Path.Combine(stage, Helper));

            var args = new List<string>
            {
                "--apply", Executable, Environment.ProcessId.ToString(), release.Version.ToString(),
                Convert.ToHexString(release.Hash)
            };
            if (testRun)
                args.Add("--test-run");
            using var helper = Start(Path.Combine(stage, Helper), args);
        }
        catch
        {
            CleanupStage(stage);
            throw;
        }
    }

    internal static int Apply(string[] args)
    {
        if (args.Length is not (5 or 6) || !int.TryParse(args[2], out var parentId) ||
            !Version.TryParse(args[3], out var expectedVersion) || expectedVersion <= ReleaseFeed.Installed ||
            Path.GetFileName(Executable) != Helper ||
            !Path.GetFileName(DirectoryPath).StartsWith(StagePrefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(Path.GetFileName(DirectoryPath)[StagePrefix.Length..], "N", out var id))
            return 2;

        var target = Path.GetFullPath(args[1]);
        var root = Path.GetDirectoryName(DirectoryPath)!;
        if (!string.Equals(Path.GetDirectoryName(target), root, StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(target) != ReleaseFeed.Asset)
            return 2;

        var candidate = Path.Combine(DirectoryPath, Candidate);
        var backup = Path.Combine(DirectoryPath, Backup);
        var swapped = false;
        var parentExited = false;
        Process? installed = null;
        var testRun = ReleaseFeed.CanVerify && args.Length == 6 && args[5] == "--test-run";
        try
        {
            Process? parent;
            try { parent = Process.GetProcessById(parentId); }
            catch (ArgumentException) { parent = null; }
            using (parent)
            {
                if (parent is not null && !parent.WaitForExit(20_000))
                    throw new TimeoutException("L’ancienne instance est encore ouverte.");
            }
            parentExited = true;

            using (var stream = File.OpenRead(candidate))
            {
                var hash = SHA256.HashData(stream);
                if (!CryptographicOperations.FixedTimeEquals(hash, Convert.FromHexString(args[4])))
                    throw new InvalidDataException("Le fichier préparé a changé depuis sa vérification.");
            }

            using var ready = new EventWaitHandle(false, EventResetMode.AutoReset, ReadyEvent(id));
            File.Replace(candidate, target, backup, ignoreMetadataErrors: false);
            swapped = true;
            var launch = new List<string> { "--updated", id.ToString("N"), expectedVersion.ToString() };
            if (testRun)
                launch.Add("--test-run");
            installed = Start(target, launch);
            var wait = Stopwatch.StartNew();
            while (wait.Elapsed < TimeSpan.FromSeconds(35))
            {
                if (ready.WaitOne(200))
                {
                    Log(root, $"Installée {expectedVersion} au même chemin après démarrage.");
                    try { File.Delete(backup); }
                    catch (IOException ex) { Log(root, $"Ancienne copie conservée. {ex.Message}"); }
                    catch (UnauthorizedAccessException ex) { Log(root, $"Ancienne copie conservée. {ex.Message}"); }
                    return 0;
                }
                if (installed.HasExited)
                    break;
            }
            throw new InvalidOperationException("La nouvelle version n’a pas confirmé le démarrage.");
        }
        catch (Exception ex)
        {
            Log(root, $"Échec de la mise à jour {expectedVersion}. {ex.Message}");
            try
            {
                if (swapped)
                {
                    if (installed is not null && !installed.HasExited)
                    {
                        installed.Kill();
                        if (!installed.WaitForExit(10_000))
                            throw new TimeoutException("La nouvelle instance ne s’est pas arrêtée.");
                    }
                    File.Replace(backup, target, null);
                    Log(root, $"Version restaurée {ReleaseFeed.Installed}.");
                }
                if (parentExited)
                {
                    var restart = testRun ? new[] { "--no-update", "--test-run" } : ["--no-update"];
                    using var restarted = Start(target, restart);
                }
            }
            catch (Exception recovery)
            {
                Log(root, $"Restauration impossible. {recovery.Message}");
                return 3;
            }
            return 1;
        }
        finally
        {
            installed?.Dispose();
            if (!File.Exists(backup))
                CleanupStage(DirectoryPath);
        }
    }

    internal static void ConfirmLaunch(Guid id)
    {
        using var ready = EventWaitHandle.OpenExisting(ReadyEvent(id));
        ready.Set();
    }

    internal static Process Start(string path, IEnumerable<string> args)
    {
        var start = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(path)!
        };
        foreach (var argument in args)
            start.ArgumentList.Add(argument);
        return Process.Start(start) ?? throw new InvalidOperationException("Impossible de démarrer le launcher.");
    }

    private static string ReadyEvent(Guid id) => $@"Local\FastFoodTrainer-Ready-{id:N}";

    internal static void ClearCompletedStages()
    {
        try
        {
            foreach (var stage in Directory.EnumerateDirectories(DirectoryPath, StagePrefix + "*"))
            {
                if (Guid.TryParseExact(Path.GetFileName(stage)[StagePrefix.Length..], "N", out _) &&
                    !File.Exists(Path.Combine(stage, Backup)) &&
                    Directory.GetCreationTimeUtc(stage) < DateTime.UtcNow.AddMinutes(-10))
                    CleanupStage(stage);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void CleanupStage(string stage)
    {
        try
        {
            File.Delete(Path.Combine(stage, Candidate));
            File.Delete(Path.Combine(stage, Helper));
            Directory.Delete(stage);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal static void Log(string root, string message)
    {
        try
        {
            var path = Path.Combine(root, "launcher.log");
            if (new FileInfo(path) is { Exists: true, Length: > 512_000 })
                File.Move(path, path + ".previous", overwrite: true);
            File.AppendAllText(path, $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
