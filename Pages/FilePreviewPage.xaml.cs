using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LiveDrive.Helpers;
using LiveDrive.Models;
using LiveDrive.Services;
using Windows.Data.Pdf;
using Windows.Graphics.Display;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;

namespace LiveDrive.Pages
{
    // Shows a OneDrive file with an in-app preview where possible and the actions that apply to it.
    public sealed partial class FilePreviewPage : Page
    {
        private const long MaximumPdfPreviewBytes = 60L * 1024 * 1024;
        private const long MaximumTextPreviewBytes = 5L * 1024 * 1024;
        private const int MaximumTextPreviewCharacters = 256 * 1024;
        private const int MaximumTextBytesRead = 512 * 1024;
        private readonly AppServices _services;
        private DriveItem _item;
        private PdfDocument _pdf;
        private int _pdfPageIndex;
        private double _pdfRenderedWidth;
        private int _version;

        public FilePreviewPage()
        {
            InitializeComponent();
            _services = ((App)Application.Current).Services;
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            SystemNavigationManager.GetForCurrentView().BackRequested += OnBackRequested;
            _item = e.Parameter as DriveItem;
            if (_item == null || _item.IsFolder)
            {
                GoBack();
                return;
            }

            var version = ++_version;
            ShowHeader(_item);
            await LoadPreviewAsync(version);
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            SystemNavigationManager.GetForCurrentView().BackRequested -= OnBackRequested;
            _version++;
            Transfer.Cancel();
            MediaPlayer.Stop();
            MediaPlayer.Source = null;
            _pdf = null;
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

        private void ShowHeader(DriveItem item)
        {
            NameText.Text = item.Name ?? string.Empty;
            KindIcon.Glyph = FileTypes.GetGlyph(item);
            var modified = FileInfoDialog.FormatDate(item.LastModified);
            DetailText.Text = FileTypes.GetKindLabel(item) + " · " + item.Detail +
                (string.IsNullOrEmpty(modified) ? string.Empty : " · " + modified);
            LocationText.Text = string.IsNullOrEmpty(item.OneDriveLocation)
                ? string.Empty
                : FileInfoDialog.FormatLocation(item.OneDriveLocation);
            SetThumbnail(HeaderThumbnail, item.ThumbnailUrl);
        }

        private async Task LoadPreviewAsync(int version)
        {
            var item = _item;
            var kind = FileTypes.GetKind(item);
            if (string.IsNullOrEmpty(item.ThumbnailUrl))
            {
                var unused = LoadHeaderThumbnailAsync(item, version);
            }

            switch (kind)
            {
                case FileKind.Video:
                case FileKind.Audio:
                    await LoadMediaAsync(item, version);
                    break;
                case FileKind.Pdf when item.Size <= MaximumPdfPreviewBytes:
                    await LoadPdfAsync(item, version);
                    break;
                case FileKind.Pdf:
                    await ShowMessageAsync(item, version, "This PDF is too large to preview",
                        "Open it in an app or the browser to read it.");
                    break;
                case FileKind.Text when item.Size <= MaximumTextPreviewBytes:
                    await LoadTextAsync(item, version);
                    break;
                case FileKind.Text:
                    await ShowMessageAsync(item, version, "This text file is too large to preview",
                        "Open it in an app or save it to your phone.");
                    break;
                case FileKind.Document:
                case FileKind.Spreadsheet:
                case FileKind.Presentation:
                    await ShowMessageAsync(item, version, FileTypes.GetKindLabel(item),
                        "Open it in an Office app, or view and edit it in the browser with Office for the web.");
                    break;
                case FileKind.Image:
                    await ShowMessageAsync(item, version, "This picture type can't be shown here",
                        "Open it in an app or the browser to see the full picture.");
                    break;
                default:
                    await ShowMessageAsync(item, version, "No preview for this file type",
                        "Open it in an app, view it in the browser, or save it to your phone.");
                    break;
            }
        }

        private async Task LoadHeaderThumbnailAsync(DriveItem item, int version)
        {
            try
            {
                var url = await _services.Graph.GetThumbnailUrlAsync(item.Id, "small", CancellationToken.None);
                if (version == _version)
                {
                    SetThumbnail(HeaderThumbnail, url);
                }
            }
            catch (Exception)
            {
                // The file-type icon stays visible when OneDrive has no thumbnail.
            }
        }

        private async Task LoadMediaAsync(DriveItem item, int version)
        {
            ShowLoading("Starting playback…");
            try
            {
                // Stream from OneDrive's short-lived download address instead of downloading the whole file first.
                var current = await _services.Graph.GetItemAsync(item.Id);
                if (version != _version)
                {
                    return;
                }

                Uri uri;
                if (current == null || !Uri.TryCreate(current.DownloadUrl, UriKind.Absolute, out uri))
                {
                    await ShowMessageAsync(item, version, "This file can't be played here",
                        "OneDrive did not return a playable address. Open it in an app instead.");
                    return;
                }

                HideAllPanels();
                MediaPlayer.Visibility = Visibility.Visible;
                MediaPlayer.Source = uri;
            }
            catch (Exception exception)
            {
                await ShowMessageAsync(item, version, "This file can't be played here", exception.Message);
            }
        }

        private async void MediaPlayer_MediaFailed(object sender, ExceptionRoutedEventArgs e)
        {
            var version = _version;
            MediaPlayer.Source = null;
            await ShowMessageAsync(_item, version, "This file can't be played here",
                "This phone can't play this format in LiveDrive. Open it in another app or save it to your phone.");
        }

        private async Task LoadPdfAsync(DriveItem item, int version)
        {
            var file = await DownloadForPreviewAsync(item, version);
            if (file == null || version != _version)
            {
                return;
            }

            try
            {
                ShowLoading("Opening PDF…");
                var document = await PdfDocument.LoadFromFileAsync(file);
                if (version != _version)
                {
                    return;
                }
                if (document.PageCount == 0)
                {
                    await ShowMessageAsync(item, version, "This PDF has no pages", "Open it in an app to check it.");
                    return;
                }

                _pdf = document;
                _pdfPageIndex = 0;
                HideAllPanels();
                PdfPanel.Visibility = Visibility.Visible;
                await RenderPdfPageAsync(version);
            }
            catch (Exception exception)
            {
                var message = exception.HResult == unchecked((int)0x8007052B)
                    ? "This PDF is password protected. Open it in an app to enter the password."
                    : "LiveDrive couldn't read this PDF. Open it in an app instead.";
                await ShowMessageAsync(item, version, "No preview for this PDF", message);
            }
        }

        private async Task RenderPdfPageAsync(int version)
        {
            var document = _pdf;
            if (document == null)
            {
                return;
            }

            var index = _pdfPageIndex;
            PdfPageText.Text = "Page " + (index + 1) + " of " + document.PageCount;
            PdfPreviousButton.IsEnabled = index > 0;
            PdfNextButton.IsEnabled = index < document.PageCount - 1;
            var width = PdfScroller.ActualWidth > 0 ? PdfScroller.ActualWidth : Window.Current.Bounds.Width;
            _pdfRenderedWidth = width;
            try
            {
                var scale = DisplayInformation.GetForCurrentView().RawPixelsPerViewPixel;
                // Render above screen resolution so pinch-zoomed text stays sharp.
                var pixels = Math.Min(2400, Math.Max(320, width * scale * 1.5));
                using (var page = document.GetPage((uint)index))
                using (var stream = new InMemoryRandomAccessStream())
                {
                    await page.RenderToStreamAsync(stream, new PdfPageRenderOptions { DestinationWidth = (uint)pixels });
                    var bitmap = new BitmapImage();
                    await bitmap.SetSourceAsync(stream);
                    if (version == _version && index == _pdfPageIndex)
                    {
                        PdfPageImage.Width = width;
                        PdfPageImage.Source = bitmap;
                        PdfScroller.ChangeView(0, 0, 1, true);
                    }
                }
            }
            catch (Exception exception)
            {
                if (version == _version)
                {
                    await PageFeedback.ShowErrorAsync(exception);
                }
            }
        }

        private async void PdfPreviousButton_Click(object sender, RoutedEventArgs e)
        {
            if (_pdf != null && _pdfPageIndex > 0)
            {
                _pdfPageIndex--;
                await RenderPdfPageAsync(_version);
            }
        }

        private async void PdfNextButton_Click(object sender, RoutedEventArgs e)
        {
            if (_pdf != null && _pdfPageIndex < _pdf.PageCount - 1)
            {
                _pdfPageIndex++;
                await RenderPdfPageAsync(_version);
            }
        }

        private async void PdfScroller_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            // Re-render after rotation so the page fills the new width.
            if (_pdf != null && Math.Abs(e.NewSize.Width - _pdfRenderedWidth) > 40)
            {
                await RenderPdfPageAsync(_version);
            }
        }

