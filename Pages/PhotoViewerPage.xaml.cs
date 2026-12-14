using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LiveDrive.Helpers;
using LiveDrive.Models;
using LiveDrive.Services;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;

namespace LiveDrive.Pages
{
    public sealed partial class PhotoViewerPage : Page
    {
        private readonly AppServices _services;
        private IReadOnlyList<DriveItem> _items = new List<DriveItem>();
        private int _loadVersion;
        private CancellationTokenSource _loadCancellation;
        private bool _isInitializing;
        private DriveItem _loadingItem;

        public PhotoViewerPage()
        {
            InitializeComponent();
            _services = ((App)Application.Current).Services;
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            var request = e.Parameter as PhotoViewerRequest;
            if (request == null || request.Items == null || request.Items.Count == 0)
            {
                GoBack();
                return;
            }

            SystemNavigationManager.GetForCurrentView().BackRequested += OnBackRequested;
            _items = request.Items;
            // Attaching the list and choosing the starting photo both raise SelectionChanged; load once afterwards.
            _isInitializing = true;
            PhotoFlipView.ItemsSource = _items;
            PhotoFlipView.SelectedIndex = Math.Max(0, Math.Min(request.SelectedIndex, _items.Count - 1));
            _isInitializing = false;
            await LoadSelectedPhotoAsync();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            SystemNavigationManager.GetForCurrentView().BackRequested -= OnBackRequested;
            _loadVersion++;
            _loadCancellation?.Cancel();
            Transfer.Cancel();
        }

        private void OnBackRequested(object sender, BackRequestedEventArgs e)
        {
            if (!e.Handled && Frame.CanGoBack)
            {
                e.Handled = true;
                GoBack();
            }
        }

        private void GoBack()
        {
            if (Frame.CanGoBack)
            {
                Frame.GoBack();
            }
        }

        private async void PhotoFlipView_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing || ReferenceEquals(PhotoFlipView.SelectedItem, _loadingItem))
            {
                return;
            }
            await LoadSelectedPhotoAsync();
        }

        private async Task LoadSelectedPhotoAsync()
        {
            var item = PhotoFlipView.SelectedItem as DriveItem;
            if (item == null)
            {
                return;
            }

            _loadingItem = item;
            var loadVersion = ++_loadVersion;
            _loadCancellation?.Cancel();
            var cancellation = new CancellationTokenSource();
            _loadCancellation = cancellation;
            LoadingPanel.Visibility = Visibility.Visible;
            PhotoImage.Source = null;
            PhotoNameText.Text = item.Name;
            UpdateNavigationState();
            try
            {
                // Photos are kept as offline copies, so swiping back to one opens instantly.
                var file = await _services.OpenedFiles.GetFileAsync(item, _services.Graph, null, cancellation.Token);
                if (loadVersion != _loadVersion)
                {
                    return;
                }

                using (var stream = await file.OpenReadAsync())
                {
                    var image = new BitmapImage();
                    await image.SetSourceAsync(stream);
                    if (loadVersion == _loadVersion)
                    {
                        PhotoImage.Source = image;
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                if (loadVersion == _loadVersion)
                {
                    await PageFeedback.ShowErrorAsync(exception);
                }
            }
            finally
            {
                if (loadVersion == _loadVersion)
                {
                    LoadingPanel.Visibility = Visibility.Collapsed;
                }
            }
        }

        private void PreviousButton_Click(object sender, RoutedEventArgs e)
        {
            PhotoFlipView.SelectedIndex--;
        }

        private void NextButton_Click(object sender, RoutedEventArgs e)
        {
            PhotoFlipView.SelectedIndex++;
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            GoBack();
        }

        private async void SaveAsButton_Click(object sender, RoutedEventArgs e)
        {
            var item = PhotoFlipView.SelectedItem as DriveItem;
            if (item != null)
            {
                await FileActions.SaveToPhoneAsync(_services, item, Transfer);
            }
        }

        private async void OpenWithButton_Click(object sender, RoutedEventArgs e)
        {
            var item = PhotoFlipView.SelectedItem as DriveItem;
            if (item != null)
            {
                await FileActions.OpenAsync(_services, item, Transfer, true);
            }
        }

        private async void OpenInBrowserButton_Click(object sender, RoutedEventArgs e)
        {
            var item = PhotoFlipView.SelectedItem as DriveItem;
            if (item != null)
            {
                await FileActions.OpenInBrowserAsync(_services.Graph, item);
            }
        }

        private async void CopyLinkButton_Click(object sender, RoutedEventArgs e)
        {
            var item = PhotoFlipView.SelectedItem as DriveItem;
            if (item != null)
            {
                await FileActions.CopyShareLinkAsync(_services.Graph, item);
            }
        }

        private async void FileInfoButton_Click(object sender, RoutedEventArgs e)
        {
            var item = PhotoFlipView.SelectedItem as DriveItem;
            if (item != null)
            {
                await FileInfoDialog.ShowAsync(item);
            }
        }

        private void UpdateNavigationState()
        {
            PreviousButton.IsEnabled = PhotoFlipView.SelectedIndex > 0;
            NextButton.IsEnabled = PhotoFlipView.SelectedIndex >= 0 &&
                PhotoFlipView.SelectedIndex < _items.Count - 1;
        }
    }
}