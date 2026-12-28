using System.ComponentModel;
using System.Globalization;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using LE1GalaxyMapEditor.Infrastructure;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Services;
using LE1GalaxyMapEditor.ViewModels;

namespace LE1GalaxyMapEditor.Views;

public sealed class IsDesignerTarget : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values is [PlanetAppearancePreset preset, GalaxyMapRowKey key, string module] &&
        preset.PlanetKey == key && string.Equals(preset.ModuleTag, module, StringComparison.OrdinalIgnoreCase);

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public partial class PlanetDesignerWindow : Window
{
    private PlanetAppearancePreset? _mouseNavigatedPreset;
    private bool _restoringPresetSelection;

    public PlanetDesignerWindow(PlanetDesignerViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        DarkTitleBar.Apply(this);
        Preview.Attach(this, viewModel);
        AttachTemplatePreviews();
        Activated += (_, _) => ViewModel.RefreshModuleAvailability();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
    }

    public PlanetDesignerViewModel ViewModel => (PlanetDesignerViewModel)DataContext;
    public PlanetDesignerWindowDiagnostics Diagnostics => Preview.Diagnostics;

    /// <summary>
    /// Measures the expensive expanded preset tree before an HWND is made visible,
    /// so the first displayed frame already contains the dark designer surface.
    /// </summary>
    public void PrepareForFirstShow()
    {
        if (IsLoaded)
        {
            return;
        }

        ApplyTemplate();
        var layoutWidth = double.IsFinite(Width) ? Width : MinWidth;
        var layoutHeight = double.IsFinite(Height) ? Height : MinHeight;
        if (Content is FrameworkElement content)
        {
            content.ApplyTemplate();
            content.Measure(new Size(layoutWidth, layoutHeight));
            content.Arrange(new Rect(0, 0, layoutWidth, layoutHeight));
            content.UpdateLayout();
        }
    }

    private void LinkModuleTexture_OnClick(object sender, RoutedEventArgs eventArgs)
    {
        var dialog = new PlanetTextureLinkWindow { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            ViewModel.LinkModuleTexture(dialog.Request);
        }
    }

    private void ManageModuleTextures_OnClick(object sender, RoutedEventArgs eventArgs)
    {
        ViewModel.RefreshLinkedTextureState();
        var manager = new PlanetTextureManagerWindow(ViewModel.GetLinkedTextureOptions()) { Owner = this };
        if (manager.ShowDialog() != true || manager.SelectedOption is not { } option)
        {
            return;
        }

        var referenceWarning = option.ReferenceCount == 0
            ? "No Planet rows currently reference it."
            : $"{option.ReferenceCount} Planet row" + (option.ReferenceCount == 1 ? " currently references" : "s currently reference") +
              " it and will use a fallback preview until changed.";
        var confirmation = new ConfirmationWindow(
            "Unlink Planet texture",
            $"Unlink {option.InMemoryPath} from {option.ModuleTag}?\n\n{referenceWarning}\n\n" +
            "The module preview file will not be deleted.",
            "Unlink texture",
            "Keep linked")
        {
            Owner = this
        };
        confirmation.ShowDialog();
        if (confirmation.Choice == ConfirmationChoice.Primary)
        {
            ViewModel.UnlinkModuleTexture(option);
        }
    }

    public bool NavigateToPlanet(GalaxyMapRowKey key, string? moduleTag = null) =>
        TryNavigateToPlanet(key, moduleTag, null);

    private void PresetTree_OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs eventArgs)
    {
        if (ItemsControl.ContainerFromElement(PresetTree, eventArgs.OriginalSource as DependencyObject)
                is not TreeViewItem { DataContext: PlanetAppearancePreset preset })
        {
            return;
        }

        if (!TryNavigateToPlanet(preset.PlanetKey, preset.ModuleTag, preset.PlanetName))
        {
            eventArgs.Handled = true;
            return;
        }

        _mouseNavigatedPreset = preset;
    }

    private void PresetTree_OnSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> eventArgs)
    {
        if (_restoringPresetSelection || eventArgs.NewValue is not PlanetAppearancePreset preset)
        {
            return;
        }

        if (ReferenceEquals(_mouseNavigatedPreset, preset))
        {
            _mouseNavigatedPreset = null;
            return;
        }

        if (!TryNavigateToPlanet(preset.PlanetKey, preset.ModuleTag, preset.PlanetName))
        {
            RestorePresetSelection(eventArgs.OldValue, eventArgs.NewValue);
        }
    }

    private bool TryNavigateToPlanet(GalaxyMapRowKey key, string? moduleTag, string? destinationName)
    {
        var choice = PlanetDesignerNavigationChoice.Discard;
        var samePlanet = key == ViewModel.PlanetKey &&
                         (moduleTag is null || string.Equals(
                             moduleTag,
                             ViewModel.ModuleTag,
                             StringComparison.OrdinalIgnoreCase));
        if (!samePlanet && (ViewModel.IsDirty || ViewModel.IsNewPlanet))
        {
            var dialog = new ConfirmationWindow(
                "Unapplied Planet appearance",
                $"Apply the changes to {ViewModel.PlanetName} before switching to {destinationName ?? $"Planet row {key.RowId}"}?",
                "Apply",
                "Discard",
                "Cancel") { Owner = this };
            dialog.ShowDialog();
            choice = dialog.Choice switch
            {
                ConfirmationChoice.Primary => PlanetDesignerNavigationChoice.Apply,
                ConfirmationChoice.Secondary => PlanetDesignerNavigationChoice.Discard,
                _ => PlanetDesignerNavigationChoice.Cancel
            };
        }

        return ViewModel.TryNavigateToPlanet(key, moduleTag, choice);
    }

    private void RestorePresetSelection(object? oldValue, object? newValue)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _restoringPresetSelection = true;
            try
            {
                if (FindTreeItem(PresetTree, newValue) is { } rejected)
                {
                    rejected.IsSelected = false;
                }
                if (FindTreeItem(PresetTree, oldValue) is { } previous)
                {
                    previous.IsSelected = true;
                }
            }
            finally
            {
                _restoringPresetSelection = false;
            }
        }, DispatcherPriority.Input);
    }

    private static TreeViewItem? FindTreeItem(ItemsControl parent, object? item)
    {
        if (item is null)
        {
            return null;
        }

        if (parent.ItemContainerGenerator.ContainerFromItem(item) is TreeViewItem direct)
        {
            return direct;
        }

        foreach (var childItem in parent.Items)
        {
            if (parent.ItemContainerGenerator.ContainerFromItem(childItem) is TreeViewItem child &&
                FindTreeItem(child, item) is { } descendant)
            {
                return descendant;
            }
        }

        return null;
    }

    private void CopyAppearance_OnClick(object sender, RoutedEventArgs eventArgs)
    {
        if (sender is MenuItem { DataContext: PlanetAppearancePreset preset })
        {
            ViewModel.CopyAppearance(preset);
        }
    }

    private void CopyDraft_OnClick(object sender, RoutedEventArgs e) => ViewModel.CopyDraft();

    private void PasteAppearance_OnClick(object sender, RoutedEventArgs eventArgs) => ViewModel.PasteAppearance();

    private void ResetDraft_OnClick(object sender, RoutedEventArgs e) => ViewModel.ResetDraft();

    private void ResetField_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PlanetAppearanceFieldViewModel field })
            ViewModel.ResetField(field);
    }

    private void DeleteTemplate_OnClick(object sender, RoutedEventArgs e)
    {
        if (TemplateList.SelectedItem is not PlanetAppearanceTemplate template) return;
        var dialog = new ConfirmationWindow("Delete template", $"Delete “{template.Name}” from your personal templates?",
            "Delete", "Keep template") { Owner = this };
        dialog.ShowDialog();
        if (dialog.Choice == ConfirmationChoice.Primary) ViewModel.DeleteTemplateCommand.Execute(template);
    }

    private void TemplateList_OnMouseDoubleClick(object sender, MouseButtonEventArgs eventArgs)
    {
        if (TemplateList.SelectedItem is PlanetAppearanceTemplate template)
        {
            ViewModel.UseTemplate(template);
        }
    }

    private void SaveTemplate_OnClick(object sender, RoutedEventArgs eventArgs)
    {
        var dialog = new PlanetTemplateWindow { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            ViewModel.SaveTemplate(dialog.TemplateName, dialog.Description);
        }
    }

    private void PackedColor_OnClick(object sender, RoutedEventArgs eventArgs)
    {
        if (sender is not FrameworkElement { DataContext: PlanetAppearanceFieldViewModel field }) return;
        var original = field.Primary.Value;
        var dialog = new ColorPickerWindow(field.Primary.Value) { Owner = this };
        ViewModel.BeginDraftPropertyEdit();
        try
        {
            dialog.PreviewColorChanged += value => field.Primary.Value = value;
            if (dialog.ShowDialog() == true && dialog.Result is { } result)
            {
                field.Primary.Value = result;
            }
            else
            {
                field.Primary.Value = original;
            }
        }
        finally
        {
            ViewModel.EndDraftPropertyEdit();
        }
    }

    private void HdrColor_OnClick(object sender, RoutedEventArgs eventArgs)
    {
        if (sender is not FrameworkElement { DataContext: PlanetAppearanceFieldViewModel { Components.Count: 4 } field }) return;
        var originalValues = field.Components.Select(component => component.Value).ToArray();
        var values = originalValues.Select(value =>
            PlanetAppearanceCodec.TryParseFloat(value, out var parsed) ? parsed : 0).ToArray();
        var original = new Vector4(values[0], values[1], values[2], values[3]);
        var dialog = new HdrColorPickerWindow(original) { Owner = this };
        void ApplyColor(Vector4 selected)
        {
            field.Components[0].Value = PlanetAppearanceCodec.Format(selected.X);
            field.Components[1].Value = PlanetAppearanceCodec.Format(selected.Y);
            field.Components[2].Value = PlanetAppearanceCodec.Format(selected.Z);
            field.Components[3].Value = PlanetAppearanceCodec.Format(selected.W);
        }

        ViewModel.BeginDraftPropertyEdit();
        try
        {
            dialog.PreviewColorChanged += ApplyColor;
            if (dialog.ShowDialog() == true && dialog.SelectedColor is { } selected)
            {
                ApplyColor(selected);
            }
            else
            {
                for (var index = 0; index < field.Components.Count; index++)
                {
                    field.Components[index].Value = originalValues[index];
                }
            }
        }
        finally
        {
            ViewModel.EndDraftPropertyEdit();
        }
    }

    private void PropertySlider_OnDragStarted(object sender, DragStartedEventArgs eventArgs) =>
        ViewModel.BeginDraftPropertyEdit();

    private void PropertySlider_OnDragCompleted(object sender, DragCompletedEventArgs eventArgs) =>
        ViewModel.EndDraftPropertyEdit();

    private void Close_OnClick(object sender, RoutedEventArgs eventArgs) => Close();

    private void Window_OnClosing(object? sender, CancelEventArgs eventArgs) =>
        eventArgs.Cancel = !ConfirmClose();

    internal bool ConfirmClose()
    {
        if (!ViewModel.IsDirty && !ViewModel.IsNewPlanet) return true;
        var dialog = new ConfirmationWindow(
            "Unapplied Planet appearance",
            "Apply this Planet appearance before closing the designer?",
            "Apply",
            "Discard",
            "Cancel") { Owner = this };
        dialog.ShowDialog();
        return dialog.Choice == ConfirmationChoice.Secondary ||
               dialog.Choice == ConfirmationChoice.Primary && ViewModel.TryApply();
    }

    private void Window_OnPreviewKeyDown(object sender, KeyEventArgs eventArgs)
    {
        var modifiers = Keyboard.Modifiers;
        var searchFocused = PresetSearch.IsKeyboardFocused || ParameterSearch.IsKeyboardFocused;
        if (eventArgs.Key == Key.Escape)
        {
            if (Keyboard.FocusedElement is ComboBox { IsDropDownOpen: true } or ComboBoxItem) return;
            if (searchFocused && Keyboard.FocusedElement is TextBox { Text.Length: > 0 } box) box.Clear();
            else Close();
        }
        else if (modifiers == ModifierKeys.Control && eventArgs.Key == Key.B)
        {
            Preview.ToggleComparison();
        }
        else if (modifiers == ModifierKeys.Control && eventArgs.Key == Key.F)
        {
            ParameterSearch.Focus();
            ParameterSearch.SelectAll();
        }
        else
        {
            if (!modifiers.HasFlag(ModifierKeys.Control)) return;
            if (modifiers == ModifierKeys.Control && searchFocused && eventArgs.Key is Key.Z or Key.Y) return;
            ICommand? command = eventArgs.Key switch
            {
                Key.S => ViewModel.ApplyCommand,
                Key.Z => ViewModel.UndoCommand,
                Key.Y => ViewModel.RedoCommand,
                _ => null
            };
            if (command is null) return;
            if (command.CanExecute(null)) command.Execute(null);
            else if (eventArgs.Key == Key.S) ViewModel.ExplainUnavailableApply();
        }
        eventArgs.Handled = true;
    }
}
