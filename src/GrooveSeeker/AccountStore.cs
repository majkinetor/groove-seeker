using System.Security.Cryptography;
using System.Text.Json;

internal record SoulseekCredentials(string Username, string Password);
internal static class AccountStore
{
    public static string PathName => Path.Combine(Environment.GetEnvironmentVariable("GROOVE_SEEKER_CONFIG_DIR") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GrooveSeeker"), "soulseek-account.dat");

    public static SoulseekCredentials LoadOrCreate()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Automatic account storage is currently supported on Windows. Set GROOVE_SOULSEEK_USER and GROOVE_SOULSEEK_PASSWORD to use an account on this platform.");
        var path = PathName;
        if (File.Exists(path)) return Read(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var account = new SoulseekCredentials("GrooveSeeker_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(5)).ToLowerInvariant(), Convert.ToHexString(RandomNumberGenerator.GetBytes(24)));
        var encrypted = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(account), null, DataProtectionScope.CurrentUser);
        try
        {
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stream.Write(encrypted);
            Console.Error.WriteLine($"Created encrypted credentials for {account.Username}; registration occurs when login succeeds.");
            return account;
        }
        catch (IOException) when (File.Exists(path)) { return Read(path); }
    }
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static SoulseekCredentials Read(string path)
    {
        var data = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
        var account = JsonSerializer.Deserialize<SoulseekCredentials>(data);
        if (account is null || string.IsNullOrWhiteSpace(account.Username) || string.IsNullOrEmpty(account.Password)) throw new InvalidDataException("Account file is incomplete.");
        return account;
    }
}
