using System.IO.Compression;
using System.Text.Json;

internal static class ArchiveOutput
{
    public static int Run(string source, string destination, string? manifestPath = null)
    {
        string? temporary = null;
        bool created = false;
        try
        {
            string root = Path.GetFullPath(source);
            string output = Path.GetFullPath(destination);
            if (!Directory.Exists(root)) throw new DirectoryNotFoundException("Source directory not found.");
            if (File.Exists(output)) throw new IOException("Destination already exists.");
            string parent = Path.GetDirectoryName(output)!;
            if (!Directory.Exists(parent)) throw new DirectoryNotFoundException("Destination directory does not exist.");
            // Keep the output outside the source tree to avoid recursively archiving the ZIP.
            string relativeOutput = Path.GetRelativePath(root, output);
            if (relativeOutput != ".." && !relativeOutput.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) && !Path.IsPathRooted(relativeOutput)) throw new ArgumentException("Choose an archive destination outside the source directory.");
            var files = Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint }).Order(StringComparer.Ordinal).ToArray();
            if (manifestPath is not null && !File.Exists(manifestPath)) throw new FileNotFoundException("Manifest not found.", manifestPath);
            if (manifestPath is not null && files.Any(file => string.Equals(Path.GetRelativePath(root, file).Replace('\\', '/'), "groove-seeker-manifest.json", StringComparison.OrdinalIgnoreCase))) throw new IOException("Source already contains groove-seeker-manifest.json.");
            temporary = Path.Combine(parent, ".groove-archive-" + Guid.NewGuid().ToString("N") + ".partial");
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
                foreach (var file in files) archive.CreateEntryFromFile(file, Path.GetRelativePath(root, file).Replace('\\', '/'), CompressionLevel.Optimal);
                if (manifestPath is not null) archive.CreateEntryFromFile(manifestPath, "groove-seeker-manifest.json", CompressionLevel.Optimal);
            }
            File.Move(temporary, output, overwrite: false);
            temporary = null;
            Console.WriteLine(JsonSerializer.Serialize(new { output, files = files.Length, manifestIncluded = manifestPath is not null }, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        { Console.Error.WriteLine($"Archive failed: {e.Message}"); return 1; }
        finally
        {
            if (created && temporary is not null && File.Exists(temporary))
                try { File.Delete(temporary); } catch (IOException) { Console.Error.WriteLine($"Could not remove partial archive: {temporary}"); }
        }
    }
}
