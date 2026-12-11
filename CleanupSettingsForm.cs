using System.Text.Json;
using System.Windows.Forms.Automation;

namespace TrashCleaner;

internal static class CleanupPreferences
{
    private sealed record SavedSelection(string[] Targets, int? MinimumAgeDays, CustomFolder[]? CustomFolders,
        string[]? HiddenTargets, string[]? Exclusions);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    public static string FilePath { get; } = Path.Combine(AppContext.BaseDirectory, "cleanup-settings.json");

    public static CleanupSelection Load(string path)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
            if (document.RootElement.ValueKind == JsonValueKind.Array)
                return new(CleanupTargets.Parse(document.RootElement.Deserialize<string[]>()!), CleanupTargets.DefaultAgeDays);

            SavedSelection stored = document.RootElement.Deserialize<SavedSelection>(JsonOptions)
                ?? throw new InvalidDataException("Brak listy miejsc czyszczenia.");
            if (stored.Targets is null)
                throw new InvalidDataException("Brak listy miejsc czyszczenia.");
            CustomFolder[] custom = CleanupTargets.ReadCustomFolders(stored.CustomFolders);
            HashSet<string> hidden = CleanupTargets.Parse(stored.HiddenTargets ?? []);
            HashSet<string> checkedTargets = CleanupTargets.Parse(stored.Targets, custom);
            checkedTargets.ExceptWith(hidden);
            return new(checkedTargets, CleanupTargets.ValidateAge(stored.MinimumAgeDays ?? CleanupTargets.DefaultAgeDays))
            {
                CustomFolders = custom,
                HiddenTargets = hidden,
                Exclusions = CleanupExclusions.Read(stored.Exclusions)
            };
        }
        catch (FileNotFoundException)
        {
            return Defaults();
        }
    }

    public static CleanupSelection Defaults() => new(CleanupTargets.Defaults(), CleanupTargets.DefaultAgeDays);

    public static void Save(string path, CleanupSelection selection)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            SavedSelection stored = new([.. selection.Targets.Order(StringComparer.Ordinal)], selection.MinimumAgeDays,
                [.. selection.CustomFolders], [.. selection.HiddenTargets.Order(StringComparer.Ordinal)], [.. selection.Exclusions]);
            File.WriteAllText(temporary, JsonSerializer.Serialize(stored, JsonOptions));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}

