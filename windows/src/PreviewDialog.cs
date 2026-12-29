using System;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace AudioForge
{
    public sealed class PreviewDialog : Window
    {
        private readonly SamplePreviewReport _report;
        private readonly MediaPlayer _player = new MediaPlayer();
        private readonly DispatcherTimer _timer = new DispatcherTimer();
        private bool _playingCompressed;
        private bool _isPlaying;
        private bool _suppressSeek;

        private Button _btnPlayA;
        private Button _btnPlayB;
        private Button _btnStop;
        private Slider _seekSlider;
        private TextBlock _txtTime;
        private TextBlock _txtActiveTrack;
        private Canvas _waveBefore;
        private Canvas _waveAfter;
        private Line _playheadBefore;
        private Line _playheadAfter;

        public PreviewDialog(SamplePreviewReport report)
        {
            _report = report;

            Title = "A/B Audio Sample Preview \u2014 " + report.SourceItem.FileName;
            Theme.FitWindowToWorkArea(this, 900, 580, 680, 440);
            Background = Theme.Bg;
            Foreground = Theme.TextPrimary;
            FontFamily = new FontFamily("Segoe UI");

            _timer.Interval = TimeSpan.FromMilliseconds(80);
            _timer.Tick += OnPlayerTick;
            _player.MediaEnded += delegate
            {
                _isPlaying = false;
                _timer.Stop();
                UpdatePlayButtons();
            };

            Closing += delegate
            {
                StopPlayback();
                _player.Close();
            };

            BuildUi();
        }

        private void BuildUi()
        {
            Grid root = new Grid();
            root.Margin = new Thickness(16);
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Header
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Waveforms
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Transport bar
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Batch projection
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Close row

            // Row 0: Header Metrics Card
            Border headerCard = new Border();
            headerCard.Background = Theme.Surface;
            headerCard.BorderBrush = Theme.Border;
            headerCard.BorderThickness = new Thickness(1);
            headerCard.CornerRadius = new CornerRadius(8);
            headerCard.Padding = new Thickness(14, 10, 14, 10);
            headerCard.Margin = new Thickness(0, 0, 0, 12);

            DockPanel hd = new DockPanel();
            hd.LastChildFill = true;

            double deltaPct = _report.SourceItem.OriginalBytes > 0
                ? ((double)(_report.ProjectedTrackOutputBytes - _report.SourceItem.OriginalBytes) / _report.SourceItem.OriginalBytes) * 100.0
                : 0.0;

            Border badge = new Border();
            badge.Background = deltaPct <= 0 ? Theme.SuccessSoft : Theme.WarningSoft;
            badge.BorderBrush = deltaPct <= 0 ? Theme.Success : Theme.Warning;
            badge.BorderThickness = new Thickness(1);
            badge.CornerRadius = new CornerRadius(6);
            badge.Padding = new Thickness(12, 6, 12, 6);
            badge.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(badge, Dock.Right);

            TextBlock badgeTb = new TextBlock();
            badgeTb.Text = string.Format(
                CultureInfo.InvariantCulture,
                "{0} \u2192 ~{1} ({2:+0.0;-0.0;0.0}%)",
                QueueItem.FormatBytes(_report.SourceItem.OriginalBytes),
                QueueItem.FormatBytes(_report.ProjectedTrackOutputBytes),
                deltaPct);
            badgeTb.Foreground = deltaPct <= 0 ? Theme.Success : Theme.Warning;
            badgeTb.FontWeight = FontWeights.SemiBold;
            badgeTb.FontSize = 13;
            badge.Child = badgeTb;
            hd.Children.Add(badge);

            StackPanel titleStack = new StackPanel();
            TextBlock fileTb = new TextBlock();
            fileTb.Text = _report.SourceItem.FileName;
            fileTb.FontSize = 15;
            fileTb.FontWeight = FontWeights.SemiBold;
            fileTb.Foreground = Theme.TextPrimary;
            titleStack.Children.Add(fileTb);

            TextBlock subTb = new TextBlock();
            subTb.Text = string.Format(
                CultureInfo.InvariantCulture,
                "Clip: {0} ({1:0.#}s)  \u2022  Source: {2} {3}k {4:0.#}kHz {5}  \u2022  Target: {6}",
                QueueItem.FormatDuration(_report.ClipStartSeconds),
                _report.ClipDurationSeconds,
                (_report.Probe.AudioCodec ?? "audio").ToUpperInvariant(),
                _report.Probe.BitrateKbps,
                _report.Probe.SampleRateHz / 1000.0,
                _report.Probe.Channels == 1 ? "Mono" : "Stereo",
                _report.Plan.SummaryLabel);
            subTb.FontSize = 11.8;
            subTb.Foreground = Theme.TextMuted;
            subTb.Margin = new Thickness(0, 3, 0, 0);
            titleStack.Children.Add(subTb);

            hd.Children.Add(titleStack);
            headerCard.Child = hd;
            Grid.SetRow(headerCard, 0);
            root.Children.Add(headerCard);

            // Row 1: Side-by-Side Waveforms (Original A vs Compressed B)
            Grid waveGrid = new Grid();
            waveGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            waveGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            waveGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            string origExt = System.IO.Path.GetExtension(_report.SourceItem.SourcePath).TrimStart('.').ToUpperInvariant();
            Border cardA = BuildWaveCard(
                "A \u2014 ORIGINAL (" + origExt + ")",
                string.Format(CultureInfo.InvariantCulture, "{0} \u2022 {1} kbps \u2022 {2:0.#} kHz {3}",
                    QueueItem.FormatBytes(_report.SourceItem.OriginalBytes),
                    _report.Probe.BitrateKbps,
                    _report.Probe.SampleRateHz / 1000.0,
                    _report.Probe.Channels == 1 ? "Mono" : "Stereo"),
                Theme.TextMuted,
                Theme.AccentBlue,
                _report.BeforePeaks,
                out _waveBefore,
                out _playheadBefore);
            Grid.SetColumn(cardA, 0);
            waveGrid.Children.Add(cardA);

            Border cardB = BuildWaveCard(
                "B \u2014 COMPRESSED (" + TargetProfile.FormatExtensionLabel(_report.Plan.OutputFormat) + ")",
                string.Format(CultureInfo.InvariantCulture, "~{0} \u2022 {1}",
                    QueueItem.FormatBytes(_report.ProjectedTrackOutputBytes),
                    _report.Plan.SummaryLabel),
                Theme.Success,
                Theme.Success,
                _report.AfterPeaks,
                out _waveAfter,
                out _playheadAfter);
            Grid.SetColumn(cardB, 2);
            waveGrid.Children.Add(cardB);

            Grid.SetRow(waveGrid, 1);
            root.Children.Add(waveGrid);

            // Row 2: Instant Position-Synced A/B Transport Controls
            Border transport = new Border();
            transport.Background = Theme.Surface;
            transport.BorderBrush = Theme.Border;
            transport.BorderThickness = new Thickness(1);
            transport.CornerRadius = new CornerRadius(8);
            transport.Padding = new Thickness(12, 10, 12, 10);
            transport.Margin = new Thickness(0, 12, 0, 10);

            StackPanel tpStack = new StackPanel();
            DockPanel btnRow = new DockPanel();
            btnRow.LastChildFill = true;

            StackPanel leftBtns = new StackPanel();
            leftBtns.Orientation = Orientation.Horizontal;

            _btnPlayA = new Button();
            _btnPlayA.Content = "\u25B6 Listen A: Original";
            _btnPlayA.Margin = new Thickness(0, 0, 8, 0);
            _btnPlayA.Click += delegate { SwitchAndPlay(false); };
            leftBtns.Children.Add(_btnPlayA);

            _btnPlayB = new Button();
            _btnPlayB.Style = (Style)Application.Current.FindResource("PrimaryButton");
            _btnPlayB.Content = "\u25B6 Listen B: Compressed";
            _btnPlayB.Margin = new Thickness(0, 0, 8, 0);
            _btnPlayB.Click += delegate { SwitchAndPlay(true); };
            leftBtns.Children.Add(_btnPlayB);

            _btnStop = new Button();
            _btnStop.Content = "\u25A0 Stop";
            _btnStop.Click += delegate { StopPlayback(); };
            leftBtns.Children.Add(_btnStop);

            btnRow.Children.Add(leftBtns);

            _txtActiveTrack = new TextBlock();
            _txtActiveTrack.Text = "Click A or B to audition \u2014 switching mid-clip stays in sync!";
            _txtActiveTrack.Foreground = Theme.TextMuted;
            _txtActiveTrack.FontSize = 11.8;
            _txtActiveTrack.VerticalAlignment = VerticalAlignment.Center;
            _txtActiveTrack.HorizontalAlignment = HorizontalAlignment.Right;
            btnRow.Children.Add(_txtActiveTrack);

            tpStack.Children.Add(btnRow);

            Grid sliderRow = new Grid();
            sliderRow.Margin = new Thickness(0, 8, 0, 0);
            sliderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            sliderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _seekSlider = new Slider();
            _seekSlider.Minimum = 0;
            _seekSlider.Maximum = Math.Max(1.0, _report.ClipDurationSeconds);
            _seekSlider.ValueChanged += delegate
            {
                if (_suppressSeek) return;
                try
                {
                    if (_isPlaying)
                    {
                        _player.Position = TimeSpan.FromSeconds(_seekSlider.Value);
                    }
                    UpdatePlayheadPosition(_seekSlider.Value);
                }
                catch { }
            };
            Grid.SetColumn(_seekSlider, 0);
            sliderRow.Children.Add(_seekSlider);

            _txtTime = new TextBlock();
            _txtTime.Text = string.Format(CultureInfo.InvariantCulture, "0:00 / {0}", QueueItem.FormatDuration(_report.ClipDurationSeconds));
            _txtTime.Foreground = Theme.TextSecondary;
            _txtTime.FontSize = 11.5;
            _txtTime.Margin = new Thickness(10, 0, 0, 0);
            _txtTime.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(_txtTime, 1);
            sliderRow.Children.Add(_txtTime);

            tpStack.Children.Add(sliderRow);
            transport.Child = tpStack;
            Grid.SetRow(transport, 2);
            root.Children.Add(transport);

            // Row 3: Batch Extrapolation Projection Bar
            Border projCard = new Border();
            projCard.Background = Theme.AccentSoft;
            projCard.BorderBrush = Theme.Primary;
            projCard.BorderThickness = new Thickness(1);
            projCard.CornerRadius = new CornerRadius(7);
            projCard.Padding = new Thickness(12, 8, 12, 8);
            projCard.Margin = new Thickness(0, 0, 0, 10);

            TextBlock projTb = new TextBlock();
            projTb.Foreground = Theme.TextPrimary;
            projTb.FontSize = 12;
            projTb.TextWrapping = TextWrapping.Wrap;
            string profileNote = _report.ActiveProfileCount > 1
                ? string.Format(" across {0} fan-out targets", _report.ActiveProfileCount)
                : string.Empty;
            projTb.Text = string.Format(
                CultureInfo.InvariantCulture,
                "Projected Full Batch ({0} files{1}): {2} \u2192 ~{3}  \u2022  Estimated Batch Time: ~{4}",
                _report.TotalBatchCount,
                profileNote,
                QueueItem.FormatBytes(_report.TotalBatchOriginalBytes),
                QueueItem.FormatBytes(_report.ProjectedBatchOutputBytes),
                QueueItem.FormatDuration(_report.ProjectedBatchSeconds));
            projCard.Child = projTb;
            Grid.SetRow(projCard, 3);
            root.Children.Add(projCard);

            // Row 4: Footer Close button
            DockPanel foot = new DockPanel();
            TextBlock hint = new TextBlock();
            hint.Text = "Temporary preview files are cleaned up automatically when closed.";
            hint.Foreground = Theme.TextMuted;
            hint.FontSize = 11;
            hint.VerticalAlignment = VerticalAlignment.Center;
            foot.Children.Add(hint);

            Button btnClose = new Button();
            btnClose.Content = "Close Preview";
            btnClose.Padding = new Thickness(16, 6, 16, 6);
            DockPanel.SetDock(btnClose, Dock.Right);
            btnClose.HorizontalAlignment = HorizontalAlignment.Right;
            btnClose.Click += delegate { Close(); };
            foot.Children.Add(btnClose);

            Grid.SetRow(foot, 4);
            root.Children.Add(foot);

            Content = root;
        }

        private Border BuildWaveCard(
            string heading,
            string subline,
            Brush titleBrush,
            Brush barBrush,
            float[] peaks,
            out Canvas waveCanvas,
            out Line playhead)
        {
            Border card = new Border();
            card.Background = Theme.Surface;
            card.BorderBrush = Theme.Border;
            card.BorderThickness = new Thickness(1);
            card.CornerRadius = new CornerRadius(8);
            card.Padding = new Thickness(12);

            Grid g = new Grid();
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            StackPanel top = new StackPanel();
            top.Margin = new Thickness(0, 0, 0, 8);
            TextBlock t1 = new TextBlock();
            t1.Text = heading;
            t1.FontSize = 12;
            t1.FontWeight = FontWeights.Bold;
            t1.Foreground = titleBrush;
            top.Children.Add(t1);

            TextBlock t2 = new TextBlock();
            t2.Text = subline;
            t2.FontSize = 11.5;
            t2.Foreground = Theme.TextSecondary;
            t2.Margin = new Thickness(0, 2, 0, 0);
            top.Children.Add(t2);
            Grid.SetRow(top, 0);
            g.Children.Add(top);

            Border waveHost = new Border();
            waveHost.Background = Theme.Bg;
            waveHost.BorderBrush = Theme.Border;
            waveHost.BorderThickness = new Thickness(1);
            waveHost.CornerRadius = new CornerRadius(6);
            waveHost.ClipToBounds = true;

            Canvas c = new Canvas();
            waveCanvas = c;
            Line ph = new Line();
            ph.Stroke = Theme.Warning;
            ph.StrokeThickness = 1.8;
            ph.Visibility = Visibility.Collapsed;
            playhead = ph;

            c.SizeChanged += delegate
            {
                DrawWaveform(c, peaks, barBrush, ph, c.ActualWidth, c.ActualHeight);
            };
            waveHost.Child = c;
            Grid.SetRow(waveHost, 1);
            g.Children.Add(waveHost);

            card.Child = g;
            return card;
        }

        public void ForceRenderWaveformsForCapture(double canvasW, double canvasH)
        {
            if (_waveBefore != null) DrawWaveform(_waveBefore, _report.BeforePeaks, Theme.AccentBlue, _playheadBefore, canvasW, canvasH);
            if (_waveAfter != null) DrawWaveform(_waveAfter, _report.AfterPeaks, Theme.Success, _playheadAfter, canvasW, canvasH);
            if (_playheadAfter != null)
            {
                _playheadAfter.X1 = canvasW * 0.42;
                _playheadAfter.X2 = canvasW * 0.42;
                _playheadAfter.Visibility = Visibility.Visible;
            }
            if (_seekSlider != null) _seekSlider.Value = _report.ClipDurationSeconds * 0.42;
            if (_txtTime != null) _txtTime.Text = "0:08 / 0:20";
            if (_txtActiveTrack != null)
            {
                _txtActiveTrack.Text = "Playing B: COMPRESSED (" + _report.Plan.SummaryLabel + ")";
                _txtActiveTrack.Foreground = Theme.Success;
            }
        }

        private static void DrawWaveform(Canvas canvas, float[] peaks, Brush barBrush, Line playhead, double w, double h)
        {
            canvas.Children.Clear();
            if (w < 10 || h < 10) return;

            // Center baseline
            Line midLine = new Line();
            midLine.X1 = 0;
            midLine.X2 = w;
            midLine.Y1 = h * 0.5;
            midLine.Y2 = h * 0.5;
            midLine.Stroke = Theme.Border;
            midLine.StrokeThickness = 1;
            canvas.Children.Add(midLine);

            if (peaks != null && peaks.Length > 0)
            {
                double slot = w / peaks.Length;
                double barW = Math.Max(1.2, slot * 0.65);
                for (int i = 0; i < peaks.Length; i++)
                {
                    double amp = Math.Max(0.04, Math.Min(1.0, peaks[i]));
                    double bh = amp * (h * 0.82);
                    Rectangle r = new Rectangle();
                    r.Width = barW;
                    r.Height = bh;
                    r.RadiusX = 1;
                    r.RadiusY = 1;
                    r.Fill = barBrush;
                    Canvas.SetLeft(r, i * slot + (slot - barW) * 0.5);
                    Canvas.SetTop(r, (h - bh) * 0.5);
                    canvas.Children.Add(r);
                }
            }

            playhead.Y1 = 0;
            playhead.Y2 = h;
            canvas.Children.Add(playhead);
        }

        private void SwitchAndPlay(bool compressed)
        {
            string targetWav = compressed ? _report.AfterWavPath : _report.BeforeWavPath;
            if (string.IsNullOrEmpty(targetWav) || !File.Exists(targetWav)) return;

            TimeSpan resumePos = TimeSpan.Zero;
            if (_isPlaying)
            {
                try { resumePos = _player.Position; } catch { }
            }
            else if (_seekSlider.Value > 0.05 && _seekSlider.Value < _report.ClipDurationSeconds - 0.2)
            {
                resumePos = TimeSpan.FromSeconds(_seekSlider.Value);
            }

            _playingCompressed = compressed;
            _player.Open(new Uri(targetWav, UriKind.Absolute));
            if (resumePos > TimeSpan.Zero)
            {
                _player.Position = resumePos;
            }
            _player.Play();
            _isPlaying = true;
            _timer.Start();
            UpdatePlayButtons();
        }

        private void StopPlayback()
        {
            _timer.Stop();
            _isPlaying = false;
            try { _player.Stop(); } catch { }
            _suppressSeek = true;
            _seekSlider.Value = 0;
            _suppressSeek = false;
            UpdatePlayheadPosition(0);
            UpdatePlayButtons();
        }

        private void OnPlayerTick(object sender, EventArgs e)
        {
            if (!_isPlaying) return;
            try
            {
                double sec = _player.Position.TotalSeconds;
                _suppressSeek = true;
                _seekSlider.Value = Math.Min(_seekSlider.Maximum, sec);
                _suppressSeek = false;
                _txtTime.Text = string.Format(CultureInfo.InvariantCulture, "{0} / {1}",
                    QueueItem.FormatDuration(sec),
                    QueueItem.FormatDuration(_report.ClipDurationSeconds));
                UpdatePlayheadPosition(sec);
            }
            catch { }
        }

        private void UpdatePlayheadPosition(double sec)
        {
            double frac = _report.ClipDurationSeconds > 0.05 ? Math.Max(0.0, Math.Min(1.0, sec / _report.ClipDurationSeconds)) : 0.0;
            if (_waveBefore != null && _playheadBefore != null)
            {
                double x = frac * _waveBefore.ActualWidth;
                _playheadBefore.X1 = x;
                _playheadBefore.X2 = x;
                _playheadBefore.Visibility = _isPlaying && !_playingCompressed ? Visibility.Visible : Visibility.Collapsed;
            }
            if (_waveAfter != null && _playheadAfter != null)
            {
                double x = frac * _waveAfter.ActualWidth;
                _playheadAfter.X1 = x;
                _playheadAfter.X2 = x;
                _playheadAfter.Visibility = _isPlaying && _playingCompressed ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private void UpdatePlayButtons()
        {
            if (_isPlaying)
            {
                _txtActiveTrack.Text = _playingCompressed
                    ? "Playing B: COMPRESSED (" + _report.Plan.SummaryLabel + ")"
                    : "Playing A: ORIGINAL Source";
                _txtActiveTrack.Foreground = _playingCompressed ? Theme.Success : Theme.Primary;
            }
            else
            {
                _txtActiveTrack.Text = "Click A or B to audition \u2014 switching mid-clip stays in sync!";
                _txtActiveTrack.Foreground = Theme.TextMuted;
            }
        }
    }
}
