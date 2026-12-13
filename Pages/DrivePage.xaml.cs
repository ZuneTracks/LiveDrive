using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using LiveDrive.Helpers;
using LiveDrive.Models;
using LiveDrive.Services;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Navigation;

namespace LiveDrive.Pages
{
    public sealed partial class DrivePage : Page
    {
        private const string DriveSortSettingName = "DriveSort";
        private readonly AppServices _services;
        private readonly ObservableCollection<DriveItem> _items = new ObservableCollection<DriveItem>();
        private string _currentFolderId;
        private string _currentFolderName = "My drive";
        private string _driveSort;
        private bool _isSelecting;
        private bool _hasLoaded;
        private readonly Stack<FolderLocation> _history = new Stack<FolderLocation>();

        public DrivePage()
        {
            InitializeComponent();
            NavigationCacheMode = NavigationCacheMode.Required;
            _services = ((App)Application.Current).Services;
            ItemsList.ItemsSource = _items;
            ApplyDriveSort(ApplicationData.Current.LocalSettings.Values[DriveSortSettingName] as string);
            UpdateCommandState();
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            // Coming back from a file keeps the folder and scroll position; a fresh visit starts at the root.
            if (e.NavigationMode == NavigationMode.Back && _hasLoaded)
            {
                UpdateCommandState();
                return;
            }

            _history.Clear();
            _currentFolderId = null;
            _currentFolderName = "My drive";
            await LoadFolderAsync();
        }

        private async Task LoadFolderAsync()
        {
            LoadingPanel.Visibility = Visibility.Visible;
            EmptyPanel.Visibility = Visibility.Collapsed;
            try
            {
                var items = await _services.Graph.GetChildrenAsync(_currentFolderId, true);
                ClearDriveSelection();
                _items.Clear();
                foreach (var item in SortDriveItems(items))
                {
                    if (item.IsFolder)
                    {
                        item.ThumbnailUrl = null;
                    }
                    _items.Add(item);
                }
                _hasLoaded = true;
                UpdateBreadcrumb();
                UpdateCommandState();
                EmptyPanel.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception exception)
            {
                await PageFeedback.ShowErrorAsync(exception);
            }
            finally
            {
                LoadingPanel.Visibility = Visibility.Collapsed;
            }
        }

        private async void UpButton_Click(object sender, RoutedEventArgs e)
        {
            if (_history.Count > 0)
            {
                var location = _history.Pop();
                _currentFolderId = location.Id;
                _currentFolderName = location.Name;
                await LoadFolderAsync();
            }
        }

        private async void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            await LoadFolderAsync();
        }

        private void DriveSort_Click(object sender, RoutedEventArgs e)
        {
            ApplyDriveSort((sender as FrameworkElement).Tag as string);
            var sortedItems = SortDriveItems(_items).ToList();
            _items.Clear();
            foreach (var item in sortedItems)
            {
                _items.Add(item);
            }
        }