internal sealed class CleanupSettingsForm : Form
{
    private readonly List<CustomFolder> custom;
    private readonly HashSet<string> hidden;
    private readonly CleanupTarget[] factory = CleanupTargets.FactoryOptions();
    private readonly HashSet<string> unavailable;
    private string[] exclusions;
    private readonly CheckedListBox targets = new()
    {
        AccessibleName = "Miejsca czyszczenia",
        DisplayMember = nameof(CleanupTarget.Label),
        CheckOnClick = true,
        HorizontalScrollbar = true,
        Size = new Size(635, 225)
    };
    private readonly Button edit = new() { Text = "&Edytuj folder…", AutoSize = true };
    private readonly Button remove = new() { Text = "Usuń &pozycję", AutoSize = true };
    private readonly Button removeAll = new() { Text = "Usuń w&szystkie", AutoSize = true };
    private readonly ComboBox age = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList,
        AccessibleName = "Minimalny wiek plików w Temp i pamięci podręcznej",
        DisplayMember = nameof(CleanupAgeOption.Label),
        Width = 220
    };
    public CleanupSelection Selected => new(
        CheckedTargets(), ((CleanupAgeOption)age.SelectedItem!).Days)
        {
            CustomFolders = custom.ToArray(),
            HiddenTargets = new HashSet<string>(hidden, StringComparer.Ordinal),
            Exclusions = exclusions
        };

    public CleanupSettingsForm(CleanupSelection selected)
    {
        Text = "Ustawienia Trash cleaner";
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        MinimizeBox = false;
        MaximizeBox = false;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        custom = [.. selected.CustomFolders];
        hidden = new HashSet<string>(selected.HiddenTargets, StringComparer.Ordinal);
        exclusions = [.. selected.Exclusions];
        var known = factory.Select(option => option.Id).ToHashSet(StringComparer.Ordinal);
        unavailable = selected.Targets.Where(id => CleanupTargets.IsLocationId(id) && !known.Contains(id))
            .ToHashSet(StringComparer.Ordinal);

        FlowLayoutPanel layout = new()
        {
            AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, Padding = new Padding(12)
        };
        layout.Controls.Add(new Label { Text = "&Miejsca czyszczenia", AutoSize = true });
        layout.Controls.Add(targets);
        targets.SelectedIndexChanged += (_, _) => UpdateActions();
        targets.KeyDown += (_, e) =>
        {
            if (e.KeyData != Keys.Delete)
                return;
            e.SuppressKeyPress = true;
            RemoveSelected();
        };
        RefreshTargets(selected.Targets, 0);

        Button add = new() { Text = "&Dodaj folder…", AutoSize = true };
        Button restore = new() { Text = "Przywróć &fabryczne", AutoSize = true };
        add.Click += (_, _) => EditFolder(null);
        edit.Click += (_, _) => EditFolder(SelectedFolder());
        remove.Click += (_, _) => RemoveSelected();
        removeAll.Click += (_, _) => ReplaceCatalog(restore: false);
        restore.Click += (_, _) => ReplaceCatalog(restore: true);
        layout.Controls.Add(ActionRow(add, edit, remove, removeAll, restore));
        Button exceptions = new() { Text = "W&yjątki…", AutoSize = true };
        exceptions.Click += (_, _) =>
        {
            using ExclusionsForm dialog = new(exclusions);
            if (dialog.ShowDialog(this) == DialogResult.OK)
                exclusions = dialog.Paths;
        };
        layout.Controls.Add(exceptions);

        layout.Controls.Add(new Label { Text = "Minimalny &wiek plików w Temp i pamięci podręcznej", AutoSize = true });
        age.Items.AddRange(CleanupTargets.AgeOptions);
        age.SelectedItem = CleanupTargets.AgeOptions.Single(option => option.Days == selected.MinimumAgeDays);
        layout.Controls.Add(age);

        Button selectAll = new() { Text = "&Zaznacz wszystkie", AutoSize = true };
        Button clearAll = new() { Text = "Od&znacz wszystkie", AutoSize = true };
        Button save = new() { Text = "Za&pisz", AutoSize = true, DialogResult = DialogResult.OK };
        Button cancel = new() { Text = "&Anuluj", AutoSize = true, DialogResult = DialogResult.Cancel };
        selectAll.Click += (_, _) => SetAll(true);
        clearAll.Click += (_, _) => SetAll(false);
        layout.Controls.Add(ActionRow(selectAll, clearAll, save, cancel));
        Controls.Add(layout);

        AcceptButton = save;
        CancelButton = cancel;
        ActiveControl = targets;
    }

    private static FlowLayoutPanel ActionRow(params Control[] controls)
    {
        FlowLayoutPanel row = new() { AutoSize = true, WrapContents = false };
        row.Controls.AddRange(controls);
        return row;
    }

    private HashSet<string> CheckedTargets() =>
        targets.CheckedItems.Cast<CleanupTarget>().Select(option => option.Id).Concat(unavailable).ToHashSet(StringComparer.Ordinal);

    private void RefreshTargets(IReadOnlySet<string> checkedTargets, int focusIndex)
    {
        targets.BeginUpdate();
        try
        {
            targets.Items.Clear();
            foreach (CleanupTarget option in factory.Where(option => !hidden.Contains(option.Id) && !option.Categories.All(hidden.Contains))
                .Concat(custom.Select(folder => new CleanupTarget(folder.Id, folder.Label))))
                targets.Items.Add(option, checkedTargets.Contains(option.Id) || option.Categories.Any(checkedTargets.Contains));
            if (targets.Items.Count > 0)
                targets.SelectedIndex = Math.Clamp(focusIndex, 0, targets.Items.Count - 1);
        }
        finally
        {
            targets.EndUpdate();
        }
        UpdateActions();
    }

    private CustomFolder? SelectedFolder() => targets.SelectedItem is CleanupTarget item
        ? custom.Find(folder => folder.Id == item.Id) : null;

    private void UpdateActions()
    {
        edit.Enabled = SelectedFolder() is not null;
        remove.Enabled = targets.SelectedIndex >= 0;
        removeAll.Enabled = targets.Items.Count > 0;
    }

    private void EditFolder(CustomFolder? current)
    {
        using CustomFolderForm dialog = new(current, custom);
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        CustomFolder folder = dialog.Folder!;
        HashSet<string> enabled = CheckedTargets();
        int index = targets.SelectedIndex;
        if (current is null)
        {
            index = targets.Items.Count;
            custom.Add(folder);
            enabled.Add(folder.Id);
        }
        else
        {
            custom[custom.IndexOf(current)] = folder;
        }
        RefreshTargets(enabled, index);
        targets.Focus();
    }

    private void RemoveSelected()
    {
        if (targets.SelectedItem is not CleanupTarget item)
            return;
        int index = targets.SelectedIndex;
        HashSet<string> enabled = CheckedTargets();
        enabled.Remove(item.Id);
        if (SelectedFolder() is CustomFolder folder)
            custom.Remove(folder);
        else
            hidden.Add(item.Id);
        RefreshTargets(enabled, index);
        targets.Focus();
        Announce($"Usunięto z listy. {item.Label}");
    }

    private void ReplaceCatalog(bool restore)
    {
        string question = restore
            ? "Przywrócić fabryczną listę i zaznaczenia oraz usunąć z listy własne foldery?"
            : "Usunąć wszystkie pozycje z listy czyszczenia?";
        if (MessageBox.Show(this, question, Text, MessageBoxButtons.YesNo,
            MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        custom.Clear();
        hidden.Clear();
        unavailable.Clear();
        if (!restore)
            hidden.UnionWith(CleanupTargets.All());
        RefreshTargets(restore ? CleanupTargets.Defaults() : new HashSet<string>(), 0);
        targets.Focus();
        Announce(restore ? "Przywrócono pozycje fabryczne." : "Usunięto wszystkie pozycje z listy.");
    }

    private void SetAll(bool selected)
    {
        for (int index = 0; index < targets.Items.Count; index++)
            targets.SetItemChecked(index, selected);
        Announce(selected ? "Zaznaczono wszystkie miejsca czyszczenia." : "Odznaczono wszystkie miejsca czyszczenia.");
    }

    private void Announce(string message)
    {
        AccessibilityObject.RaiseAutomationNotification(AutomationNotificationKind.ActionCompleted,
            AutomationNotificationProcessing.MostRecent, message);
    }
}

internal sealed class ExclusionsForm : Form
{
    private readonly ListBox exclusions = new()
    {
        AccessibleName = "Wykluczone pliki i foldery", HorizontalScrollbar = true, Size = new Size(625, 170)
    };
    private readonly TextBox path = new() { AccessibleName = "Ścieżka wyjątku", Width = 625 };
    private readonly Button remove = new() { Text = "Usuń &wyjątek", AutoSize = true };

    public string[] Paths => [.. exclusions.Items.Cast<string>()];

    public ExclusionsForm(IEnumerable<string> paths)
    {
        Text = "Wyjątki czyszczenia";
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = false;
        MaximizeBox = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FlowLayoutPanel layout = new()
        {
            AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, Padding = new Padding(12)
        };
        layout.Controls.Add(new Label { Text = "Wykluczone pliki i &foldery", AutoSize = true });
        layout.Controls.Add(exclusions);
        exclusions.Items.AddRange(paths.Cast<object>().ToArray());
        if (exclusions.Items.Count > 0)
            exclusions.SelectedIndex = 0;
        remove.Enabled = exclusions.SelectedIndex >= 0;
        exclusions.SelectedIndexChanged += (_, _) => remove.Enabled = exclusions.SelectedIndex >= 0;
        exclusions.KeyDown += (_, e) =>
        {
            if (e.KeyData != Keys.Delete)
                return;
            e.SuppressKeyPress = true;
            RemoveSelected();
        };
        layout.Controls.Add(new Label { Text = "Ś&cieżka wyjątku", AutoSize = true });
        layout.Controls.Add(path);
        Button add = new() { Text = "&Dodaj ścieżkę", AutoSize = true };
        Button file = new() { Text = "Wybierz &plik…", AutoSize = true };
        Button folder = new() { Text = "Wybierz fol&der…", AutoSize = true };
        add.Click += (_, _) => Add(path.Text.Trim());
        file.Click += (_, _) =>
        {
            using OpenFileDialog picker = new() { Multiselect = true };
            if (picker.ShowDialog(this) == DialogResult.OK)
                foreach (string selected in picker.FileNames)
                    Add(selected);
        };
        folder.Click += (_, _) =>
        {
            using FolderBrowserDialog picker = new() { ShowNewFolderButton = false };
            if (picker.ShowDialog(this) == DialogResult.OK)
                Add(picker.SelectedPath);
        };
        remove.Click += (_, _) => RemoveSelected();
        FlowLayoutPanel actions = new() { AutoSize = true, WrapContents = false };
        actions.Controls.AddRange([add, file, folder, remove]);
        layout.Controls.Add(actions);
        Button save = new() { Text = "&Zapisz wyjątki", AutoSize = true, DialogResult = DialogResult.OK };
        Button cancel = new() { Text = "&Anuluj", AutoSize = true, DialogResult = DialogResult.Cancel };
        FlowLayoutPanel close = new() { AutoSize = true };
        close.Controls.AddRange([save, cancel]);
        layout.Controls.Add(close);
        Controls.Add(layout);
        AcceptButton = save;
        CancelButton = cancel;
        ActiveControl = path;
    }

    private void Add(string value)
    {
        try
        {
            string canonical = CleanupExclusions.Normalize(value);
            int index = Array.FindIndex(Paths, entry => entry.Equals(canonical, StringComparison.OrdinalIgnoreCase));
            exclusions.SelectedIndex = index >= 0 ? index : exclusions.Items.Add(canonical);
            path.Clear();
            exclusions.Focus();
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException)
        {
            MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            path.Focus();
        }
    }

    private void RemoveSelected()
    {
        int index = exclusions.SelectedIndex;
        if (index < 0)
            return;
        exclusions.Items.RemoveAt(index);
        exclusions.SelectedIndex = Math.Min(index, exclusions.Items.Count - 1);
        exclusions.Focus();
    }
}

internal sealed class CustomFolderForm : Form
{
    public CustomFolder? Folder { get; private set; }

    public CustomFolderForm(CustomFolder? current, IReadOnlyList<CustomFolder> existing)
    {
        Text = current is null ? "Dodaj własny folder" : "Edytuj własny folder";
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = false;
        MaximizeBox = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FlowLayoutPanel layout = new()
        {
            AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, Padding = new Padding(12)
        };
        layout.Controls.Add(new Label { Text = "Ś&cieżka folderu", AutoSize = true });
        TextBox path = new() { AccessibleName = "Ścieżka folderu", Width = 480, Text = current?.Path ?? "" };
        layout.Controls.Add(path);
        Button browse = new() { Text = "&Przeglądaj…", AutoSize = true };
        browse.Click += (_, _) =>
        {
            using FolderBrowserDialog picker = new() { SelectedPath = path.Text, ShowNewFolderButton = false };
            if (picker.ShowDialog(this) == DialogResult.OK)
                path.Text = picker.SelectedPath;
        };
        layout.Controls.Add(browse);
        layout.Controls.Add(new Label { Text = "&Tryb czyszczenia", AutoSize = true });
        ComboBox mode = new() { AccessibleName = "Tryb czyszczenia", DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
        mode.Items.AddRange([CustomFolder.ModeLabel(CustomFolder.All), CustomFolder.ModeLabel(CustomFolder.Folders)]);
        mode.SelectedIndex = current?.Mode == CustomFolder.All ? 0 : 1;
        layout.Controls.Add(mode);
        Button save = new() { Text = "&Zapisz folder", AutoSize = true };
        Button cancel = new() { Text = "&Anuluj", AutoSize = true, DialogResult = DialogResult.Cancel };
        save.Click += (_, _) =>
        {
            try
            {
                CustomFolder folder = new(current?.Id ?? $"custom:{Guid.NewGuid():N}", path.Text.Trim(),
                    mode.SelectedIndex == 0 ? CustomFolder.All : CustomFolder.Folders);
                string canonical = Cleaner.ValidateCustomFolder(folder);
                if (existing.Any(other => other.Id != folder.Id && other.Path.Equals(canonical, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("Ten folder już jest na liście.");
                Folder = folder with { Path = canonical };
                DialogResult = DialogResult.OK;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                or System.ComponentModel.Win32Exception or ArgumentException)
            {
                MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                path.Focus();
            }
        };
        FlowLayoutPanel actions = new() { AutoSize = true };
        actions.Controls.AddRange([save, cancel]);
        layout.Controls.Add(actions);
        Controls.Add(layout);
        AcceptButton = save;
        CancelButton = cancel;
        ActiveControl = path;
    }
}
