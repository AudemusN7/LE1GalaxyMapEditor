using System.IO;
using System.Windows;
using System.Windows.Controls;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Infrastructure;
using LE1GalaxyMapEditor.Workflows.Ports;
using LegendaryExplorerCore.Packages;
using Microsoft.Win32;

namespace LE1GalaxyMapEditor.Views;

public partial class ModuleSetupWindow : Window
{
    private readonly Func<bool>? _setActiveAction;
    private readonly Func<bool>? _unlinkAction;
    private readonly Func<bool>? _forgetAction;
    private readonly bool _identityReadOnly;
    private readonly List<string> _resourcePackagePaths = [];
    private bool _tagWasEdited;

    public ModuleSetupWindow(
        bool selectParentFolder,
        string folderPath,
        string suggestedName,
        string suggestedTag,
        ModuleIdReservations suggestedReservations,
        int suggestedLoadOrder = 1,
        bool isEditing = false,
        ModuleColor suggestedColor = ModuleColor.Cyan,
        bool canSetActive = false,
        bool isActive = false,
        Func<bool>? setActiveAction = null,
        Func<bool>? unlinkAction = null,
        bool identityReadOnly = false,
        MELocalization suggestedTlkLocale = MELocalization.INT,
        IReadOnlyList<string>? suggestedResourcePackages = null,
        Func<bool>? forgetAction = null)
    {
        InitializeComponent();
        DarkTitleBar.Apply(this);
        _setActiveAction = setActiveAction;
        _unlinkAction = unlinkAction;
        _forgetAction = forgetAction;
        _identityReadOnly = identityReadOnly;
        ColorBox.ItemsSource = Enum.GetValues<ModuleColor>().Where(color => color != ModuleColor.BaseGameBlue);
        ColorBox.SelectedItem = suggestedColor == ModuleColor.BaseGameBlue ? ModuleColor.Cyan : suggestedColor;
        FolderBox.Text = folderPath;
        NameBox.Text = suggestedName;
        TagBox.Text = suggestedTag;
        LoadOrderBox.Text = suggestedLoadOrder.ToString();
        Ranges.SetRanges(suggestedReservations);
        TlkLocaleBox.ItemsSource = GalaxyMapModule.SupportedTlkLocales.OrderBy(locale => locale.ToString());
        TlkLocaleBox.SelectedItem = GalaxyMapModule.SupportedTlkLocales.Contains(suggestedTlkLocale)
            ? suggestedTlkLocale
            : MELocalization.INT;
        ResourcePackageList.SelectionChanged += (_, _) => RemoveResource.IsEnabled = ResourcePackageList.SelectedItem is string;
        AddResourcePackages(suggestedResourcePackages ?? []);
        PccSettingsPanel.Visibility = identityReadOnly ? Visibility.Visible : Visibility.Collapsed;

        if (identityReadOnly)
        {
            HeadingText.Text = "CREATE GALAXY-MAP PCC";
            ExplanationText.Text =
                "The display name is editor-only. DLC tag and mount priority come from AutoLoad.ini. " +
                "Choose the editor colour and reserved row ranges.";
            TagBox.IsReadOnly = true;
            LoadOrderBox.IsReadOnly = true;
            FolderLabel.Text = "PCC destination";
            FolderBox.IsReadOnly = true;
            BrowseButton.Visibility = Visibility.Collapsed;
            AcceptButton.Content = "Create PCC";
        }

        if (isEditing)
        {
            HeadingText.Text = "EDIT MODULE";
            ExplanationText.Text = identityReadOnly
                ? "Display name, editor colour, TLK locale, resource PCCs, and reservations are staged until Commit. AutoLoad tag and mount priority remain read-only."
                : "Changes to module metadata are staged until Commit changes is pressed.";
            FolderLabel.Text = identityReadOnly ? "Galaxy-map PCC" : "Module folder";
            FolderBox.IsReadOnly = true;
            BrowseButton.Visibility = Visibility.Collapsed;
            AcceptButton.Content = "Apply changes";
            SetActiveButton.Visibility = canSetActive ? Visibility.Visible : Visibility.Collapsed;
            SetActiveButton.IsEnabled = canSetActive && !isActive;
            SetActiveButton.ToolTip = isActive
                ? "This is the active editing module."
                : "Use this module as the target for new rows and overrides.";
            UnlinkButton.Visibility = unlinkAction is null ? Visibility.Collapsed : Visibility.Visible;
            UnlinkButton.ToolTip = "Remove this module from the workspace without deleting its files.";
            ForgetButton.Visibility = forgetAction is null ? Visibility.Collapsed : Visibility.Visible;
            ForgetButton.ToolTip = "Unlink this module and delete only its editor profile. DLC files remain untouched.";
        }

        if (!selectParentFolder && !isEditing && !identityReadOnly)
        {
            HeadingText.Text = "MOUNT READ-ONLY MODULE";
            ExplanationText.Text = "The selected _part CSVs will be mounted above lower layers without being modified.";
            FolderLabel.Text = "Source folder";
            FolderBox.IsReadOnly = true;
            BrowseButton.Visibility = Visibility.Collapsed;
            AcceptButton.Content = "Mount module";
        }
    }