        private async Task LoadTextAsync(DriveItem item, int version)
        {
            var file = await DownloadForPreviewAsync(item, version);
            if (file == null || version != _version)
            {
                return;
            }

            try
            {
                byte[] bytes;
                long length;
                using (var stream = await file.OpenStreamForReadAsync())
                {
                    length = stream.Length;
                    bytes = new byte[(int)Math.Min(length, MaximumTextBytesRead)];
                    var offset = 0;
                    int read;
                    while (offset < bytes.Length && (read = await stream.ReadAsync(bytes, offset, bytes.Length - offset)) > 0)
                    {
                        offset += read;
                    }
                }
                if (version != _version)
                {
                    return;
                }

                var text = DecodeText(bytes);
                if (text == null)
                {
                    await ShowMessageAsync(item, version, "No preview for this file",
                        "This file doesn't contain readable text. Open it in an app instead.");
                    return;
                }

                var truncated = length > bytes.Length || text.Length > MaximumTextPreviewCharacters;
                if (text.Length > MaximumTextPreviewCharacters)
                {
                    text = text.Substring(0, MaximumTextPreviewCharacters);
                }
                HideAllPanels();
                TextContent.Text = text;
                TextTruncatedNotice.Text = "Showing the beginning of this file. Open it in an app to see all of it.";
                TextTruncatedNotice.Visibility = truncated ? Visibility.Visible : Visibility.Collapsed;
                TextPanel.Visibility = Visibility.Visible;
            }
            catch (Exception exception)
            {
                await ShowMessageAsync(item, version, "No preview for this file", exception.Message);
            }
        }

