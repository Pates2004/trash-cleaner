using System.ComponentModel;
using System.Text.Json.Serialization;

namespace TrashCleaner;

internal sealed record ExcludedPath(string Path, string? Description = null)
{
    [JsonIgnore]
    public string Label => CustomFolder.DescribePath(Path, Description);
}

internal sealed class CleanupExclusions
{
    public static CleanupExclusions None { get; } = new([]);

    private readonly HashSet<string> paths = new(StringComparer.OrdinalIgnoreCase);
    public bool HasPaths => paths.Count != 0;

    public CleanupExclusions(IEnumerable<string> exclusions)
    {
        foreach (string path in exclusions)
        {
            paths.Add(path);
            paths.Add(Normalize(path));
        }
    }

    public bool Contains(string path) => paths.Contains(path);

    public bool Covers(string path)
    {
        for (string? ancestor = path; ancestor is not null; ancestor = Path.GetDirectoryName(ancestor))
        {
            if (Contains(ancestor))
                return true;
        }
        return false;
    }

    public static ExcludedPath[] Read(IEnumerable<ExcludedPath> exclusions) =>
        exclusions.Select(item => item with { Path = CustomFolder.Normalize(item.Path), Description = item.Description?.Trim() })
            .DistinctBy(item => item.Path, StringComparer.OrdinalIgnoreCase).ToArray();

    public static string Normalize(string path)
    {
        string fullPath = CustomFolder.Normalize(path);
        try
        {
            using var handle = WindowsFiles.OpenRoot(@"\\?\" + fullPath);
            return WindowsFiles.DirectoryPath(handle);
        }
        catch (Exception error) when (error is Win32Exception or IOException or InvalidDataException)
        {
            // A saved exception can refer to an item on a drive that is currently unavailable.
            return fullPath;
        }
    }
}
