using System;
using System.Threading;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace LiveDrive.Helpers
{
    // A progress banner with a Cancel button for downloads, saves and uploads.
    public sealed class TransferProgressPanel : UserControl
    {
        private readonly TextBlock _message;
        private readonly TextBlock _percent;
        private readonly ProgressBar _progress;
        private readonly Button _cancel;
        private CancellationTokenSource _cancellation;

        public TransferProgressPanel()
        {
            _message = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            _percent = new TextBlock { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            _progress = new ProgressBar { Minimum = 0, Maximum = 1, Margin = new Thickness(0, 8, 0, 0) };
            _cancel = new Button { Content = "Cancel", Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            _cancel.Click += (sender, args) => _cancellation?.Cancel();

            var header = new Grid();
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.Children.Add(_message);
            Grid.SetColumn(_percent, 1);
            header.Children.Add(_percent);
            Grid.SetColumn(_cancel, 2);
            header.Children.Add(_cancel);

            var panel = new StackPanel { Padding = new Thickness(12) };
            panel.Children.Add(header);
            panel.Children.Add(_progress);
            var background = Application.Current.Resources["CalloutBackgroundBrush"] as Brush;
            if (background != null)
            {
                panel.Background = background;
            }

            Content = panel;
            Visibility = Visibility.Collapsed;
        }

        public bool IsBusy => _cancellation != null;

        public void Cancel()
        {
            _cancellation?.Cancel();
        }

        // Runs one transfer at a time. Throws OperationCanceledException when the user taps Cancel.
        public async Task<T> RunAsync<T>(string message, Func<IProgress<double>, CancellationToken, Task<T>> work)
        {
            if (_cancellation != null)
            {
                throw new InvalidOperationException("Another transfer is still in progress.");
            }

            using (var cancellation = new CancellationTokenSource())
            {
                _cancellation = cancellation;
                _message.Text = message;
                _percent.Text = string.Empty;
                _progress.IsIndeterminate = true;
                _progress.Value = 0;
                _cancel.IsEnabled = true;
                Visibility = Visibility.Visible;
                var progress = new Progress<double>(value =>
                {
                    _progress.IsIndeterminate = false;
                    _progress.Value = Math.Max(0, Math.Min(1, value));
                    _percent.Text = ((int)Math.Round(_progress.Value * 100)) + "%";
                });
                try
                {
                    return await work(progress, cancellation.Token);
                }
                catch (OperationCanceledException exception) when (!cancellation.IsCancellationRequested)
                {
                    throw new TimeoutException("The connection to OneDrive timed out. Try again.", exception);
                }
                finally
                {
                    _cancellation = null;
                    Visibility = Visibility.Collapsed;
                }
            }
        }

        public async Task RunAsync(string message, Func<IProgress<double>, CancellationToken, Task> work)
        {
            await RunAsync<bool>(message, async (progress, token) =>
            {
                await work(progress, token);
                return true;
            });
        }
    }
}
