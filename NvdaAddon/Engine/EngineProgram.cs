using System.Text;
using System.Text.Json;
using System.Text.Encodings.Web;
using System.Globalization;
using System.ComponentModel;

namespace TrashCleaner;

internal static class EngineProgram
{
    private static readonly JsonSerializerOptions Protocol = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    private static readonly JsonSerializerOptions RequestOptions = new(JsonSerializerDefaults.Web);
    private sealed record CleanupRequest(string[] Targets, int MinimumAgeDays, CustomFolder[]? CustomFolders,
        string[]? Exclusions, string[]? HiddenTargets);

    private static int Main(string[] args)
    {
        Console.InputEncoding = Encoding.UTF8;
        Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        return Run(args, Console.In, Console.Out, Console.Error);
    }

    internal static int Run(string[] args, TextReader input, TextWriter output, TextWriter errors)
    {
        CleanupSelection selected;
        try
        {
            if (args is ["--catalog"])
            {
                Send(output, CleanupTargets.FactoryOptions());
                return 0;
            }
            if (args is ["--validate-exclusion"])
            {
                Send(output, new { Path = CleanupExclusions.Normalize(ReadJson<string>(input)) });
                return 0;
            }
            if (args is ["--validate-folder"])
            {
                string path = Cleaner.ValidateCustomFolder(ReadJson<CustomFolder>(input));
                Send(output, new { Path = path });
                return 0;
            }
            selected = args switch
            {
                [] => new(CleanupTargets.Defaults(), CleanupTargets.DefaultAgeDays),
                ["--request"] => ReadRequest(input),
                ["--targets", string ids] => new(ParseTargets(ids), CleanupTargets.DefaultAgeDays),
                ["--targets", string ids, "--min-age", string age]
                    when int.TryParse(age, NumberStyles.None, CultureInfo.InvariantCulture, out int days)
                    => new(ParseTargets(ids), CleanupTargets.ValidateAge(days)),
                _ => throw new InvalidDataException("Nieprawidłowy parametr miejsc czyszczenia.")
            };
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException
            or Win32Exception or JsonException or ArgumentException)
        {
            errors.WriteLine(error.Message);
            return 2;
        }

        return RunSelected(Cleaner.ScanLocations(CleanupTargets.Resolve(selected)), input, output);
    }

    internal static CleanupSelection ReadRequest(TextReader input)
    {
        CleanupRequest payload = ReadJson<CleanupRequest>(input);
        CustomFolder[] folders = CleanupTargets.ReadCustomFolders(payload.CustomFolders);
        return new(CleanupTargets.Parse(payload.Targets ?? throw new InvalidDataException("Brak listy miejsc czyszczenia."), folders),
            CleanupTargets.ValidateAge(payload.MinimumAgeDays))
        {
            CustomFolders = folders,
            Exclusions = CleanupExclusions.Read((payload.Exclusions ?? []).Select(path => new ExcludedPath(path))),
            HiddenTargets = CleanupTargets.Parse(payload.HiddenTargets ?? [])
        };
    }

    private static T ReadJson<T>(TextReader input) where T : class =>
        JsonSerializer.Deserialize<T>(input.ReadLine() ?? "", RequestOptions)
        ?? throw new InvalidDataException("Brak danych czyszczenia.");

    private static HashSet<string> ParseTargets(string ids) =>
        CleanupTargets.Parse(ids.Split(',', StringSplitOptions.RemoveEmptyEntries));

    internal static int RunSelected(ScanResult scan, TextReader input, TextWriter output)
    {
        bool canClean = ReportText.Removable(scan).HasEntries;
        Send(output, new
        {
            Phase = "preview",
            Summary = canClean ? ReportText.Confirmation(scan) : ReportText.Summary(scan),
            Text = ReportText.Create(scan, cleanup: null),
            CanClean = canClean,
            Issues = scan.Issues.Count
        });

        if (input.ReadLine() != "clean")
            return 0;

        CleanupResult cleanup = Cleaner.Clean(scan);
        Send(output, new
        {
            Phase = "result",
            Summary = ReportText.CleanupAnnouncement(cleanup, scan.Issues),
            Text = ReportText.Cleanup(cleanup, scan.Issues).TrimEnd(),
            Speech = ReportText.Cleanup(cleanup, scan.Issues, includeIssueDetails: false).TrimEnd(),
            Issues = cleanup.Issues.Count
        });
        return 0;
    }

    private static void Send<T>(TextWriter output, T message)
    {
        output.WriteLine(JsonSerializer.Serialize(message, Protocol));
        output.Flush();
    }
}
