using System.Text.Json;

namespace TrashCleaner;

internal sealed record CleanupTarget(string Id, string Label);
internal sealed record CleanupAgeOption(int Days, string Label);
internal sealed record CleanupSelection(IReadOnlySet<string> Targets, int MinimumAgeDays)
{
    public IReadOnlyList<CustomFolder> CustomFolders { get; init; } = [];
    public IReadOnlySet<string> HiddenTargets { get; init; } = new HashSet<string>(StringComparer.Ordinal);
}

internal sealed record CleanupLocation(
    string BasePath, string[] Components, bool PreserveTopFolders, Action? EnsureAvailable = null,
    Func<string, bool>? DirectFileFilter = null, string? DisplayPath = null)
{
    public string Path => DisplayPath ?? System.IO.Path.Combine([BasePath, .. Components]);
    public int MinimumAgeDays { get; init; }
    public bool IsCustom { get; init; }
}

internal static class CleanupTargets
{
    private sealed record Catalog(int DefaultAgeDays, CleanupAgeOption[] AgeOptions, CleanupTarget[] Targets);
    private static readonly Catalog Configuration = LoadCatalog();
    public static CleanupTarget[] Options => Configuration.Targets;
    public static CleanupAgeOption[] AgeOptions => Configuration.AgeOptions;
    public static int DefaultAgeDays => Configuration.DefaultAgeDays;

    public static int ValidateAge(int days) => AgeOptions.Any(option => option.Days == days)
        ? days : throw new InvalidDataException("Nieprawidłowy minimalny wiek plików.");

    public static HashSet<string> All() => Options.Select(option => option.Id).ToHashSet(StringComparer.Ordinal);

    public static HashSet<string> Parse(IEnumerable<string> ids, IEnumerable<CustomFolder>? customFolders = null)
    {
        HashSet<string> selected = ids.ToHashSet(StringComparer.Ordinal);
        HashSet<string> available = All();
        if (customFolders is not null)
            available.UnionWith(customFolders.Select(folder => folder.Id));
        if (!selected.IsSubsetOf(available))
            throw new InvalidDataException("W ustawieniach są nieznane pozycje czyszczenia.");
        return selected;
    }

    public static CustomFolder[] ReadCustomFolders(IEnumerable<CustomFolder>? values)
    {
        CustomFolder[] folders = values?.Select(CustomFolder.Read).ToArray() ?? [];
        if (folders.Select(folder => folder.Id).Distinct(StringComparer.Ordinal).Count() != folders.Length
            || folders.Select(folder => folder.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != folders.Length)
            throw new InvalidDataException("W ustawieniach są powtórzone własne katalogi.");
        return folders;
    }

    public static IEnumerable<CleanupLocation> Resolve(CleanupSelection selection) =>
        selection.CustomFolders.Where(folder => selection.Targets.Contains(folder.Id)).Select(folder => folder.Location())
        .Concat(Resolve(selection.Targets, TrashLocations.ReadyDrives,
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            WindowsUpdateStatus.EnsureStopped, processRunning: null, selection.MinimumAgeDays,
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)))
        .Concat(ConfiguredUserTemp(selection));

    private static IEnumerable<CleanupLocation> ConfiguredUserTemp(CleanupSelection selection)
    {
        if (!selection.Targets.Contains("userTemp"))
            yield break;

        foreach (string name in new[] { "TEMP", "TMP" })
        {
            string? path = Environment.GetEnvironmentVariable(name);
            if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path))
                continue;
            string folder = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            if (!folder.Equals("Temp", StringComparison.OrdinalIgnoreCase)
                && !folder.Equals("Tmp", StringComparison.OrdinalIgnoreCase))
                continue;

            CustomFolder temp;
            try
            {
                temp = new("", CustomFolder.Normalize(path), CustomFolder.All);
            }
            catch (InvalidDataException)
            {
                continue;
            }
            yield return temp.Location() with { MinimumAgeDays = selection.MinimumAgeDays };
        }
    }

    internal static IEnumerable<CleanupLocation> Resolve(IReadOnlySet<string> selected,
        Func<IEnumerable<string>> drives, string windows, string userData, string programData, Action updateGate,
        Func<string, bool>? processRunning, int minimumAgeDays, string? roamingData)
    {
        return EnumerateLocations(selected, drives, windows, userData, programData, updateGate, processRunning, roamingData)
            .Select(location => location.PreserveTopFolders ? location : location with { MinimumAgeDays = minimumAgeDays });
    }

    private static IEnumerable<CleanupLocation> EnumerateLocations(IReadOnlySet<string> selected,
        Func<IEnumerable<string>> drives, string windows, string userData, string programData, Action updateGate,
        Func<string, bool>? processRunning, string? roamingData)
    {
        if (selected.Contains("trash"))
        {
            foreach (CleanupLocation location in TrashOnDrives(drives()))
                yield return location;
        }

        if (selected.Contains("userTemp") && Absolute(userData) is string user)
            yield return Cache(user, ["Temp"]);

        if (Absolute(windows) is string system)
        {
            if (selected.Contains("windowsTemp"))
            {
                yield return Cache(system, ["Temp"]);
                yield return Cache(system, ["SystemTemp"]);
            }

            if (selected.Contains("updateDownloads"))
                yield return Cache(system, ["SoftwareDistribution", "Download"], updateGate);
        }

        if (selected.Contains("shaderCache") && Absolute(userData) is string local)
            yield return Cache(local, ["D3DSCache"]);

        if (selected.Contains("errorReports"))
        {
            string[] archive = ["Microsoft", "Windows", "WER", "ReportArchive"];
            if (Absolute(userData) is string profile)
                yield return Cache(profile, archive);
            if (Absolute(programData) is string common)
                yield return Cache(common, archive);
        }

        if (Absolute(userData) is string appData)
        {
            foreach (CleanupLocation location in ApplicationCaches.Resolve(selected, appData, processRunning, roamingData))
                yield return location;
        }
    }

    public static IEnumerable<CleanupLocation> TrashOnDrives(IEnumerable<string> drives) =>
        drives.Select(drive => new CleanupLocation(drive, ["work", "Trash"], PreserveTopFolders: true));

    internal static CleanupLocation Cache(string folder, string[] children, Action? guard = null,
        Func<string, bool>? directFileFilter = null, string? displayPath = null)
    {
        string root = Path.GetPathRoot(folder)!;
        string[] components = folder[root.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        return new(root, [.. components, .. children], PreserveTopFolders: false, guard, directFileFilter, displayPath);
    }

    private static string? Absolute(string folder) =>
        Path.IsPathFullyQualified(folder) ? Path.GetFullPath(folder) : null;

    private static Catalog LoadCatalog()
    {
        using Stream schema = typeof(CleanupTargets).Assembly.GetManifestResourceStream("TrashCleaner.CleanupTargets.json")!;
        return JsonSerializer.Deserialize<Catalog>(schema)!;
    }
}
