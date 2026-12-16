using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace YouTubeDownloader;

public partial class MainWindow : Window
{
    private readonly DownloaderViewModel _vm = new();
    private bool _suppressTextChanged;
    private bool _allowingClose;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;
        _vm.PropertyChanged += ViewModel_PropertyChanged;
        _vm.RequestShutdown += () =>
        {
            _allowingClose = true;
            Close();
        };
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
#if VERIFY
        bool isTesting = Environment.GetEnvironmentVariable("DOWNLOADER_TEST_DIRECTORY") is not null;
#else
        bool isTesting = false;
#endif
        if (!isTesting && _vm.SavedWindowBounds is { } bounds &&
            bounds.Width >= MinWidth && bounds.Height >= MinHeight)
        {
            var virtualRight = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth;
            var virtualBottom = SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight;
            if (bounds.Left >= SystemParameters.VirtualScreenLeft - 50 &&
                bounds.Top >= SystemParameters.VirtualScreenTop - 50 &&
                bounds.Left + bounds.Width <= virtualRight + 50 &&
                bounds.Top + bounds.Height <= virtualBottom + 50)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = bounds.Left;
                Top = bounds.Top;
                Width = bounds.Width;
                Height = bounds.Height;
            }
        }

#if VERIFY
        _vm.Initialize(BeginVerification);
#else
        _vm.Initialize();
