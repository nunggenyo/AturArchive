using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AturArchive.App.ViewModels;

namespace AturArchive.App.Views;

/// <summary>Code-behind only forwards UI events (selection, drag and drop, keyboard) to the view model.</summary>
public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private Point _dragStart;
    private bool _dragCandidate, _draggingOut;

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        DataContext = _vm = vm;
        ApplyScale();
        vm.PropertyChanged += OnVmChanged;
    }

    private void OnVmChanged(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.UiScale)) ApplyScale();
        if (e.PropertyName is nameof(MainViewModel.SortColumn) or nameof(MainViewModel.SortAscending)) UpdateSortArrows();
    }

    private void ApplyScale() => Root.LayoutTransform = new ScaleTransform(_vm.UiScale, _vm.UiScale);

    private void UpdateSortArrows()
    {
        foreach (var c in FileGrid.Columns)
            c.SortDirection = c.SortMemberPath == _vm.SortColumn ? (_vm.SortAscending ? ListSortDirection.Ascending : ListSortDirection.Descending) : null;
    }

    private void FileGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) => _vm.SetSelection(FileGrid.SelectedItems);

    private void FileGrid_Sorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true; // sorting is done by the view model so folders always stay first
        _vm.SortBy(e.Column.SortMemberPath);
    }

    private void FileGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && FindParent<DataGridRow>(d) != null && _vm.OpenSelectedCommand.CanExecute(null)) _vm.OpenSelectedCommand.Execute(null);
    }

    private void FileGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _vm.OpenSelectedCommand.CanExecute(null)) { _vm.OpenSelectedCommand.Execute(null); e.Handled = true; }
        else if (e.Key == Key.Back && _vm.UpCommand.CanExecute(null)) { _vm.UpCommand.Execute(null); e.Handled = true; }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        if (ctrl && e.Key == Key.F) { FocusSearch(); e.Handled = true; }
        else if (ctrl && e.Key == Key.A && !SearchBox.IsKeyboardFocused && _vm.HasArchive) { FileGrid.Focus(); FileGrid.SelectAll(); e.Handled = true; }
        else if (e.Key == Key.Escape)
        {
            if (_vm.IsSearching) { _vm.ClearSearchCommand.Execute(null); e.Handled = true; FileGrid.Focus(); }
        }
    }

    private void FocusSearch() { SearchBox.Focus(); SearchBox.SelectAll(); }
    private void Find_Click(object sender, RoutedEventArgs e) => FocusSearch();
    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    // ---- drag files out of the archive (to Explorer)
    private void FileGrid_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(null);
        _dragCandidate = e.OriginalSource is DependencyObject d && FindParent<DataGridRow>(d) is { IsSelected: true };
    }

    private void FileGrid_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragCandidate || e.LeftButton != MouseButtonState.Pressed || _draggingOut) return;
        var diff = e.GetPosition(null) - _dragStart;
        if (Math.Abs(diff.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(diff.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _dragCandidate = false;
        var files = _vm.PrepareDragFiles();
        if (files is not { Length: > 0 }) return;
        _draggingOut = true;
        try { DragDrop.DoDragDrop(FileGrid, new DataObject(DataFormats.FileDrop, files), DragDropEffects.Copy); }
        finally { _draggingOut = false; }
    }

    // ---- drop files / archives onto the window
    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = !_draggingOut && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (_draggingOut || e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        try { await _vm.HandleDropAsync(paths); } catch (Exception ex) { _vm.HandleError(ex); }
    }

    private static T? FindParent<T>(DependencyObject d) where T : DependencyObject
    {
        while (d != null) { if (d is T t) return t; d = VisualTreeHelper.GetParent(d); }
        return null;
    }
}
