using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LE1GalaxyMapEditor.Infrastructure;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Services;
using LE1GalaxyMapEditor.Workflows;
using LegendaryExplorerCore.Packages;

namespace LE1GalaxyMapEditor.Views;

internal partial class TlkEditorWindow : Window
{
    private sealed record Entry(int Id, string Text, bool Changed)
    {
        public string Caption => Text.ReplaceLineEndings(" ");
        public string Staged => Changed ? "Staged" : string.Empty;
    }

    private readonly GalaxyMapTlkService _service;
    private readonly IReadOnlyList<TlkExportTarget> _targets;
    private readonly Func<TlkExportTarget, int, string, bool, bool, WorkflowResult> _stage;
    private TlkAppendPlan? _append;
    private string _previousId = "";
    private Entry[] _entries = [];
    private bool _loading;
    private bool _selecting;
    private bool _dirty;
    private bool _syncRequested;
    private string? _original;
    private string? _paired;
    private bool UpdateBoth => Both.Visibility == Visibility.Visible && Both.IsChecked == true;
    private TlkExportTarget? Target => Exports.SelectedItem as TlkExportTarget;
    private int Id => int.TryParse(StringId.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
        ? value : -1;

    public TlkEditorWindow(GalaxyMapModule module, GalaxyMapTlkService service,
        IReadOnlyList<TlkExportTarget> targets, string? reference,
        Func<TlkExportTarget, int, string, bool, bool, WorkflowResult> stage)
    {
        _service = service;
        _targets = targets;
        _stage = stage;
        InitializeComponent();
        DarkTitleBar.Apply(this);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        ModuleName.Text = $"{module.Name}    /    {module.Tag}";
        StringId.Text = reference?.Trim() ?? string.Empty;
        LoadText();
        Locales.ItemsSource = targets.Select(item => item.Locale).Distinct().OrderBy(locale => locale.ToString());
        Locales.SelectedItem = module.TlkLocale;
        if (Locales.SelectedIndex < 0)
            Status.Text = $"There is no editable {module.TlkLocale} GlobalTlk. Choose an available locale explicitly.";
        Loaded += (_, _) =>
        {
            if (Draft.IsEnabled) Draft.Focus();
            else StringId.Focus();
        };
    }

    private void Locale_Changed(object sender, SelectionChangedEventArgs e)
    {
        Exports.ItemsSource = _targets.Where(target => Equals(target.Locale, Locales.SelectedItem)).ToArray();
        if (Exports.Items.Count > 0) Exports.SelectedIndex = 0;
    }

    private void Export_Changed(object sender, SelectionChangedEventArgs e) => RefreshExport();

    private void RefreshExport()
    {
        Exports.ToolTip = Target?.PackagePath;
        _entries = Target is { } target
            ? _service.StringRefs(target).Select(id => new Entry(id, _service.Text(target, id) ?? "",
                _service.IsStaged(target, id))).ToArray()
            : [];
        Filter();
        LoadText();
    }

    private void Entry_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_selecting && Entries.SelectedItem is Entry entry)
            StringId.Text = entry.Id.ToString(CultureInfo.InvariantCulture);
    }

    private void Search_Changed(object sender, TextChangedEventArgs e) => Filter();

    private void Filter()
    {
        var term = Search.Text.Trim();
        var results = term.Length == 0 ? _entries : _entries.Where(entry =>
            entry.Id.ToString(CultureInfo.InvariantCulture).Contains(term, StringComparison.Ordinal) ||
            entry.Text.Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray();
        Entries.ItemsSource = results;
        Count.Text = $"{results.Length:N0} of {_entries.Length:N0} references";
        SelectCurrentId();
    }

    private void SelectCurrentId()
    {
        _selecting = true;
        try
        {
            var id = Id;
            Entries.SelectedItem = Entries.Items.OfType<Entry>().FirstOrDefault(entry => entry.Id == id);
            if (Entries.SelectedItem is { } selected) Entries.ScrollIntoView(selected);
        }
        finally
        {
            _selecting = false;
        }
    }

    private void StringId_Changed(object sender, TextChangedEventArgs e)
    {
        SelectCurrentId();
        LoadText();
    }

    private void NewString_Click(object sender, RoutedEventArgs e)
    {
        if (_dirty || _append is not null || Target is not { } target) return;
        _append = _service.PlanAppend(target, _targets);
        if (_append is null)
        {
            Status.Text = "This TLK already uses the highest possible StrRef. Enter an unused ID manually.";
            return;
        }
        _previousId = StringId.Text;
        SelectId(_append.StringRef.ToString(CultureInfo.InvariantCulture));
        Draft.Focus();
    }

    private void SelectId(string id)
    {
        if (StringId.Text == id) LoadText();
        else StringId.Text = id;
    }

    private void Revert_Click(object sender, RoutedEventArgs e)
    {
        if (_append is null) LoadText();
        else
        {
            _append = null;
            SelectId(_previousId);
        }
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        Draft.Text = MapText.Text;
        Draft.Focus();
    }

    private void Both_Click(object sender, RoutedEventArgs e)
    {
        // Rechecking a divergent pair can intentionally copy this line to the other export.
        // Merely browsing with pairing enabled must never create a draft.
        _syncRequested = UpdateBoth && _original is not null && _original != _paired;
        UpdateDestinations();
        UpdateDraft();
    }

    private void Draft_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_loading) UpdateDraft();
    }

    private void LoadText()
    {
        _loading = true;
        var target = Target;
        var valid = target is not null && Id > 0;
        var lookup = valid ? _service.Find(target!.Locale, Id) : null;
        var sibling = valid ? GalaxyMapTlkService.Counterpart(target!, _targets) : null;
        _original = valid ? _service.Text(target!, Id) : null;
        _paired = sibling is null ? null : _service.Text(sibling, Id);
        var hasPair = _append is null ? sibling is not null : _append.Targets.Any(t =>
            !t.ExportPath.Equals(target!.ExportPath, StringComparison.OrdinalIgnoreCase));
        Both.Visibility = hasPair ? Visibility.Visible : Visibility.Collapsed;
        var male = target?.ExportPath.EndsWith("_M", StringComparison.OrdinalIgnoreCase) == true;
        var other = male ? "Female" : "Male";
        Both.Content = _append is null ? $"Also update {other} TLK in this PCC" : $"Also add to {other} TLK in each PCC";
        _syncRequested = false;
        Draft.IsEnabled = valid;
        Draft.Text = _original ?? string.Empty;
        Draft.IsUndoEnabled = false;
        Draft.IsUndoEnabled = true;
        MapText.Text = lookup?.Text ?? string.Empty;
        MapSource.Text = lookup is null ? "No current string for this StrRef"
            : $"Current string  ·  {Path.GetFileName(lookup.SourcePackage)}  /  {lookup.SourceExportName}";
        MapSource.ToolTip = $"{MapSource.Text}\n{MapText.ToolTip}";
        CopyToDraft.IsEnabled = lookup is not null;
        var variant = !hasPair ? "" : male ? "Male  ·  " : "Female  ·  ";
        if (!valid) Role.Text = "Enter a positive StrRef";
        else if (_append is not null) Role.Text = variant + "New string";
        else if (_service.IsStaged(target!, Id)) Role.Text = variant + "Staged";
        else Role.Text = variant + (_original is null ? "New in this export" : "Edit existing text");
        _loading = false;
        UpdateDestinations();
        UpdateDraft();
    }

    private void UpdateDestinations()
    {
        if (_append is not null && Target is { } target)
        {
            var files = _append.ForExport(target, UpdateBoth).Select(t => t.FileName).Distinct().ToArray();
            OtherText.Text = files.Length > 1 ? $"Adds the same starting text to {files.Length} language PCCs."
                : $"Adds this string to {target.FileName}.";
            OtherText.ToolTip = string.Join(Environment.NewLine, files);
            OtherText.SetResourceReference(ForegroundProperty, "AccentBrush");
            return;
        }
        OtherText.Text = Both.Visibility != Visibility.Visible ? "" : _original == _paired
            ? "The two exports currently match." : $"Paired export  ·  {_paired ?? "(no text)"}";
        OtherText.ToolTip = _paired;
        OtherText.SetResourceReference(ForegroundProperty,
            UpdateBoth && _original != _paired ? "WarningBrush" : "MutedTextBrush");
    }

    private void UpdateDraft()
    {
        var text = Draft.Text.ReplaceLineEndings("\n");
        _dirty = Draft.IsEnabled && (_syncRequested || text != (_original ?? "").ReplaceLineEndings("\n"));
        Stage.IsEnabled = _dirty;
        Revert.IsEnabled = _dirty || _append is not null;
        Revert.Content = _append is null ? "Revert draft" : "Cancel new string";
        var browsing = !_dirty && _append is null;
        NewString.IsEnabled = browsing && Target is not null;
        Locales.IsEnabled = Exports.IsEnabled = Search.IsEnabled = Entries.IsEnabled = browsing;
        StringId.IsReadOnly = !browsing;
        if (_append is not null)
        {
            Status.Text = "Stage the new string, then switch locale to edit each translation.";
            return;
        }
        Status.Text = _dirty
            ? "Stage or revert this draft before switching strings. Commit writes the PCC."
            : "Select a string, enter a StrRef or click + New string.";
    }

    private void Stage_Click(object sender, RoutedEventArgs e)
    {
        if (!_dirty || Target is not { } target) return;
        var result = _stage(target, Id, Draft.Text, UpdateBoth, _append is not null);
        if (!result.Succeeded)
        {
            Status.Text = result.Error ?? result.Message;
            return;
        }
        // Reveal a new row even when the previous list was filtered.
        _dirty = false;
        if (_append is not null)
        {
            _append = null;
            Search.Clear();
        }
        RefreshExport();
        Status.Text = result.Message;
        if (Entries.SelectedItem is not null) Entries.Focus();
        else
        {
            StringId.Focus();
            StringId.SelectAll();
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.S)
        {
            e.Handled = true;
            Stage_Click(sender, e);
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_dirty) return;
        var confirm = new ConfirmationWindow("Unstaged talk text", "Discard the current TLK draft?",
            "Discard", "Keep editing") { Owner = this };
        confirm.ShowDialog();
        e.Cancel = confirm.Choice != ConfirmationChoice.Primary;
    }
}
