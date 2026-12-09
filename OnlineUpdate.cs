using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;

[assembly: System.Reflection.AssemblyProduct(OnlineUpdate.ProductName)]

internal sealed class OnlineUpdate
{
    internal const string ProductName = "Heelo";
    internal const string AppName = "DesktopShake.exe";
    internal const string CurrentVersion = "1.1.1.0";
    internal const string InstallerName = "DesktopShake.Update.exe";
    internal const string ConfigName = "DesktopShake.update.config";
    internal const string AppMutex = @"Local\DesktopShake.CB18CD90";
    private const string ReleaseName = "release.txt";
    private const int ManifestLimit = 8192;
    private const int ExecutableLimit = 32 * 1024 * 1024;
    private const string ManifestHeader = "DesktopShake/v1";

    private readonly string directory;
    private readonly Uri feed;
    private readonly RSAParameters publicKey;

    internal OnlineUpdate(string directory)
    {
        this.directory = directory;
        string[] config;
        try
        {
            config = File.ReadAllLines(Path.Combine(directory, ConfigName));
        }
        catch (FileNotFoundException)
        {
            throw new InvalidOperationException("尚未配置在线更新源。请先配置 " + ConfigName + "。");
        }

        if (config.Length != 3)
            throw new FormatException("在线更新配置应包含发布清单地址、签名公钥模数和指数。");

        feed = HttpsUri(config[0]);
        publicKey = new RSAParameters
        {
            Modulus = Convert.FromBase64String(config[1]),
            Exponent = Convert.FromBase64String(config[2])
        };
        if (publicKey.Modulus.Length < 256 || publicKey.Modulus.Length > 1024 ||
            publicKey.Exponent.Length == 0 || publicKey.Exponent.Length > 4)
            throw new FormatException("在线更新公钥无效；需要至少 2048 位 RSA 密钥。");
    }

    internal Release Check()
    {
        using (var buffer = new MemoryStream())
        {
            Download(feed, buffer, ManifestLimit);
            return ReadRelease(buffer.ToArray());
        }
    }

    internal Guid Stage(Release release)
    {
        Guid id = Guid.NewGuid();
        string stage = StagePath(directory, id);
        Directory.CreateDirectory(stage);
        bool ready = false;
        try
        {
            string candidate = Path.Combine(stage, AppName);
            using (var output = new FileStream(candidate, FileMode.CreateNew))
                Download(release.DownloadUrl, output, ExecutableLimit);
            VerifyExecutable(candidate, release);
            File.WriteAllBytes(Path.Combine(stage, ReleaseName), release.Manifest);
            ready = true;
            return id;
        }
        finally
        {
            if (!ready)
                Cleanup(directory, id);
        }
    }

    internal void Install(Guid id)
    {
        string stage = StagePath(directory, id);
        byte[] manifest;
        using (var file = File.OpenRead(Path.Combine(stage, ReleaseName)))
        using (var reader = new BinaryReader(file))
        {
            manifest = reader.ReadBytes(ManifestLimit + 1);
            if (manifest.Length > ManifestLimit)
                throw new FormatException("更新清单长度无效。");
        }

        Release release = ReadRelease(manifest);
        string target = Path.Combine(directory, AppName);
        string candidate = Path.Combine(stage, AppName);
        if (release.Version <= ReadVersion(target))
            throw new InvalidOperationException("不会安装低于或等于当前版本的更新。");

        VerifyExecutable(candidate, release);
        string backup = Path.Combine(stage, "previous.exe");
        try
        {
            File.Replace(candidate, target, backup);
        }
        finally
        {
            if (!File.Exists(target) && File.Exists(backup))
                File.Move(backup, target);
        }
    }

    internal static void Restore(string directory, Guid id)
    {
        File.Replace(Path.Combine(StagePath(directory, id), "previous.exe"),
            Path.Combine(directory, AppName), null);
    }

    internal static void Cleanup(string directory, Guid id, bool removeBackup = false)
    {
        string stage = StagePath(directory, id);
        if (!Directory.Exists(stage))
            return;

        File.Delete(Path.Combine(stage, AppName));
        File.Delete(Path.Combine(stage, ReleaseName));
        string backup = Path.Combine(stage, "previous.exe");
        if (removeBackup)
            File.Delete(backup);
        if (!File.Exists(backup))
            Directory.Delete(stage);
    }