        private void ItemsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateCommandState();
        }

        private async void ItemsList_ItemClick(object sender, ItemClickEventArgs e)
        {
            var item = e.ClickedItem as DriveItem;
            if (item != null)
            {
                await ViewItemAsync(item);
            }
        }

        private void SelectAllButton_Click(object sender, RoutedEventArgs e)
        {
            if (ItemsList.SelectedItems.Count == _items.Count)
            {
                ClearDriveSelection();
            }
            else
            {
                ItemsList.SelectAll();
            }
            UpdateCommandState();
        }

        private void SelectionButton_Click(object sender, RoutedEventArgs e)
        {
            _isSelecting = !_isSelecting;
            ClearDriveSelection();
            ItemsList.SelectionMode = _isSelecting
                ? ListViewSelectionMode.Multiple
                : ListViewSelectionMode.None;
            ItemsList.IsItemClickEnabled = !_isSelecting;
            UpdateCommandState();
        }

        private async void ViewButton_Click(object sender, RoutedEventArgs e)
        {
            var item = GetSelectedItems().SingleOrDefault();
            if (item == null)
            {
                return;
            }

            await ViewItemAsync(item);
        }

        private async Task ViewItemAsync(DriveItem item)
        {
            if (item.IsFolder)
            {
                _history.Push(new FolderLocation(_currentFolderId, _currentFolderName));
                _currentFolderId = item.Id;
                _currentFolderName = item.Name;
                await LoadFolderAsync();
                return;
            }

            if (FileTypes.IsViewerImage(item))
            {
                // Swipe through every picture in this folder, starting with the one tapped.
                var photos = _items.Where(FileTypes.IsViewerImage).ToList();
                Frame.Navigate(typeof(PhotoViewerPage), new PhotoViewerRequest
                {
                    Items = photos,
                    SelectedIndex = Math.Max(0, photos.IndexOf(item))
                });
                return;
            }

            Frame.Navigate(typeof(FilePreviewPage), item);
        }

        private void DriveItem_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            e.Handled = true;
            var row = sender as FrameworkElement;
            var item = row?.DataContext as DriveItem;
            if (item == null)
            {
                return;
            }

            var menu = new MenuFlyout();
            AddMenuItem(menu, item.IsFolder ? "Open folder" : "View", () => ViewItemAsync(item));
            if (!item.IsFolder)
            {
                AddMenuItem(menu, "Open", () => FileActions.OpenAsync(_services, item, Transfer, false));
                AddMenuItem(menu, "Open with…", () => FileActions.OpenAsync(_services, item, Transfer, true));
                AddMenuItem(menu, "Save to phone", () => FileActions.SaveToPhoneAsync(_services, item, Transfer));
                AddMenuItem(menu, "Copy view link", () => FileActions.CopyShareLinkAsync(_services.Graph, item));
            }
            AddMenuItem(menu, "Open in browser", () => FileActions.OpenInBrowserAsync(_services.Graph, item));
            AddMenuItem(menu, "File info", () => FileInfoDialog.ShowAsync(item).AsTask());
            menu.ShowAt(row);
        }

        private static void AddMenuItem(MenuFlyout menu, string text, Func<Task> action)
        {
            var menuItem = new MenuFlyoutItem { Text = text };
            menuItem.Click += async (sender, args) => await action();
            menu.Items.Add(menuItem);
        }

        private async void SaveAsButton_Click(object sender, RoutedEventArgs e)
        {
            var item = GetSelectedItems().SingleOrDefault();
            if (item != null)
            {
                await FileActions.SaveToPhoneAsync(_services, item, Transfer);
            }
        }

        private async void FileInfoButton_Click(object sender, RoutedEventArgs e)
        {
            var item = GetSelectedItems().SingleOrDefault();
            if (item != null)
            {
                await FileInfoDialog.ShowAsync(item);
            }
        }

        private async void ShareButton_Click(object sender, RoutedEventArgs e)
        {
            var item = GetSelectedItems().SingleOrDefault();
            if (item != null)
            {
                await FileActions.CopyShareLinkAsync(_services.Graph, item);
            }
        }

        private async void CopyButton_Click(object sender, RoutedEventArgs e)
        {
            await StageClipboardAsync(DriveClipboardOperation.Copy);
        }

        private async void MoveButton_Click(object sender, RoutedEventArgs e)
        {
            await StageClipboardAsync(DriveClipboardOperation.Move);
        }

        private async Task StageClipboardAsync(DriveClipboardOperation operation)
        {
            var selectedItems = GetSelectedItems();
            if (selectedItems.Count == 0)
            {
                return;
            }

            _services.Clipboard.Store(selectedItems, _currentFolderId, operation);
            ClearDriveSelection();
            UpdateCommandState();
            try
            {
                var destination = await PickDestinationFolderAsync(
                    operation == DriveClipboardOperation.Copy ? "Choose copy destination" : "Choose move destination",
                    "Open folders to choose where the selected item(s) should be placed.",
                    "Paste here");
                if (destination == null)
                {
                    return;
                }
                if (!_services.Clipboard.CanPasteInto(destination.Id))
                {
                    await PageFeedback.ShowInfoAsync("Choose a different destination folder.");
                    return;
                }
                await PasteClipboardAsync(destination.Id, destination.Name);
            }
            catch (Exception exception)
            {
                await PageFeedback.ShowErrorAsync(exception);
            }
        }

        private async void PasteButton_Click(object sender, RoutedEventArgs e)
        {
            await PasteClipboardAsync(_currentFolderId, "this folder");
        }

        private async Task PasteClipboardAsync(string destinationFolderId, string destinationName)
        {
            if (!_services.Clipboard.CanPasteInto(destinationFolderId))
            {
                return;
            }
            try
            {
                var destinationId = destinationFolderId;
                if (string.IsNullOrEmpty(destinationId))
                {
                    destinationId = (await _services.Graph.GetRootFolderAsync()).Id;
                }

                foreach (var item in _services.Clipboard.Items)
                {
                    if (_services.Clipboard.Operation == DriveClipboardOperation.Copy)
                    {
                        await _services.Graph.CopyAsync(item, destinationId);
                    }
                    else
                    {
                        await _services.Graph.MoveAsync(item, destinationId);
                    }
                }

                var isMove = _services.Clipboard.Operation == DriveClipboardOperation.Move;
                var count = _services.Clipboard.Items.Count;
                if (isMove)
                {
                    _services.Clipboard.Clear();
                }
                await LoadFolderAsync();
                await PageFeedback.ShowInfoAsync((isMove ? "Moved " : "Copied ") + count + " item(s) to " + destinationName + ".");
            }
            catch (Exception exception)
            {
                await PageFeedback.ShowErrorAsync(exception);
            }
        }

        private async void DeleteButton_Click(object sender, RoutedEventArgs e)
        {
            var selectedItems = GetSelectedItems();
            if (selectedItems.Count == 0)
            {
                return;
            }

            var dialog = new ContentDialog
            {
                Title = "Delete selected items?",
                Content = "Delete " + selectedItems.Count + " item(s) from OneDrive? They can be restored from the OneDrive recycle bin.",
                PrimaryButtonText = "Delete",
                CloseButtonText = "Cancel"
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                return;
            }

            try
            {
                foreach (var item in selectedItems)
                {
                    await _services.Graph.DeleteAsync(item);
                }
                await LoadFolderAsync();
                await PageFeedback.ShowInfoAsync("Deleted " + selectedItems.Count + " item(s).");
            }
            catch (Exception exception)
            {
                await PageFeedback.ShowErrorAsync(exception);
            }
        }

        private async void UploadButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
                picker.FileTypeFilter.Add("*");
                var file = await picker.PickSingleFileAsync();
                if (file == null)
                {
                    return;
                }

                var destinationId = _currentFolderId;
                if (string.IsNullOrEmpty(destinationId))
                {
                    destinationId = (await _services.Graph.GetRootFolderAsync()).Id;
                }
                await Transfer.RunAsync("Uploading " + file.Name + "…",
                    (progress, token) => _services.Graph.UploadAsync(destinationId, file, progress, cancellationToken: token));
                await LoadFolderAsync();
                await PageFeedback.ShowInfoAsync("Uploaded to " + _currentFolderName + ".");
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                await PageFeedback.ShowErrorAsync(exception);
            }
        }

        private async Task<DriveItem> PickDestinationFolderAsync(string title, string instructions, string primaryButtonText)
        {
            return await OneDriveFolderPicker.PickAsync(_services.Graph, title, instructions, primaryButtonText);
        }

        private List<DriveItem> GetSelectedItems()
        {
            return ItemsList.SelectedItems.Cast<DriveItem>().ToList();
        }

        private void ClearDriveSelection()
        {
            if (ItemsList.SelectionMode != ListViewSelectionMode.None &&
                ItemsList.SelectedItems.Count > 0)
            {
                ItemsList.SelectedItems.Clear();
            }
        }

        private void UpdateCommandState()
        {
            var selectedItems = GetSelectedItems();
            var isSingleFile = selectedItems.Count == 1 && !selectedItems[0].IsFolder;
            SelectionButton.Label = _isSelecting ? "Done" : "Select";
            SelectAllButton.Visibility = _isSelecting ? Visibility.Visible : Visibility.Collapsed;
            ViewButton.Visibility = _isSelecting ? Visibility.Visible : Visibility.Collapsed;
            FileInfoButton.Visibility = _isSelecting ? Visibility.Visible : Visibility.Collapsed;
            SaveAsButton.Visibility = _isSelecting ? Visibility.Visible : Visibility.Collapsed;
            ShareButton.Visibility = _isSelecting ? Visibility.Visible : Visibility.Collapsed;
            CopyButton.Visibility = _isSelecting ? Visibility.Visible : Visibility.Collapsed;
            MoveButton.Visibility = _isSelecting ? Visibility.Visible : Visibility.Collapsed;
            DeleteButton.Visibility = _isSelecting ? Visibility.Visible : Visibility.Collapsed;
            SelectAllButton.IsEnabled = _isSelecting && _items.Count > 0;
            SelectAllButton.Label = _items.Count > 0 && selectedItems.Count == _items.Count ? "Clear selection" : "Select all";
            ViewButton.IsEnabled = _isSelecting && selectedItems.Count == 1;
            FileInfoButton.IsEnabled = _isSelecting && selectedItems.Count == 1;
            SaveAsButton.IsEnabled = _isSelecting && isSingleFile;
            ShareButton.IsEnabled = _isSelecting && isSingleFile;
            CopyButton.IsEnabled = _isSelecting && selectedItems.Count > 0;
            MoveButton.IsEnabled = _isSelecting && selectedItems.Count > 0;
            DeleteButton.IsEnabled = _isSelecting && selectedItems.Count > 0;
            PasteButton.IsEnabled = _services.Clipboard.CanPasteInto(_currentFolderId);
            UpButton.IsEnabled = _history.Count > 0;
        }

        private void UpdateBreadcrumb()
        {
            var segments = _history.Reverse()
                .Select(location => location.Name)
                .Concat(new[] { _currentFolderName });
            BreadcrumbText.Text = string.Join(" > ", segments);
        }

        private void ApplyDriveSort(string sort)
        {
            _driveSort = sort == "NameDescending" || sort == "ModifiedNewest" || sort == "SizeLargest"
                ? sort
                : "NameAscending";
            ApplicationData.Current.LocalSettings.Values[DriveSortSettingName] = _driveSort;
            SortButton.Label = GetDriveSortLabel(_driveSort);
        }

        private IEnumerable<DriveItem> SortDriveItems(IEnumerable<DriveItem> items)
        {
            var foldersFirst = items.OrderByDescending(item => item.IsFolder);
            if (_driveSort == "NameDescending")
            {
                return foldersFirst
                    .ThenByDescending(item => item.Name, StringComparer.OrdinalIgnoreCase);
            }
            if (_driveSort == "ModifiedNewest")
            {
                return foldersFirst
                    .ThenByDescending(GetLastModifiedDate)
                    .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase);
            }
            if (_driveSort == "SizeLargest")
            {
                return foldersFirst
                    .ThenByDescending(item => item.Size)
                    .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase);
            }
            return foldersFirst.ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase);
        }

        private static DateTimeOffset GetLastModifiedDate(DriveItem item)
        {
            DateTimeOffset date;
            return DateTimeOffset.TryParse(item.LastModified, out date) ? date : DateTimeOffset.MinValue;
        }

        private static string GetDriveSortLabel(string sort)
        {
            if (sort == "NameDescending")
            {
                return "Name: Z-A";
            }
            if (sort == "ModifiedNewest")
            {
                return "Modified";
            }
            if (sort == "SizeLargest")
            {
                return "Size: largest";
            }
            return "Name: A-Z";
        }

        private sealed class FolderLocation
        {
            public FolderLocation(string id, string name)
            {
                Id = id;
                Name = name;
            }

            public string Id { get; }
            public string Name { get; }
        }
    }
}