    public ModuleSetupResult? Result { get; private set; }

    private void SetActiveButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_setActiveAction?.Invoke() != true)
        {
            ErrorText.Text = "The module could not be made active.";
            return;
        }

        SetActiveButton.IsEnabled = false;
        SetActiveButton.ToolTip = "This is the active editing module.";
        ErrorText.Text = string.Empty;
    }

    private void UnlinkButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_unlinkAction?.Invoke() == true)
        {
            DialogResult = false;
        }
    }

    private void ForgetButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_forgetAction?.Invoke() == true)
        {
            DialogResult = false;
        }
    }

    private void BrowseButton_OnClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose the parent folder for galaxy-map modules" };
        if (Directory.Exists(FolderBox.Text))
        {
            dialog.InitialDirectory = FolderBox.Text;
        }

        if (dialog.ShowDialog(this) == true)
        {
            FolderBox.Text = dialog.FolderName;
        }
    }

    private void NameBox_OnTextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_identityReadOnly && !_tagWasEdited && TagBox is not null)
        {
            TagBox.Text = GalaxyMapModule.SuggestTag(NameBox.Text);
        }
    }

    private void TagBox_OnTextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded && TagBox.IsKeyboardFocusWithin)
        {
            _tagWasEdited = true;
        }
    }

    private void AcceptButton_OnClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var name = RequireText(NameBox.Text, "Enter a module display name.");
            var tag = RequireText(TagBox.Text, "Enter a module tag.").ToUpperInvariant();
            if (!GalaxyMapModule.IsValidTag(tag))
            {
                throw new InvalidOperationException("The tag may contain only letters, numbers, underscores, and hyphens.");
            }

            if (ColorBox.SelectedItem is not ModuleColor color || color == ModuleColor.BaseGameBlue)
            {
                throw new InvalidOperationException("Choose one of the eight authoring-module colours.");
            }

            var selectedFolder = RequireText(FolderBox.Text, "Choose a module folder.");
            var directoryToValidate = _identityReadOnly
                ? Path.GetDirectoryName(selectedFolder)
                : selectedFolder;
            if (string.IsNullOrWhiteSpace(directoryToValidate) || !Directory.Exists(directoryToValidate))
            {
                throw new InvalidOperationException("The selected destination folder does not exist.");
            }

            var reservations = Ranges.ReadRanges();
            if (!int.TryParse(LoadOrderBox.Text.Trim(), out var loadOrder) || loadOrder < 0)
            {
                throw new InvalidOperationException("Mount priority must be a whole number of zero or greater.");
            }

            if (TlkLocaleBox.SelectedItem is not MELocalization tlkLocale ||
                !GalaxyMapModule.SupportedTlkLocales.Contains(tlkLocale))
            {
                throw new InvalidOperationException("Choose a supported TLK locale.");
            }

            Result = new ModuleSetupResult(
                name,
                tag,
                color,
                selectedFolder,
                reservations,
                loadOrder,
                tlkLocale,
                _resourcePackagePaths.ToArray());
            DialogResult = true;
        }
        catch (InvalidOperationException exception)
        {
            ErrorText.Text = exception.Message;
        }
    }

    private static string RequireText(string value, string message)
        => string.IsNullOrWhiteSpace(value) ? throw new InvalidOperationException(message) : value.Trim();

    private void AddResourcePackage_OnClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Register read-only resource PCCs",
            Filter = "LE1 package files (*.pcc)|*.pcc|All files (*.*)|*.*",
            Multiselect = true,
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) == true) AddResourcePackages(dialog.FileNames);
    }

    private void AddResourcePackages(IEnumerable<string> packages)
    {
        foreach (var package in packages)
        {
            if (string.IsNullOrWhiteSpace(package)) continue;
            var path = Path.GetFullPath(package);
            if (!_resourcePackagePaths.Contains(path, StringComparer.OrdinalIgnoreCase))
                _resourcePackagePaths.Add(path);
        }
        RefreshResourcePackages();
    }

    private void RemoveResourcePackage_OnClick(object sender, RoutedEventArgs e)
    {
        if (ResourcePackageList.SelectedItem is string selectedPath)
        {
            _resourcePackagePaths.RemoveAll(path =>
                string.Equals(path, selectedPath, StringComparison.OrdinalIgnoreCase));
            RefreshResourcePackages();
        }
    }

    private void RefreshResourcePackages()
    {
        ResourcePackageList.ItemsSource = null;
        ResourcePackageList.ItemsSource = _resourcePackagePaths.ToArray();
    }

}