        // Returns null when the text looks like binary data.
        private static string DecodeText(byte[] bytes)
        {
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                return Encoding.Unicode.GetString(bytes, 2, (bytes.Length - 2) & ~1);
            }
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                return Encoding.BigEndianUnicode.GetString(bytes, 2, (bytes.Length - 2) & ~1);
            }

            var start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            var sample = Math.Min(bytes.Length, 8192);
            var nulls = 0;
            for (var index = start; index < sample; index++)
            {
                if (bytes[index] == 0)
                {
                    nulls++;
                }
            }
            if (nulls > 0 && nulls * 100 > Math.Max(1, sample - start))
            {
                return null;
            }

            return new UTF8Encoding(false, false).GetString(bytes, start, bytes.Length - start).Replace("\0", string.Empty);
        }

        private async Task<StorageFile> DownloadForPreviewAsync(DriveItem item, int version)
        {
            SetCommandsEnabled(false);
            ShowLoading("Downloading preview…");
            try
            {
                return await Transfer.RunAsync("Downloading " + item.Name + "…",
                    (progress, token) => _services.OpenedFiles.GetFileAsync(item, _services.Graph, progress, token));
            }
            catch (OperationCanceledException)
            {
                await ShowMessageAsync(item, version, "Preview cancelled", "Use Open to view it in another app, or go back and tap the file to try again.");
                return null;
            }
            catch (Exception exception)
            {
                await ShowMessageAsync(item, version, "The preview couldn't be downloaded", exception.Message);
                return null;
            }
            finally
            {
                SetCommandsEnabled(true);
            }
        }

        private async Task ShowMessageAsync(DriveItem item, int version, string title, string message)
        {
            if (version != _version || item == null)
            {
                return;
            }

            HideAllPanels();
            MessageTitle.Text = title;
            MessageText.Text = message ?? string.Empty;
            LargeThumbnail.Visibility = Visibility.Collapsed;
            MessagePanel.Visibility = Visibility.Visible;
            try
            {
                var url = await _services.Graph.GetThumbnailUrlAsync(item.Id, "large", CancellationToken.None);
                if (version == _version && MessagePanel.Visibility == Visibility.Visible && SetThumbnail(LargeThumbnail, url))
                {
                    LargeThumbnail.Visibility = Visibility.Visible;
                }
            }
            catch (Exception)
            {
                // Many file types have no thumbnail; the message still explains the options.
            }
        }

        private void ShowLoading(string message)
        {
            HideAllPanels();
            LoadingText.Text = message;
            LoadingPanel.Visibility = Visibility.Visible;
        }

        private void HideAllPanels()
        {
            LoadingPanel.Visibility = Visibility.Collapsed;
            MediaPlayer.Visibility = Visibility.Collapsed;
            PdfPanel.Visibility = Visibility.Collapsed;
            TextPanel.Visibility = Visibility.Collapsed;
            MessagePanel.Visibility = Visibility.Collapsed;
        }

        private void SetCommandsEnabled(bool isEnabled)
        {
            OpenButton.IsEnabled = isEnabled;
            OpenWithButton.IsEnabled = isEnabled;
            SaveButton.IsEnabled = isEnabled;
            MessageOpenButton.IsEnabled = isEnabled;
        }

        private static bool SetThumbnail(Image image, string url)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri))
            {
                return false;
            }
            image.Source = new BitmapImage(uri);
            return true;
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            GoBack();
        }

        private async void OpenButton_Click(object sender, RoutedEventArgs e)
        {
            await RunCommandAsync(() => FileActions.OpenAsync(_services, _item, Transfer, false));
        }

        private async void OpenWithButton_Click(object sender, RoutedEventArgs e)
        {
            await RunCommandAsync(() => FileActions.OpenAsync(_services, _item, Transfer, true));
        }

        private async void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            await RunCommandAsync(() => FileActions.SaveToPhoneAsync(_services, _item, Transfer));
        }

        private async void OpenInBrowserButton_Click(object sender, RoutedEventArgs e)
        {
            await FileActions.OpenInBrowserAsync(_services.Graph, _item);
        }

        private async void ShareButton_Click(object sender, RoutedEventArgs e)
        {
            await FileActions.CopyShareLinkAsync(_services.Graph, _item);
        }

        private async void FileInfoButton_Click(object sender, RoutedEventArgs e)
        {
            if (_item != null)
            {
                await FileInfoDialog.ShowAsync(_item);
            }
        }

        private async Task RunCommandAsync(Func<Task> command)
        {
            if (Transfer.IsBusy)
            {
                return;
            }

            MediaPlayer.Pause();
            SetCommandsEnabled(false);
            try
            {
                await command();
            }
            finally
            {
                SetCommandsEnabled(true);
            }
        }
    }
}
