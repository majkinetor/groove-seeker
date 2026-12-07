using System.Diagnostics;
using System.Reflection;
using System.Text;

internal static class ChildProcess
{
    public static ProcessStartInfo Create()
    {
        string executable = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot identify the current executable.");
        var info = new ProcessStartInfo(executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        return info;
    }
}
