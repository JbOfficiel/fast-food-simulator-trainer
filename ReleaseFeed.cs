using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Launcher;

internal sealed record ReleasePackage(Version Version, Uri Url, long Size, byte[] Hash);

internal sealed class ReleaseFeed : IDisposable
{
    internal const string Asset = "FastFoodTrainer.exe";
    private const long MaximumSize = 250 * 1024 * 1024;
    internal static readonly Version Installed = Version.Parse(
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
            .InformationalVersion.Split('+')[0]);
    private static readonly Dictionary<string, string?> Metadata = Assembly.GetExecutingAssembly()
        .GetCustomAttributes<AssemblyMetadataAttribute>().ToDictionary(item => item.Key, item => item.Value);
    internal static readonly string Repository = ReadMetadata("ReleaseRepository");
    private static readonly string TestEndpoint = ReadMetadata("TestReleaseEndpoint");
    internal static bool IsTest => TestEndpoint.Length > 0;
    internal static bool CanVerify => IsTest || ReadMetadata("VerifyRelease") == "true";
    internal static bool Configured => IsTest || Repository.Length > 0;
    private readonly Uri endpoint;
    private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(20)
    };

    internal ReleaseFeed()
    {
        if (IsTest)
        {
            endpoint = new Uri(TestEndpoint);
            if (endpoint.Scheme != "http" || !endpoint.IsLoopback)
                throw new InvalidDataException("Le canal de test doit rester sur la boucle locale.");
        }
        else
        {
            if (!Regex.IsMatch(Repository, @"\A[A-Za-z0-9][A-Za-z0-9-]*/[A-Za-z0-9_.-]+\z"))
                throw new InvalidDataException("Dépôt GitHub invalide.");
            endpoint = new Uri($"https://api.github.com/repos/{Repository}/releases/latest");
            http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        }
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"FastFoodTrainer/{Installed}");
    }

    internal async Task<ReleasePackage?> LatestAsync(CancellationToken cancellation)
    {
        using var response = await http.GetAsync(endpoint, cancellation);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancellation));
        var release = document.RootElement;
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean())
            return null;

        var tag = release.GetProperty("tag_name").GetString() ?? "";
        if (!Regex.IsMatch(tag, @"\Av[0-9]+\.[0-9]+\.[0-9]+\z") ||
            !Version.TryParse(tag[1..], out var version))
            throw new InvalidDataException("La version publiée doit suivre le format vX.Y.Z.");
        if (version <= Installed)
            return null;

        var asset = release.GetProperty("assets").EnumerateArray().Single(
            item => item.GetProperty("name").GetString() == Asset &&
                item.GetProperty("state").GetString() == "uploaded");
        var digest = asset.GetProperty("digest").GetString() ?? "";
        var size = asset.GetProperty("size").GetInt64();
        if (!Regex.IsMatch(digest, @"\Asha256:[0-9a-fA-F]{64}\z") || size <= 0 || size > MaximumSize)
            throw new InvalidDataException("Le fichier publié doit fournir sa taille et son empreinte SHA-256.");

        var url = new Uri(asset.GetProperty("browser_download_url").GetString()!);
        var expected = IsTest ? new Uri(endpoint, $"/{Asset}") :
            new Uri($"https://github.com/{Repository}/releases/download/{tag}/{Asset}");
        if (url != expected || url.UserInfo.Length != 0 || url.Fragment.Length != 0)
            throw new InvalidDataException("Adresse de téléchargement inattendue.");
        return new ReleasePackage(version, url, size, Convert.FromHexString(digest[7..]));
    }

    internal async Task DownloadAsync(ReleasePackage package, string destination, CancellationToken cancellation)
    {
        var next = package.Url;
        for (var redirects = 0; redirects < 5; redirects++)
        {
            using var response = await http.GetAsync(next, HttpCompletionOption.ResponseHeadersRead, cancellation);
            if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found
                or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                var location = response.Headers.Location ?? throw new InvalidDataException("Redirection vide.");
                next = new Uri(next, location);
                if (IsTest || next.Scheme != "https" || !next.IsDefaultPort || next.UserInfo.Length != 0 ||
                    next.Host is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                    throw new InvalidDataException("Redirection du téléchargement refusée.");
                continue;
            }

            response.EnsureSuccessStatusCode();
            await using var source = await response.Content.ReadAsStreamAsync(cancellation);
            await using var target = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[128 * 1024];
            long total = 0;
            int count;
            while ((count = await source.ReadAsync(buffer, cancellation)) > 0)
            {
                total += count;
                if (total > package.Size)
                    throw new InvalidDataException("Le téléchargement dépasse la taille publiée.");
                hash.AppendData(buffer.AsSpan(0, count));
                await target.WriteAsync(buffer.AsMemory(0, count), cancellation);
            }
            if (total != package.Size || !CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), package.Hash))
                throw new InvalidDataException("La taille ou l’empreinte SHA-256 du téléchargement est incorrecte.");
            target.Flush(flushToDisk: true);
            return;
        }
        throw new InvalidDataException("Trop de redirections du téléchargement.");
    }

    private static string ReadMetadata(string key) =>
        Metadata.TryGetValue(key, out var value) ? value ?? "" : "";

    public void Dispose() => http.Dispose();
}
