using System.Diagnostics;
using System.Reflection;

internal static class ChildProcess
{
    public static ProcessStartInfo Create()
    {
        string executable = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot identify the current executable.");
        var info = new ProcessStartInfo(executable) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        return info;
    }
}
