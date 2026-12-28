using System.Windows;
using LE1GalaxyMapEditor.Controls;
using LE1GalaxyMapEditor.Models;

namespace LE1GalaxyMapEditor.ViewModels;

public sealed partial class MainViewModel
{
    public void SetShiftDragMode(bool enabled)
        => IsShiftDragMode = enabled;

    public bool BeginCoordinateDrag(GalaxyMapRow row)
    {
        if (Workspace is null || row is not GalaxyMapMarker marker)
        {
            return false;
        }

        if (_coordinateDrag is not null)
        {
            CompleteCoordinateDrag(cancel: true);
        }

        if (!Workspace.Modules.Any(module => !module.IsReadOnly && !module.IsBaseGame))
        {
            return Fail("Create or open a writable module before moving a map marker.");
        }

        _coordinateDrag = new CoordinateDragSession(marker, marker.X, marker.Y, CaptureView());
        OnPropertyChanged(nameof(HasActiveCoordinateDrag));
        ErrorMessage = string.Empty;
        StatusMessage = $"Dragging {marker.DisplayName}. Release Shift or the mouse button to stage its coordinates.";
        return true;
    }

    public Point PreviewCoordinateDrag(GalaxyMapRow row, Point normalizedPosition)
    {
        var rounded = CoordinateGridLayer.RoundNormalizedPosition(normalizedPosition);
        if (_coordinateDrag is not { } session || session.Row.Key != row.Key)
        {
            return rounded;
        }

        PreviewPosition(session.Row, rounded.X, rounded.Y);
        return rounded;
    }

    public bool CompleteCoordinateDrag(bool cancel = false)
    {
        if (_coordinateDrag is not { } session)
        {
            return false;
        }

        // A modal picker consumes mouse-up and deactivates the main window.
        // Finish the gesture first and keep the preview visible while choosing.
        _coordinateDrag = null;
        OnPropertyChanged(nameof(HasActiveCoordinateDrag));
        var (finalX, finalY) = (session.Row.X, session.Row.Y);
        var moved = !finalX.Equals(session.OriginalX) || !finalY.Equals(session.OriginalY);
        GalaxyMapModule? target = null;
        try
        {
            if (moved && !cancel) target = ResolveWritableTarget(session.Row);
        }
        finally
        {
            if (moved) PreviewPosition(session.Row, session.OriginalX, session.OriginalY);
        }

        if (cancel)
        {
            StatusMessage = $"Cancelled coordinate move for {session.Row.DisplayName}.";
            return true;
        }

        if (!moved)
        {
            StatusMessage = $"{session.Row.DisplayName} stayed at {finalX:0.00}, {finalY:0.00}.";
            return true;
        }

        if (target is null) return false;
        var layer = Workspace?.ModuleLayers.FirstOrDefault(candidate => candidate.Module == target);
        if (layer is null) return Fail("The selected module is no longer open.");
        var result = _rowAuthoring.StageCoordinates(
            session.Row,
            layer,
            finalX,
            finalY,
            CaptureHistoryPresentation(session.Row.Key, session.View));
        if (!result.Succeeded)
        {
            return Fail(result.Error ?? result.Message);
        }

        RefreshWorkspace(
            result.SelectionKey,
            session.View,
            result.Message,
            preserveHierarchy: true,
            deferValidation: true);
        ErrorMessage = string.Empty;
        return true;
    }

    // Both the live preview and the reset before committing must bypass normal field edits.
    private void PreviewPosition(GalaxyMapMarker marker, double x, double y)
    {
        try
        {
            _isApplying = true;
            marker.X = x;
            marker.Y = y;
            if (CurrentViewModel is MapViewModelBase map) map.Refresh();
        }
        finally
        {
            _isApplying = false;
        }
    }

    private sealed record CoordinateDragSession(
        GalaxyMapMarker Row,
        double OriginalX,
        double OriginalY,
        ViewContext View);
}
