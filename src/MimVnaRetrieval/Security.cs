using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace MimVnaRetrieval;

/// <summary>
/// Stores the MIM Assistant bearer token encrypted with Windows DPAPI (LocalMachine scope: any process on this machine can decrypt it, no other
/// machine can), with a fixed application-specific entropy value. The file is not tied to a user, so protect it with NTFS permissions:
/// Administrators, SYSTEM and the service account only.
/// </summary>
public static class TokenStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("MimVnaRetrieval/token/v1");

    /// <summary>Encrypts the trimmed token with DPAPI (LocalMachine) and writes it to <paramref name="path"/>, replacing any existing file.
    /// The folder is never created here because a new folder would inherit the volume's default ACL.</summary>
    /// <param name="path">Token file path (<c>MimApi:TokenFile</c>).</param>
    /// <param name="token">The plain-text bearer token; surrounding whitespace is removed.</param>
    /// <exception cref="DirectoryNotFoundException">The token folder does not exist.</exception>
    public static void Save(string path, string token)
    {
        // Never create the folder here: it would inherit the volume's default ACL. install-service.ps1 creates
        // the Secrets folder readable only by Administrators, SYSTEM and the service account.
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            throw new DirectoryNotFoundException($"Token folder not found: {dir}. Run deploy/install-service.ps1 first (it creates and locks down this folder).");
        var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(token.Trim()), Entropy, DataProtectionScope.LocalMachine);
        File.WriteAllBytes(path, bytes);
    }

    /// <summary>Reads and decrypts the token file.</summary>
    /// <param name="path">Token file path (<c>MimApi:TokenFile</c>).</param>
    /// <returns>The plain-text token as it was saved.</returns>
    /// <exception cref="FileNotFoundException">The file does not exist; the message tells the operator to run <c>protect-token</c>.</exception>
    /// <exception cref="CryptographicException">The file cannot be decrypted (for example it was created on another machine or is damaged).</exception>
    public static string Load(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException($"MIM Assistant token file not found: {path}. Run 'MimVnaRetrieval.exe protect-token' on this server.");
        var bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.LocalMachine);
        return Encoding.UTF8.GetString(bytes);
    }
}

/// <summary>Caches the decrypted token and reloads it when the file's last-write time changes (token rotation without restart). Thread-safe.</summary>
public sealed class TokenProvider
{
    private readonly string _path;
    private readonly object _gate = new();
    private string? _cached;
    private DateTime _stamp;

    /// <summary>Creates the provider for the configured token file; nothing is read until <see cref="Get"/> is called.</summary>
    /// <param name="opt">MIM API settings; <c>TokenFile</c> is the file to read.</param>
    public TokenProvider(IOptions<MimApiOptions> opt) => _path = opt.Value.TokenFile;

    /// <summary>Returns the current token, decrypting the file on first use and again whenever its last-write time differs from the cached one.
    /// If the file has been deleted the cached token is not used; the call throws.</summary>
    /// <returns>The plain-text bearer token.</returns>
    /// <exception cref="FileNotFoundException">The token file does not exist.</exception>
    /// <exception cref="CryptographicException">The token file cannot be decrypted.</exception>
    public string Get()
    {
        lock (_gate)
        {
            var stamp = File.Exists(_path) ? File.GetLastWriteTimeUtc(_path) : DateTime.MinValue;
            if (_cached is null || stamp != _stamp)
            {
                _cached = TokenStore.Load(_path);
                _stamp = stamp;
            }
            return _cached;
        }
    }
}