    internal static Version ReadVersion(string executable)
    {
        var info = FileVersionInfo.GetVersionInfo(executable);
        if (String.IsNullOrEmpty(info.FileVersion))
            throw new FormatException("无法识别程序的版本。");
        return new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);
    }

    private Release ReadRelease(byte[] manifest)
    {
        string[] fields = Encoding.UTF8.GetString(manifest).TrimEnd('\r', '\n')
            .Replace("\r\n", "\n").Split('\n');
        Version version;
        if (fields.Length != 5 || fields[0] != ManifestHeader ||
            !Version.TryParse(fields[1], out version) || version.Revision < 0 ||
            fields[3].Length != 64)
            throw new FormatException("在线更新清单格式无效。");

        byte[] signedFields = Encoding.UTF8.GetBytes(String.Join("\n", fields, 0, 4));
        byte[] signature = Convert.FromBase64String(fields[4]);
        using (var rsa = new RSACryptoServiceProvider())
        {
            rsa.PersistKeyInCsp = false;
            rsa.ImportParameters(publicKey);
            if (!rsa.VerifyData(signedFields, "SHA256", signature))
                throw new CryptographicException("在线更新清单签名校验失败。");
        }

        return new Release(version, HttpsUri(fields[2]), fields[3], manifest);
    }

    private static void VerifyExecutable(string path, Release release)
    {
        using (var file = File.OpenRead(path))
        using (SHA256 sha = SHA256.Create())
        {
            if (file.Length == 0 || file.Length > ExecutableLimit)
                throw new IOException("更新程序的文件大小无效。");
            string hash = BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
            if (!String.Equals(hash, release.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new CryptographicException("下载文件与签名清单中的 SHA-256 不匹配。");
        }
        if (ReadVersion(path) != release.Version)
            throw new FormatException("下载文件的版本与签名清单不一致。");
    }

    private static Uri HttpsUri(string value)
    {
        Uri uri;
        if (!Uri.TryCreate(value, UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.UserInfo.Length != 0)
            throw new FormatException("更新地址必须是无凭据的 HTTPS 链接。");
        return uri;
    }

    private static void Download(Uri url, Stream destination, int limit)
    {
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        var clock = Stopwatch.StartNew();
        for (int redirects = 0; redirects <= 5; redirects++)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.AllowAutoRedirect = false;
            request.Timeout = 12000;
            request.ReadWriteTimeout = 12000;
            request.UserAgent = "DesktopShake";
            using (var response = (HttpWebResponse)request.GetResponse())
            {
                int code = (int)response.StatusCode;
                if (code == 301 || code == 302 || code == 303 || code == 307 || code == 308)
                {
                    Uri redirected;
                    if (!Uri.TryCreate(url, response.Headers["Location"], out redirected))
                        throw new WebException("更新地址返回了无效的重定向。");
                    url = HttpsUri(redirected.AbsoluteUri);
                    continue;
                }
                if (code != 200)
                    throw new WebException("更新服务器返回 HTTP " + code + "。");
                if (response.ContentLength > limit)
                    throw new IOException("更新服务器返回的文件过大。");

                using (Stream source = response.GetResponseStream())
                {
                    byte[] buffer = new byte[16384];
                    int total = 0;
                    int count;
                    while ((count = source.Read(buffer, 0, buffer.Length)) != 0)
                    {
                        total += count;
                        if (total > limit)
                            throw new IOException("更新服务器返回的文件过大。");
                        if (clock.Elapsed.TotalSeconds > 90)
                            throw new TimeoutException("下载更新超时。");
                        destination.Write(buffer, 0, count);
                    }
                }
                return;
            }
        }
        throw new WebException("更新地址的重定向次数过多。");
    }

    private static string StagePath(string directory, Guid id)
    {
        return Path.Combine(directory, "update-" + id.ToString("N"));
    }

    internal sealed class Release
    {
        internal readonly Version Version;
        internal readonly Uri DownloadUrl;
        internal readonly string Sha256;
        internal readonly byte[] Manifest;

        internal Release(Version version, Uri downloadUrl, string sha256, byte[] manifest)
        {
            Version = version;
            DownloadUrl = downloadUrl;
            Sha256 = sha256;
            Manifest = manifest;
        }
    }
}
