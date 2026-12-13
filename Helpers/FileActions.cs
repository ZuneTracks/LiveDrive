using System;
using System.Threading.Tasks;
using LiveDrive.Models;
using LiveDrive.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace LiveDrive.Helpers
{
    // File commands shared by the Files list and the file preview page.
    public static class FileActions
    {
        private enum NoAppChoice
        {
            None,
            OpenInBrowser,
            SaveToPhone,
            ChooseApp
        }

        public static async Task OpenAsync(AppServices services, DriveItem item, TransferProgressPanel transfer, bool chooseApp)
        {
            if (item == null || item.IsFolder || transfer.IsBusy)
            {
                return;
            }

            try
            {
                // Check first so a file type with no installed app does not trigger the Store prompt.
                if (!chooseApp && !await MayHaveInstalledAppAsync(item))
                {
                    await HandleNoAppAsync(services, item, transfer);
                    return;
                }

                var file = await transfer.RunAsync("Downloading " + item.Name + "…",
                    (progress, token) => services.OpenedFiles.GetFileAsync(item, services.Graph, progress, token));
                var launched = await Launcher.LaunchFileAsync(file, new LauncherOptions { DisplayApplicationPicker = chooseApp });
                if (!launched && !chooseApp)
                {
                    await HandleNoAppAsync(services, item, transfer);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                await PageFeedback.ShowErrorAsync(exception);
            }
        }

        public static async Task SaveToPhoneAsync(AppServices services, DriveItem item, TransferProgressPanel transfer)
        {
            if (item == null || item.IsFolder || transfer.IsBusy)
            {
                return;
            }

            StorageFile destination = null;
            var downloading = false;
            try
            {
                var extension = FileTypes.GetExtension(item.Name);
                var picker = new FileSavePicker
                {
                    SuggestedFileName = item.Name,
                    SuggestedStartLocation = GetSuggestedLocation(item)
                };
                picker.FileTypeChoices.Add(FileTypes.GetKindLabel(item), new[] { extension.Length > 0 ? extension : ".dat" });
                destination = await picker.PickSaveFileAsync();
                if (destination == null)
                {
                    return;
                }

                var cached = await services.OpenedFiles.TryGetCachedFileAsync(item);
                if (cached != null)
                {
                    await cached.CopyAndReplaceAsync(destination);
                }
                else
                {
                    downloading = true;
                    await transfer.RunAsync("Saving " + item.Name + "…",
                        (progress, token) => services.Graph.DownloadToAsync(item, destination, progress, token));
                    downloading = false;
                }
                await PageFeedback.ShowInfoAsync("Saved to " + destination.Name + ".");
            }
            catch (OperationCanceledException)
            {
                if (downloading)
                {
                    await TryDeleteAsync(destination);
                }
            }
            catch (Exception exception)
            {
                if (downloading)
                {
                    await TryDeleteAsync(destination);
                }
                await PageFeedback.ShowErrorAsync(exception);
            }
        }

        public static async Task OpenInBrowserAsync(IGraphClient graph, DriveItem item)
        {
            if (item == null)
            {
                return;
            }

            try
            {
                var webUrl = item.WebUrl;
                if (string.IsNullOrEmpty(webUrl))
                {
                    webUrl = (await graph.GetItemAsync(item.Id))?.WebUrl;
                    item.WebUrl = webUrl;
                }

                Uri uri;
                if (!Uri.TryCreate(webUrl, UriKind.Absolute, out uri))
                {
                    await PageFeedback.ShowInfoAsync("OneDrive did not return a web address for this file.");
                    return;
                }
                if (!await Launcher.LaunchUriAsync(uri))
                {
                    await PageFeedback.ShowInfoAsync("The browser could not be opened.");
                }
            }
            catch (Exception exception)
            {
                await PageFeedback.ShowErrorAsync(exception);
            }
        }

        public static async Task CopyShareLinkAsync(IGraphClient graph, DriveItem item)
        {
            if (item == null)
            {
                return;
            }

            try
            {
                var link = await graph.CreateShareLinkAsync(item);
                if (string.IsNullOrEmpty(link))
                {
                    await PageFeedback.ShowInfoAsync("Microsoft Graph did not return a link.");
                    return;
                }
                var copied = false;
                try
                {
                    var package = new DataPackage();
                    package.SetText(link);
                    Clipboard.SetContent(package);
                    copied = true;
                }
                catch (Exception)
                {
                    // Clipboard access may be unavailable on an older phone shell.
                }
                await PageFeedback.ShowInfoAsync(copied ? "View link copied to the clipboard." : link);
            }
            catch (Exception exception)
            {
                await PageFeedback.ShowErrorAsync(exception);
            }
        }

        // Returns false only when Windows confirms that no installed app opens this file type.
        private static async Task<bool> MayHaveInstalledAppAsync(DriveItem item)
        {
            var extension = FileTypes.GetExtension(item.Name);
            if (extension.Length == 0)
            {
                return false;
            }

            try
            {
                var handlers = await Launcher.FindFileHandlersAsync(extension);
                return handlers == null || handlers.Count > 0;
            }
            catch (Exception)
            {
                return true;
            }
        }

        private static async Task HandleNoAppAsync(AppServices services, DriveItem item, TransferProgressPanel transfer)
        {
            switch (await ShowNoAppDialogAsync(item))
            {
                case NoAppChoice.OpenInBrowser:
                    await OpenInBrowserAsync(services.Graph, item);
                    break;
                case NoAppChoice.SaveToPhone:
                    await SaveToPhoneAsync(services, item, transfer);
                    break;
                case NoAppChoice.ChooseApp:
                    await OpenAsync(services, item, transfer, true);
                    break;
            }
        }

        private static async Task<NoAppChoice> ShowNoAppDialogAsync(DriveItem item)
        {
            var extension = FileTypes.GetExtension(item.Name);
            var choice = NoAppChoice.None;
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock
            {
                Text = extension.Length > 0
                    ? "No app on this phone is set up to open " + extension + " files. You can view it in the browser, save it to your phone, or pick an app."
                    : "This file has no file type, so Windows can't tell which app should open it. You can view it in the browser, save it to your phone, or pick an app.",
                TextWrapping = TextWrapping.Wrap
            });

            var dialog = new ContentDialog
            {
                Title = extension.Length > 0 ? "No app for " + extension + " files" : "No app for this file",
                Content = panel,
                PrimaryButtonText = "Open in browser",
                SecondaryButtonText = "Save to phone",
                CloseButtonText = "Cancel"
            };

            var chooseApp = new HyperlinkButton { Content = "Choose an app…", Margin = new Thickness(0, 12, 0, 0) };
            chooseApp.Click += (sender, args) =>
            {
                choice = NoAppChoice.ChooseApp;
                dialog.Hide();
            };
            panel.Children.Add(chooseApp);

            if (extension.Length > 0)
            {
                var store = new HyperlinkButton { Content = "Look for an app in the Store" };
                store.Click += async (sender, args) =>
                {
                    dialog.Hide();
                    await Launcher.LaunchUriAsync(new Uri("ms-windows-store://assoc/?FileExt=" + Uri.EscapeDataString(extension.Substring(1))));
                };
                panel.Children.Add(store);
            }

            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.Primary)
            {
                return NoAppChoice.OpenInBrowser;
            }
            if (result == ContentDialogResult.Secondary)
            {
                return NoAppChoice.SaveToPhone;
            }
            return choice;
        }

        private static PickerLocationId GetSuggestedLocation(DriveItem item)
        {
            switch (FileTypes.GetKind(item))
            {
                case FileKind.Image:
                    return PickerLocationId.PicturesLibrary;
                case FileKind.Video:
                    return PickerLocationId.VideosLibrary;
                case FileKind.Audio:
                    return PickerLocationId.MusicLibrary;
                default:
                    return PickerLocationId.DocumentsLibrary;
            }
        }

        private static async Task TryDeleteAsync(StorageFile file)
        {
            if (file == null)
            {
                return;
            }

            try
            {
                await file.DeleteAsync();
            }
            catch (Exception)
            {
                // A partially written file may be locked; the user can remove it from the folder.
            }
        }
    }
}