#endif
        SyncAllDynamicElements();
        LinkTextBox.Focus();
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_allowingClose) return;
        if (!_vm.TryBeginClose())
        {
            e.Cancel = true;
            return;
        }
        _vm.SaveWindowBounds(Left, Top, Width, Height);
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        _vm.CleanupOnClosed();
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(DownloaderViewModel.Input):
                if (LinkTextBox.Text != _vm.Input)
                {
                    _suppressTextChanged = true;
                    LinkTextBox.Text = _vm.Input;
                    LinkTextBox.CaretIndex = LinkTextBox.Text.Length;
                    _suppressTextChanged = false;
                }
                LinkPlaceholder.Visibility = string.IsNullOrEmpty(_vm.Input) ? Visibility.Visible : Visibility.Collapsed;
                break;

            case nameof(DownloaderViewModel.LinkError):
                LinkErrorPanel.Visibility = string.IsNullOrEmpty(_vm.LinkError) ? Visibility.Collapsed : Visibility.Visible;
                break;

            case nameof(DownloaderViewModel.RecoveryError):
                RecoveryErrorPanel.Visibility = string.IsNullOrEmpty(_vm.RecoveryError) ? Visibility.Collapsed : Visibility.Visible;
                break;

            case nameof(DownloaderViewModel.HasVideo):
            case nameof(DownloaderViewModel.IsLookingUp):
                SyncPlaceholder();
                break;

            case nameof(DownloaderViewModel.Status):
                SyncStatusSubscription();
                SyncTransferVisuals();
                break;
        }
    }

    private TransferDisplay? _observedStatus;

    private void SyncStatusSubscription()
    {
        if (_observedStatus is not null)
        {
            _observedStatus.PropertyChanged -= Status_PropertyChanged;
        }
        _observedStatus = _vm.Status;
        if (_observedStatus is not null)
        {
            _observedStatus.PropertyChanged += Status_PropertyChanged;
        }
    }

    private void Status_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        SyncTransferVisuals();
    }

    private void SyncAllDynamicElements()
    {
        LinkPlaceholder.Visibility = string.IsNullOrEmpty(_vm.Input) ? Visibility.Visible : Visibility.Collapsed;
        LinkErrorPanel.Visibility = string.IsNullOrEmpty(_vm.LinkError) ? Visibility.Collapsed : Visibility.Visible;
        RecoveryErrorPanel.Visibility = string.IsNullOrEmpty(_vm.RecoveryError) ? Visibility.Collapsed : Visibility.Visible;
        SyncPlaceholder();
        SyncStatusSubscription();
        SyncTransferVisuals();
    }

    private void SyncPlaceholder()
    {
        PlaceholderPanel.Visibility = _vm.HasVideo ? Visibility.Collapsed : Visibility.Visible;
        LookingUpRow.Visibility = _vm.IsLookingUp ? Visibility.Visible : Visibility.Collapsed;
        IdlePromptRow.Visibility = _vm.IsLookingUp ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SyncTransferVisuals()
    {
        var status = _vm.Status;
        if (status is null)
        {
            IndeterminateBar.Visibility = Visibility.Collapsed;
            SecondaryDetailText.Visibility = Visibility.Collapsed;
            return;
        }

        IndeterminateBar.Visibility = status.ShowProgressBar && !status.IsDeterminate
            ? Visibility.Visible
            : Visibility.Collapsed;

        UpdateProgressWidth();
        UpdateSpeedTrend();

        SecondaryDetailText.Visibility = !status.IsDownloading && !string.IsNullOrEmpty(status.SecondaryText)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void ProgressTrack_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateProgressWidth();
    }

    private void UpdateProgressWidth()
    {
        if (_vm.Status is { IsDeterminate: true, Fraction: double fraction })
        {
            var width = ProgressTrack.ActualWidth;
            if (width > 0)
            {
                ProgressFill.Width = Math.Max(0, Math.Min(width, width * fraction));
            }
        }
        else
        {
            ProgressFill.Width = 0;
        }
    }

    private void UpdateSpeedTrend()
    {
        if (_vm.Status is not { HasSpeedTrend: true, Samples: var samples } || samples.Count <= 1)
        {
            SpeedTrendLine.Points.Clear();
            return;
        }

        double peak = samples.Max();
        if (peak <= 0)
        {
            SpeedTrendLine.Points.Clear();
            return;
        }

        double width = SpeedTrendLine.Width;
        double height = SpeedTrendLine.Height;
        double interval = width / (samples.Count - 1);
        var points = new PointCollection(samples.Count);
        for (int i = 0; i < samples.Count; i++)
        {
            double x = i * interval;
            double y = height - 1.0 - (samples[i] / peak) * (height - 2.0);
            points.Add(new Point(x, y));
        }
        SpeedTrendLine.Points = points;
    }

    private void LinkTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressTextChanged) return;
        LinkPlaceholder.Visibility = string.IsNullOrEmpty(LinkTextBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        _vm.SetInput(LinkTextBox.Text);
    }

    private void LinkTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _vm.Video is null && !_vm.IsLookingUp)
        {
            _vm.SubmitLink();
            e.Handled = true;
        }
    }

    private void Paste_Click(object sender, RoutedEventArgs e)
    {
        string? text = null;
        try
        {
            if (Clipboard.ContainsText())
            {
                text = Clipboard.GetText();
            }
        }
        catch { }
        _vm.Paste(text);
    }

    private void ChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.EditingLocked) return;
        var dialog = new OpenFolderDialog
        {
            Title = "Choose download folder",
            InitialDirectory = Directory.Exists(_vm.Destination) ? _vm.Destination : null,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            _vm.SetDestination(dialog.FolderName);
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => _vm.Cancel();
    private void Discard_Click(object sender, RoutedEventArgs e) => _vm.Discard();
    private void Restart_Click(object sender, RoutedEventArgs e) => _vm.Restart();
    private void Resume_Click(object sender, RoutedEventArgs e) => _vm.Resume();
    private void Reveal_Click(object sender, RoutedEventArgs e) => _vm.RevealFile();
    private void Download_Click(object sender, RoutedEventArgs e) => _vm.Download();

    private void Window_DragEnter(object sender, DragEventArgs e)
    {
        UpdateDropState(e);
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        UpdateDropState(e);
    }

    private void Window_DragLeave(object sender, DragEventArgs e)
    {
        _vm.DropTargeted = false;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        _vm.DropTargeted = false;
        if (_vm.EditingLocked) return;
        var text = DroppedVideoLink.Extract(e.Data);
        _vm.HandleDrop(text);
        e.Handled = true;
    }

    private void UpdateDropState(DragEventArgs e)
    {
        bool accept = !_vm.EditingLocked && DroppedVideoLink.CanAccept(e.Data);
        _vm.DropTargeted = accept;
        e.Effects = accept ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

#if VERIFY
    private void BeginVerification()
    {
        var folder = Environment.GetEnvironmentVariable("DOWNLOADER_TEST_DIRECTORY");
        var url = Environment.GetEnvironmentVariable("DOWNLOADER_TEST_URL");
        if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(url)) return;

        Directory.CreateDirectory(folder);
        _vm.ForceDestinationForVerification(folder);
        var scenario = Environment.GetEnvironmentVariable("DOWNLOADER_TEST_SCENARIO") ?? "complete";
        var limit = DateTime.UtcNow.AddSeconds(120);

        void Fail(string message)
        {
            Console.WriteLine(message);
            Environment.Exit(1);
        }

        void Check(string stage, Func<bool> advance)
        {
            if (advance()) return;
            if (DateTime.UtcNow >= limit || _vm.LinkError is not null || _vm.Status?.Phase == TransferPhase.Failed)
            {
                Fail($"FAILED {stage}: {_vm.LinkError ?? _vm.Status?.Detail ?? "timed out"}");
                return;
            }
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                Check(stage, advance);
            };
            timer.Start();
        }

        void After(double seconds, Action action)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                action();
            };
            timer.Start();
        }

        void Snapshot(string name)
        {
            try
            {
                UpdateLayout();
                var dpi = VisualTreeHelper.GetDpi(this);
                int w = (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX);
                int h = (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY);
                if (w <= 0 || h <= 0) return;

                var bg = TryFindResource("SolidBackgroundFillColorBaseBrush") as Brush
                    ?? TryFindResource("ApplicationBackgroundBrush") as Brush
                    ?? Background
                    ?? new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x20));

                var dv = new DrawingVisual();
                using (var ctx = dv.RenderOpen())
                {
                    ctx.DrawRectangle(bg, null, new Rect(0, 0, ActualWidth, ActualHeight));
                }

                var rtb = new RenderTargetBitmap(w, h, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                rtb.Render(dv);
                if (Content is Visual contentVisual)
                {
                    rtb.Render(contentVisual);
                }
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(rtb));
                using var fs = File.Create(Path.Combine(folder, name + ".png"));
                encoder.Save(fs);
            }
            catch { }
        }

        if (scenario is "restore" or "reject-resume" or "start-over" or "discard")
        {
            var record = _vm.Interrupted;
            if (record is null || (!record.RestartRequired && !((_vm.Status?.Bytes ?? 0) > 0)))
            {
                Fail("FAILED: no interrupted download was recovered");
                return;
            }
            Console.WriteLine($"RECOVERED {(long)(_vm.Status?.Bytes ?? 0)} bytes for {record.QualityKey}p");
            After(0.5, () =>
            {
                Snapshot("interrupted");
                if (scenario == "discard")
                {
                    _vm.Discard();
                    if (_vm.Interrupted is not null || _vm.Status?.Phase != TransferPhase.Cancelled || Directory.Exists(record.Stage))
                    {
                        Fail("FAILED: discard left a pending download");
                        return;
                    }
                    Console.WriteLine("VERIFIED discard");
                    _allowingClose = true;
                    Close();
                    return;
                }
                if (scenario == "start-over")
                {
                    if (!record.RestartRequired)
                    {
                        Fail("FAILED: restart was not offered");
                        return;
                    }
                    _vm.Restart();
                }
                else
                {
                    _vm.Resume();
                }

                Check("recovering interrupted transfer", () =>
                {
                    if (scenario == "reject-resume")
                    {
                        if (_vm.IsTransferring || _vm.Interrupted?.RestartRequired != true) return false;
                    }
                    else
                    {
                        if (_vm.IsTransferring || _vm.Status?.Phase != TransferPhase.Complete ||
                            _vm.SavedFileForVerification is null || Directory.Exists(record.Stage))
                        {
                            return false;
                        }
                    }
                    Console.WriteLine($"VERIFIED {scenario}");
                    _allowingClose = true;
                    Close();
                    return true;
                });
            });
            return;
        }

        _vm.SetInput("https://example.com/video", immediately: true);
        if (_vm.LinkError is null)
        {
            Fail("FAILED: accepted an invalid URL");
            return;
        }

        if (scenario is "drop-url" or "drop-text")
        {
            var data = scenario == "drop-url"
                ? new DataObject(DataFormats.UnicodeText, url)
                : new DataObject(DataFormats.UnicodeText, "  " + url + "  ");
            if (!DroppedVideoLink.CanAccept(data))
            {
                Fail("FAILED: link provider was rejected");
                return;
            }
            _vm.HandleDrop(DroppedVideoLink.Extract(data));
        }
        else
        {
            _vm.SetInput(url, immediately: true);
        }

        Check("loading link", () =>
        {
            var video = _vm.Video;
            var lowest = video?.Options.LastOrDefault();
            if (video is null || lowest is null || video.Options.Count <= 1) return false;

            if (scenario is "drop-url" or "drop-text")
            {
                if (_vm.Input != DownloaderViewModel.Normalize(url) || _vm.IsTransferring)
                {
                    Fail("FAILED: dropped link did not open in the quality picker");
                    return true;
                }
                Console.WriteLine($"VERIFIED {scenario} loaded {video.Options.Count} qualities");
                if (scenario == "drop-text")
                {
                    _allowingClose = true;
                    Close();
                    return true;
                }
            }

            var estimates = video.Options
                .Where(o => o.Size is not null)
                .Select(o => $"{o.Height}p={o.Size!.Bytes}");
            Console.WriteLine("BEFORE DOWNLOAD " + string.Join(", ", estimates));

            After(0.8, () =>
            {
                Snapshot("ready");
                _vm.QualityKey = scenario == "cancel" ? video.DefaultKey : lowest.Key;
                _vm.Download();

                if (scenario == "network-drop")
                {
                    Check("retaining the partial download after a connection failure", () =>
                    {
                        if (_vm.Interrupted is null || _vm.IsTransferring || !((_vm.Status?.Bytes ?? 0) > 0)) return false;
                        Console.WriteLine($"VERIFIED network drop with {(long)(_vm.Status?.Bytes ?? 0)} bytes saved");
                        _allowingClose = true;
                        Close();
                        return true;
                    });
                    return;
                }

                if (scenario == "quit")
                {
                    Check("receiving bytes before quitting", () =>
                    {
                        if (!_vm.IsTransferring || _vm.Status?.Bytes is not double bytes || bytes < 131_072) return false;
                        Console.WriteLine($"QUITTING with {(long)bytes} bytes downloaded");
                        Close();
                        return true;
                    });
                    return;
                }

                Check("receiving live progress", () =>
                {
                    if (!_vm.VerificationProgress || !_vm.IsTransferring || _vm.Status?.Phase != TransferPhase.Downloading)
                        return false;

                    Console.WriteLine($"LIVE bytes={_vm.Status?.Bytes ?? 0} fraction={_vm.Status?.Fraction ?? 0} speed={_vm.Status?.Speed ?? 0}");
                    After(0.35, () =>
                    {
                        Snapshot("downloading");
                        if (scenario == "cancel") _vm.Cancel();
                        Check("finishing transfer", () =>
                        {
                            var expected = scenario == "cancel" ? TransferPhase.Cancelled : TransferPhase.Complete;
                            if (_vm.Status?.Phase != expected || _vm.IsTransferring) return false;

                            var leftover = Directory.GetDirectories(folder, ".youtube-download-*");
                            if (leftover.Length > 0 ||
                                (scenario != "cancel" && (_vm.SavedFileForVerification is null || !File.Exists(_vm.SavedFileForVerification))))
                            {
                                Fail("FAILED: missing movie or leftover partial file");
                                return true;
                            }

                            if (scenario == "cancel")
                            {
                                if (_vm.VerificationNotification is not null)
                                {
                                    Fail("FAILED: cancel created a completion notification");
                                    return true;
                                }
                            }
                            else
                            {
                                var savedFile = _vm.SavedFileForVerification!;
                                var notification = _vm.VerificationNotification;
                                if (notification is null ||
                                    !string.Equals(Path.GetFullPath(notification.FilePath), Path.GetFullPath(savedFile), StringComparison.OrdinalIgnoreCase) ||
                                    notification.Body != Path.GetFileName(savedFile))
                                {
                                    Fail("FAILED: completion notification did not target the saved file");
                                    return true;
                                }
                                Console.WriteLine("VERIFIED notification targets " + Path.GetFileName(savedFile));
                            }

                            Console.WriteLine($"VERIFIED {scenario} {_vm.QualityKey}p, saved bytes={_vm.Status?.Bytes ?? 0}");
                            _allowingClose = true;
                            Close();
                            return true;
                        });
                    });
                    return true;
                });
            });
            return true;
        });
    }
#endif
}
