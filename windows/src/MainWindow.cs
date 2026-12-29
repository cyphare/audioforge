using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace AudioForge
{
    public sealed class MainWindow : Window
    {
        private readonly ObservableCollection<QueueItem> _items = new ObservableCollection<QueueItem>();
        private readonly ObservableCollection<TargetProfile> _fanOutProfiles = new ObservableCollection<TargetProfile>();
        private readonly HashSet<string> _knownPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private ICollectionView _itemsView;

        private bool _isRunning;
        private bool _isPaused;
        private CancellationTokenSource _batchCts;
        private ManualResetEventSlim _pauseGate;
        private Stopwatch _batchWatch;
        private string _activeFilter = "All";
        private string _lastOutputFolderUsed = string.Empty;

        // Header badges
        private Border _engineBadge;
        private TextBlock _engineBadgeText;
        private TextBlock _queueSummaryHeader;

        // Filter & search
        private TextBox _searchBox;
        private Button _tabAll, _tabMp3, _tabOtherAudio, _tabVideo, _tabDone, _tabSkipped, _tabFailed;

        // Queue
        private ListView _queueList;
        private Border _dropPlaceholder;

        // Sidebar: Output Format & Target Modes
        private ComboBox _cmbOutputFormat;
        private ComboBox _cmbTargetMode;
        private StackPanel _panelPercent;
        private Slider _sliderPercent;
        private TextBlock _txtPercentValue;

        private StackPanel _panelPerFile;
        private TextBox _txtMaxFileVal;
        private ComboBox _cmbMaxFileUnit;

        private StackPanel _panelBatchBudget;
        private TextBox _txtBatchBudgetVal;
        private ComboBox _cmbBatchBudgetUnit;
        private TextBlock _txtBatchBudgetHint;

        private StackPanel _panelPreset;
        private ComboBox _cmbQualityPreset;

        // Multi-Target Fan-Out
        private CheckBox _chkMultiTarget;
        private StackPanel _panelFanOutBody;
        private ListBox _lstFanOutProfiles;
        private TextBlock _txtFanOutCount;

        // Encoding overrides & smart quality
        private ComboBox _cmbRateControl;
        private TextBox _txtCustomKbps;
        private ComboBox _cmbSampleRate;
        private ComboBox _cmbChannels;
        private CheckBox _chkSmartLowBitrate;
        private CheckBox _chkAntiInflation;
        private CheckBox _chkSkipUnderTarget;

        // Metadata & cleanup
        private ComboBox _cmbMetadataPolicy;
        private CheckBox _chkTrimSilence;
        private CheckBox _chkLoudnessNorm;

        // Output destination
        private ComboBox _cmbOutputMode;
        private Grid _panelOutputFolder;
        private TextBox _txtOutputFolder;
        private TextBlock _txtOutputHint;
        private CheckBox _chkPreserveTimestamps;
        private CheckBox _chkCrashSafeResume;

        // Bottom execution bar
        private TextBlock _txtProgressStats;
        private ProgressBar _progressBar;
        private Button _btnStart;
        private Button _btnPause;
        private Button _btnCancel;
        private Button _btnOpenOut;
        private Button _btnPreview;
        private Button _btnClearDone;
        private Button _btnClearAll;

        public MainWindow(string[] startupArgs)
        {
            Title = "AudioForge \u2014 Batch MP3 & Audio Multi-Target Compressor";
            Theme.FitWindowToWorkArea(this, 1220, 720, 920, 560);
            Background = Theme.Bg;
            Foreground = Theme.TextPrimary;
            FontFamily = new FontFamily("Segoe UI");
            AllowDrop = true;

            List<TargetProfile> defaults = TargetProfile.CreateDefaultFanOutProfiles();
            for (int i = 0; i < defaults.Count; i++)
            {
                _fanOutProfiles.Add(defaults[i]);
            }

            BuildUi();
            SetupCollectionView();
            WireEvents();
            SyncTargetModePanels();
            SyncFanOutPanel();
            SyncOutputModePanels();
            RefreshTargetPreviews();

            Loaded += delegate
            {
                BeginEngineProbe();
                if (startupArgs != null && startupArgs.Length > 0)
                {
                    AddPathsAsync(startupArgs);
                }
            };

            Closing += delegate(object sender, CancelEventArgs e)
            {
                if (_isRunning)
                {
                    MessageBoxResult res = MessageBox.Show(
                        this,
                        "A batch compression job is currently running. Stop it and close AudioForge?",
                        "AudioForge",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning);
                    if (res != MessageBoxResult.Yes)
                    {
                        e.Cancel = true;
                        return;
                    }
                    CancelBatch();
                }
                FfmpegRuntime.KillAllActiveProcesses();
            };
        }

        private void BuildUi()
        {
            Grid root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // === HEADER ===
            Border header = new Border();
            header.Background = Theme.Surface;
            header.BorderBrush = Theme.Border;
            header.BorderThickness = new Thickness(0, 0, 0, 1);
            header.Padding = new Thickness(16, 9, 16, 9);

            DockPanel headerDock = new DockPanel();
            headerDock.LastChildFill = true;

            StackPanel toolBtns = new StackPanel();
            toolBtns.Orientation = Orientation.Horizontal;
            toolBtns.HorizontalAlignment = HorizontalAlignment.Right;
            toolBtns.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(toolBtns, Dock.Right);

            Button btnAddFiles = MakeIconButton(IconKind.Plus, "Add Files", Theme.TextPrimary);
            btnAddFiles.Margin = new Thickness(0, 0, 7, 0);
            btnAddFiles.Click += OnAddFilesClick;
            toolBtns.Children.Add(btnAddFiles);

            Button btnAddFolder = MakeIconButton(IconKind.Folder, "Add Folder", Theme.TextPrimary);
            btnAddFolder.Margin = new Thickness(0, 0, 7, 0);
            btnAddFolder.Click += OnAddFolderClick;
            toolBtns.Children.Add(btnAddFolder);

            _btnPreview = MakeIconButton(IconKind.Headphones, "A/B Preview", Theme.Primary);
            _btnPreview.Margin = new Thickness(0, 0, 7, 0);
            _btnPreview.ToolTip = "Audition Original (A) vs Compressed (B) clip + project full batch size before running";
            _btnPreview.Click += OnSamplePreviewClick;
            toolBtns.Children.Add(_btnPreview);

            _btnClearDone = new Button();
            _btnClearDone.Content = "Clear Done";
            _btnClearDone.Margin = new Thickness(0, 0, 6, 0);
            _btnClearDone.Click += OnClearDoneClick;
            toolBtns.Children.Add(_btnClearDone);

            _btnClearAll = MakeIconButton(IconKind.Trash, "Clear All", Theme.TextMuted);
            _btnClearAll.Click += OnClearAllClick;
            toolBtns.Children.Add(_btnClearAll);

            headerDock.Children.Add(toolBtns);

            StackPanel brandPanel = new StackPanel();
            brandPanel.Orientation = Orientation.Horizontal;
            brandPanel.VerticalAlignment = VerticalAlignment.Center;

            Border logoBox = new Border();
            logoBox.Width = 34;
            logoBox.Height = 34;
            logoBox.CornerRadius = new CornerRadius(8);
            logoBox.Background = Theme.Primary;
            logoBox.Margin = new Thickness(0, 0, 10, 0);
            logoBox.Child = Theme.CreateIcon(IconKind.Wave, 19, Brushes.White);
            brandPanel.Children.Add(logoBox);

            StackPanel titleText = new StackPanel();
            titleText.VerticalAlignment = VerticalAlignment.Center;
            TextBlock appTitle = new TextBlock();
            appTitle.Text = "AudioForge";
            appTitle.FontSize = 16.5;
            appTitle.FontWeight = FontWeights.Bold;
            appTitle.Foreground = Theme.TextPrimary;
            titleText.Children.Add(appTitle);

            TextBlock appSub = new TextBlock();
            appSub.Text = "Offline Batch MP3 / Opus / M4A / OGG Compressor";
            appSub.FontSize = 11.2;
            appSub.Foreground = Theme.TextMuted;
            titleText.Children.Add(appSub);
            brandPanel.Children.Add(titleText);

            _engineBadge = new Border();
            _engineBadge.Background = Theme.Elevated;
            _engineBadge.BorderBrush = Theme.Border;
            _engineBadge.BorderThickness = new Thickness(1);
            _engineBadge.CornerRadius = new CornerRadius(12);
            _engineBadge.Padding = new Thickness(9, 4, 9, 4);
            _engineBadge.Margin = new Thickness(14, 0, 10, 0);
            _engineBadge.VerticalAlignment = VerticalAlignment.Center;

            StackPanel engInner = new StackPanel();
            engInner.Orientation = Orientation.Horizontal;
            engInner.Children.Add(Theme.CreateIcon(IconKind.Bolt, 13, Theme.Success));
            _engineBadgeText = new TextBlock();
            _engineBadgeText.Text = "Probing codecs...";
            _engineBadgeText.FontSize = 11.2;
            _engineBadgeText.Foreground = Theme.TextSecondary;
            _engineBadgeText.Margin = new Thickness(5, 0, 0, 0);
            engInner.Children.Add(_engineBadgeText);
            _engineBadge.Child = engInner;
            brandPanel.Children.Add(_engineBadge);

            headerDock.Children.Add(brandPanel);
            header.Child = headerDock;
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            // === MAIN WORKSPACE ===
            Grid body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(370) });

            // LEFT PANEL: Queue
            Grid leftPanel = new Grid();
            leftPanel.Margin = new Thickness(14, 12, 10, 12);
            leftPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            leftPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // Filter & Search Toolbar
            DockPanel filterBar = new DockPanel();
            filterBar.Margin = new Thickness(0, 0, 0, 8);
            filterBar.LastChildFill = true;

            StackPanel tabs = new StackPanel();
            tabs.Orientation = Orientation.Horizontal;
            _tabAll = MakeFilterTab("All", true);
            _tabMp3 = MakeFilterTab("MP3", false);
            _tabOtherAudio = MakeFilterTab("Other Audio", false);
            _tabVideo = MakeFilterTab("Video\u2192Aud", false);
            _tabDone = MakeFilterTab("Done", false);
            _tabSkipped = MakeFilterTab("Skipped", false);
            _tabFailed = MakeFilterTab("Failed", false);

            tabs.Children.Add(_tabAll);
            tabs.Children.Add(_tabMp3);
            tabs.Children.Add(_tabOtherAudio);
            tabs.Children.Add(_tabVideo);
            tabs.Children.Add(_tabDone);
            tabs.Children.Add(_tabSkipped);
            tabs.Children.Add(_tabFailed);
            filterBar.Children.Add(tabs);

            StackPanel rightFilter = new StackPanel();
            rightFilter.Orientation = Orientation.Horizontal;
            rightFilter.HorizontalAlignment = HorizontalAlignment.Right;
            DockPanel.SetDock(rightFilter, Dock.Right);

            _queueSummaryHeader = new TextBlock();
            _queueSummaryHeader.Text = "0 files (0 B)";
            _queueSummaryHeader.Foreground = Theme.TextMuted;
            _queueSummaryHeader.FontSize = 11.5;
            _queueSummaryHeader.VerticalAlignment = VerticalAlignment.Center;
            _queueSummaryHeader.Margin = new Thickness(0, 0, 10, 0);
            rightFilter.Children.Add(_queueSummaryHeader);

            _searchBox = new TextBox();
            _searchBox.Width = 175;
            _searchBox.ToolTip = "Filter queue by filename or subfolder";
            _searchBox.TextChanged += delegate { if (_itemsView != null) _itemsView.Refresh(); };
            rightFilter.Children.Add(_searchBox);

            filterBar.Children.Add(rightFilter);
            Grid.SetRow(filterBar, 0);
            leftPanel.Children.Add(filterBar);

            // Virtualized Queue ListView + Drop Placeholder
            Border queueCard = new Border();
            queueCard.Background = Theme.Surface;
            queueCard.BorderBrush = Theme.Border;
            queueCard.BorderThickness = new Thickness(1);
            queueCard.CornerRadius = new CornerRadius(8);
            queueCard.ClipToBounds = true;

            Grid queueHost = new Grid();
            _queueList = new ListView();
            _queueList.Background = Brushes.Transparent;
            _queueList.BorderThickness = new Thickness(0);
            _queueList.ItemsSource = _items;
            VirtualizingStackPanel.SetIsVirtualizing(_queueList, true);
            VirtualizingStackPanel.SetVirtualizationMode(_queueList, VirtualizationMode.Recycling);

            GridView gv = new GridView();
            gv.Columns.Add(BuildTextColumn("File / Relative Path", "DisplayLocation", 178, Theme.TextPrimary, FontWeights.Normal));
            gv.Columns.Add(BuildBadgeColumn("Source", "KindBadge", "KindBrush", 74));
            gv.Columns.Add(BuildTextColumn("Dur", "DurationText", 44, Theme.TextMuted, FontWeights.Normal));
            gv.Columns.Add(BuildTextColumn("Original", "OriginalSizeText", 68, Theme.TextSecondary, FontWeights.Normal));
            gv.Columns.Add(BuildTextColumn("Target", "TargetText", 106, Theme.Primary, FontWeights.Normal));
            gv.Columns.Add(BuildBoundBrushColumn("Status", "StatusText", "StatusBrush", 84));
            gv.Columns.Add(BuildTextColumn("Output Format", "OutputSummary", 122, Theme.TextSecondary, FontWeights.Normal));
            gv.Columns.Add(BuildTextColumn("New Size", "OutputSizeText", 64, Theme.TextPrimary, FontWeights.SemiBold));
            gv.Columns.Add(BuildBoundBrushColumn("Saved", "SavingsText", "SavingsBrush", 56));
            _queueList.View = gv;
            queueHost.Children.Add(_queueList);

            _dropPlaceholder = new Border();
            _dropPlaceholder.Background = Brushes.Transparent;
            _dropPlaceholder.IsHitTestVisible = false;
            StackPanel dropStack = new StackPanel();
            dropStack.VerticalAlignment = VerticalAlignment.Center;
            dropStack.HorizontalAlignment = HorizontalAlignment.Center;

            Border dropIcon = new Border();
            dropIcon.Width = 54;
            dropIcon.Height = 54;
            dropIcon.CornerRadius = new CornerRadius(14);
            dropIcon.Background = Theme.Elevated;
            dropIcon.BorderBrush = Theme.Border;
            dropIcon.BorderThickness = new Thickness(1);
            dropIcon.HorizontalAlignment = HorizontalAlignment.Center;
            dropIcon.Child = Theme.CreateIcon(IconKind.Wave, 28, Theme.Primary);
            dropStack.Children.Add(dropIcon);

            TextBlock dropT1 = new TextBlock();
            dropT1.Text = "Drop MP3s, audio files, videos, or entire folders here";
            dropT1.FontSize = 15;
            dropT1.FontWeight = FontWeights.SemiBold;
            dropT1.Foreground = Theme.TextPrimary;
            dropT1.HorizontalAlignment = HorizontalAlignment.Center;
            dropT1.Margin = new Thickness(0, 12, 0, 4);
            dropStack.Children.Add(dropT1);

            TextBlock dropT2 = new TextBlock();
            dropT2.Text = "Accepts MP3, WAV, FLAC, M4A, AAC, OGG, OPUS, WMA & MP4/MKV audio extraction \u2022 100% offline";
            dropT2.FontSize = 12;
            dropT2.Foreground = Theme.TextMuted;
            dropT2.HorizontalAlignment = HorizontalAlignment.Center;
            dropStack.Children.Add(dropT2);

            _dropPlaceholder.Child = dropStack;
            queueHost.Children.Add(_dropPlaceholder);
            queueCard.Child = queueHost;

            Grid.SetRow(queueCard, 1);
            leftPanel.Children.Add(queueCard);

            Grid.SetColumn(leftPanel, 0);
            body.Children.Add(leftPanel);

            // RIGHT PANEL: Scrollable Configuration Sidebar
            Border sidebarBorder = new Border();
            sidebarBorder.Background = Theme.Surface;
            sidebarBorder.BorderBrush = Theme.Border;
            sidebarBorder.BorderThickness = new Thickness(1, 0, 0, 0);

            ScrollViewer sidebarScroll = new ScrollViewer();
            sidebarScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            sidebarScroll.Padding = new Thickness(14, 12, 14, 14);

            StackPanel side = new StackPanel();
            side.Children.Add(BuildFormatAndTargetsCard());
            side.Children.Add(BuildMultiTargetFanOutCard());
            side.Children.Add(BuildEncodingOverridesCard());
            side.Children.Add(BuildMetadataAndCleanupCard());
            side.Children.Add(BuildOutputCard());

            sidebarScroll.Content = side;
            sidebarBorder.Child = sidebarScroll;
            Grid.SetColumn(sidebarBorder, 1);
            body.Children.Add(sidebarBorder);

            Grid.SetRow(body, 1);
            root.Children.Add(body);

            // === BOTTOM EXECUTION BAR ===
            Border bottom = new Border();
            bottom.Background = Theme.Surface;
            bottom.BorderBrush = Theme.Border;
            bottom.BorderThickness = new Thickness(0, 1, 0, 0);
            bottom.Padding = new Thickness(16, 10, 16, 10);

            Grid bGrid = new Grid();
            bGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel progStack = new StackPanel();
            progStack.VerticalAlignment = VerticalAlignment.Center;
            progStack.Margin = new Thickness(0, 0, 16, 0);

            _txtProgressStats = new TextBlock();
            _txtProgressStats.Text = "Ready \u2014 add audio or video files to start batch compression.";
            _txtProgressStats.FontSize = 12;
            _txtProgressStats.Foreground = Theme.TextSecondary;
            _txtProgressStats.Margin = new Thickness(0, 0, 0, 5);
            progStack.Children.Add(_txtProgressStats);

            _progressBar = new ProgressBar();
            _progressBar.Minimum = 0;
            _progressBar.Maximum = 100;
            _progressBar.Value = 0;
            progStack.Children.Add(_progressBar);

            Grid.SetColumn(progStack, 0);
            bGrid.Children.Add(progStack);

            StackPanel execBtns = new StackPanel();
            execBtns.Orientation = Orientation.Horizontal;
            execBtns.VerticalAlignment = VerticalAlignment.Center;

            _btnOpenOut = MakeIconButton(IconKind.External, "Open Output", Theme.TextSecondary);
            _btnOpenOut.Margin = new Thickness(0, 0, 8, 0);
            _btnOpenOut.Click += OnOpenOutputClick;
            execBtns.Children.Add(_btnOpenOut);

            _btnPause = MakeIconButton(IconKind.Pause, "Pause", Theme.Warning);
            _btnPause.Margin = new Thickness(0, 0, 8, 0);
            _btnPause.IsEnabled = false;
            _btnPause.Click += OnPauseResumeClick;
            execBtns.Children.Add(_btnPause);

            _btnCancel = new Button();
            _btnCancel.Style = (Style)Application.Current.FindResource("DangerButton");
            _btnCancel.Content = "Cancel";
            _btnCancel.Margin = new Thickness(0, 0, 8, 0);
            _btnCancel.IsEnabled = false;
            _btnCancel.Click += delegate { CancelBatch(); };
            execBtns.Children.Add(_btnCancel);

            _btnStart = new Button();
            _btnStart.Style = (Style)Application.Current.FindResource("PrimaryButton");
            _btnStart.Content = "\u25B6  Start Batch Compression";
            _btnStart.MinWidth = 175;
            _btnStart.Click += OnStartBatchClick;
            execBtns.Children.Add(_btnStart);

            Grid.SetColumn(execBtns, 1);
            bGrid.Children.Add(execBtns);

            bottom.Child = bGrid;
            Grid.SetRow(bottom, 2);
            root.Children.Add(bottom);

            Content = root;
        }

        private Border BuildFormatAndTargetsCard()
        {
            StackPanel sp = new StackPanel();
            sp.Children.Add(MakeSectionHeader("1. Output Format & Compression Target"));

            sp.Children.Add(MakeFieldLabel("Output Audio Format"));
            _cmbOutputFormat = new ComboBox();
            _cmbOutputFormat.Items.Add("MP3 (.mp3) \u2014 Universal LAME (Default)");
            _cmbOutputFormat.Items.Add("Opus (.opus) \u2014 Ultra-Small High Efficiency");
            _cmbOutputFormat.Items.Add("AAC / M4A (.m4a) \u2014 Apple & Mobile Fast-Start");
            _cmbOutputFormat.Items.Add("OGG Vorbis (.ogg) \u2014 Open Audio Container");
            _cmbOutputFormat.SelectedIndex = 0;
            _cmbOutputFormat.Margin = new Thickness(0, 0, 0, 8);
            sp.Children.Add(_cmbOutputFormat);

            sp.Children.Add(MakeFieldLabel("Target Mode (MediaForge-Style)"));
            _cmbTargetMode = new ComboBox();
            _cmbTargetMode.Items.Add("Target Percentage (10%\u201395% of original)");
            _cmbTargetMode.Items.Add("Per-File Max Size (KB / MB) + Platform Caps");
            _cmbTargetMode.Items.Add("Total Batch Size Budget (Fit whole queue)");
            _cmbTargetMode.Items.Add("Quality / Bitrate Presets (Music / Voice)");
            _cmbTargetMode.SelectedIndex = 0;
            _cmbTargetMode.Margin = new Thickness(0, 0, 0, 8);
            sp.Children.Add(_cmbTargetMode);

            // Panel 1: Target Percentage
            _panelPercent = new StackPanel();
            DockPanel pctHead = new DockPanel();
            pctHead.Children.Add(MakeSmallMuted("Target file size ratio:"));
            _txtPercentValue = new TextBlock();
            _txtPercentValue.Text = "50%";
            _txtPercentValue.FontWeight = FontWeights.Bold;
            _txtPercentValue.Foreground = Theme.Primary;
            _txtPercentValue.HorizontalAlignment = HorizontalAlignment.Right;
            DockPanel.SetDock(_txtPercentValue, Dock.Right);
            pctHead.Children.Add(_txtPercentValue);
            _panelPercent.Children.Add(pctHead);

            _sliderPercent = new Slider();
            _sliderPercent.Minimum = 10;
            _sliderPercent.Maximum = 95;
            _sliderPercent.Value = 50;
            _sliderPercent.IsSnapToTickEnabled = true;
            _sliderPercent.TickFrequency = 5;
            _sliderPercent.Margin = new Thickness(0, 3, 0, 2);
            _panelPercent.Children.Add(_sliderPercent);
            sp.Children.Add(_panelPercent);

            // Panel 2: Per-File Max Size + Platform Quick-Target Pills
            _panelPerFile = new StackPanel();
            Grid pfRow = new Grid();
            pfRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            pfRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            pfRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) });

            _txtMaxFileVal = new TextBox();
            _txtMaxFileVal.Text = "2";
            Grid.SetColumn(_txtMaxFileVal, 0);
            pfRow.Children.Add(_txtMaxFileVal);

            _cmbMaxFileUnit = new ComboBox();
            _cmbMaxFileUnit.Items.Add("KB");
            _cmbMaxFileUnit.Items.Add("MB");
            _cmbMaxFileUnit.SelectedIndex = 1;
            Grid.SetColumn(_cmbMaxFileUnit, 2);
            pfRow.Children.Add(_cmbMaxFileUnit);
            _panelPerFile.Children.Add(pfRow);

            TextBlock platLbl = MakeSmallMuted("Platform Quick-Targets (one-click safe caps):");
            platLbl.Margin = new Thickness(0, 7, 0, 4);
            _panelPerFile.Children.Add(platLbl);

            WrapPanel pills = new WrapPanel();
            pills.Children.Add(MakePlatformPill("Discord 10MB", "9.8", 1));
            pills.Children.Add(MakePlatformPill("WhatsApp 16MB", "15.5", 1));
            pills.Children.Add(MakePlatformPill("Email 25MB", "24.5", 1));
            pills.Children.Add(MakePlatformPill("Voice 2MB", "2", 1));
            pills.Children.Add(MakePlatformPill("Tiny 500KB", "500", 0));
            _panelPerFile.Children.Add(pills);
            sp.Children.Add(_panelPerFile);

            // Panel 3: Total Batch Budget
            _panelBatchBudget = new StackPanel();
            Grid bbRow = new Grid();
            bbRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bbRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            bbRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) });

            _txtBatchBudgetVal = new TextBox();
            _txtBatchBudgetVal.Text = "50";
            Grid.SetColumn(_txtBatchBudgetVal, 0);
            bbRow.Children.Add(_txtBatchBudgetVal);

            _cmbBatchBudgetUnit = new ComboBox();
            _cmbBatchBudgetUnit.Items.Add("MB");
            _cmbBatchBudgetUnit.Items.Add("GB");
            _cmbBatchBudgetUnit.SelectedIndex = 0;
            Grid.SetColumn(_cmbBatchBudgetUnit, 2);
            bbRow.Children.Add(_cmbBatchBudgetUnit);
            _panelBatchBudget.Children.Add(bbRow);

            _txtBatchBudgetHint = MakeSmallMuted("Fits entire queue into total byte budget with rolling slack redistribution.");
            _txtBatchBudgetHint.Margin = new Thickness(0, 4, 0, 0);
            _panelBatchBudget.Children.Add(_txtBatchBudgetHint);
            sp.Children.Add(_panelBatchBudget);

            // Panel 4: Quality / Bitrate Presets
            _panelPreset = new StackPanel();
            _cmbQualityPreset = new ComboBox();
            _cmbQualityPreset.Items.Add("Studio High (256 kbps / V0)");
            _cmbQualityPreset.Items.Add("High Music (192 kbps / V2)");
            _cmbQualityPreset.Items.Add("Balanced Sharing (128 kbps / V5)");
            _cmbQualityPreset.Items.Add("Compact Audio (64 kbps)");
            _cmbQualityPreset.Items.Add("Voice / Podcast (32 kbps Mono)");
            _cmbQualityPreset.Items.Add("Ultra-Compact Voice (24 kbps Mono)");
            _cmbQualityPreset.SelectedIndex = 2;
            _panelPreset.Children.Add(_cmbQualityPreset);
            sp.Children.Add(_panelPreset);

            return WrapSidebarCard(sp);
        }

        private Border BuildMultiTargetFanOutCard()
        {
            StackPanel sp = new StackPanel();
            DockPanel head = new DockPanel();
            TextBlock hdr = MakeSectionHeader("2. Multi-Target Simultaneous Fan-Out");
            hdr.Margin = new Thickness(0);
            head.Children.Add(hdr);

            _txtFanOutCount = new TextBlock();
            _txtFanOutCount.Text = "Off";
            _txtFanOutCount.FontSize = 11;
            _txtFanOutCount.Foreground = Theme.Primary;
            _txtFanOutCount.HorizontalAlignment = HorizontalAlignment.Right;
            DockPanel.SetDock(_txtFanOutCount, Dock.Right);
            head.Children.Add(_txtFanOutCount);
            head.Margin = new Thickness(0, 0, 0, 6);
            sp.Children.Add(head);

            _chkMultiTarget = new CheckBox();
            _chkMultiTarget.Content = "Export multiple target profiles per file in one run";
            _chkMultiTarget.IsChecked = false;
            sp.Children.Add(_chkMultiTarget);

            _panelFanOutBody = new StackPanel();
            _panelFanOutBody.Margin = new Thickness(0, 6, 0, 0);

            _lstFanOutProfiles = new ListBox();
            _lstFanOutProfiles.Background = Theme.Bg;
            _lstFanOutProfiles.BorderBrush = Theme.Border;
            _lstFanOutProfiles.BorderThickness = new Thickness(1);
            _lstFanOutProfiles.MaxHeight = 148;
            _lstFanOutProfiles.ItemsSource = _fanOutProfiles;

            DataTemplate dt = new DataTemplate(typeof(TargetProfile));
            FrameworkElementFactory row = new FrameworkElementFactory(typeof(DockPanel));
            row.SetValue(FrameworkElement.MarginProperty, new Thickness(2, 2, 2, 2));

            FrameworkElementFactory chk = new FrameworkElementFactory(typeof(CheckBox));
            chk.SetBinding(CheckBox.IsCheckedProperty, new Binding("IsEnabled") { Mode = BindingMode.TwoWay });
            chk.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            row.AppendChild(chk);

            FrameworkElementFactory txtStack = new FrameworkElementFactory(typeof(StackPanel));
            txtStack.SetValue(FrameworkElement.MarginProperty, new Thickness(2, 0, 0, 0));

            FrameworkElementFactory tName = new FrameworkElementFactory(typeof(TextBlock));
            tName.SetBinding(TextBlock.TextProperty, new Binding("Name"));
            tName.SetValue(TextBlock.ForegroundProperty, Theme.TextPrimary);
            tName.SetValue(TextBlock.FontSizeProperty, 11.5);
            tName.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
            txtStack.AppendChild(tName);

            FrameworkElementFactory tSub = new FrameworkElementFactory(typeof(TextBlock));
            tSub.SetBinding(TextBlock.TextProperty, new Binding("SummaryText"));
            tSub.SetValue(TextBlock.ForegroundProperty, Theme.TextMuted);
            tSub.SetValue(TextBlock.FontSizeProperty, 10.5);
            txtStack.AppendChild(tSub);

            row.AppendChild(txtStack);
            dt.VisualTree = row;
            _lstFanOutProfiles.ItemTemplate = dt;
            _panelFanOutBody.Children.Add(_lstFanOutProfiles);

            Grid foBtns = new Grid();
            foBtns.Margin = new Thickness(0, 6, 0, 0);
            foBtns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            foBtns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            foBtns.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Button btnAddCur = new Button();
            btnAddCur.Content = "+ Add Current Target";
            btnAddCur.FontSize = 11.2;
            btnAddCur.Click += OnAddCurrentProfileClick;
            Grid.SetColumn(btnAddCur, 0);
            foBtns.Children.Add(btnAddCur);

            Button btnRemove = new Button();
            btnRemove.Content = "Remove";
            btnRemove.FontSize = 11.2;
            btnRemove.Click += OnRemoveProfileClick;
            Grid.SetColumn(btnRemove, 2);
            foBtns.Children.Add(btnRemove);

            _panelFanOutBody.Children.Add(foBtns);
            sp.Children.Add(_panelFanOutBody);

            return WrapSidebarCard(sp);
        }

        private Border BuildEncodingOverridesCard()
        {
            StackPanel sp = new StackPanel();
            sp.Children.Add(MakeSectionHeader("3. Manual Overrides & Smart Quality"));

            Grid g1 = new Grid();
            g1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            g1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            StackPanel rcCol = new StackPanel();
            rcCol.Children.Add(MakeFieldLabel("Rate Control"));
            _cmbRateControl = new ComboBox();
            _cmbRateControl.Items.Add("Auto (Smart)");
            _cmbRateControl.Items.Add("CBR (Constant)");
            _cmbRateControl.Items.Add("VBR (Variable)");
            _cmbRateControl.SelectedIndex = 0;
            rcCol.Children.Add(_cmbRateControl);
            Grid.SetColumn(rcCol, 0);
            g1.Children.Add(rcCol);

            StackPanel kbCol = new StackPanel();
            kbCol.Children.Add(MakeFieldLabel("Custom kbps (0=Auto)"));
            _txtCustomKbps = new TextBox();
            _txtCustomKbps.Text = "0";
            kbCol.Children.Add(_txtCustomKbps);
            Grid.SetColumn(kbCol, 2);
            g1.Children.Add(kbCol);
            g1.Margin = new Thickness(0, 0, 0, 7);
            sp.Children.Add(g1);

            Grid g2 = new Grid();
            g2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            g2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            StackPanel srCol = new StackPanel();
            srCol.Children.Add(MakeFieldLabel("Sample Rate"));
            _cmbSampleRate = new ComboBox();
            _cmbSampleRate.Items.Add("Auto (Smart)");
            _cmbSampleRate.Items.Add("48000 Hz");
            _cmbSampleRate.Items.Add("44100 Hz");
            _cmbSampleRate.Items.Add("32000 Hz");
            _cmbSampleRate.Items.Add("24000 Hz");
            _cmbSampleRate.Items.Add("22050 Hz");
            _cmbSampleRate.Items.Add("16000 Hz");
            _cmbSampleRate.SelectedIndex = 0;
            srCol.Children.Add(_cmbSampleRate);
            Grid.SetColumn(srCol, 0);
            g2.Children.Add(srCol);

            StackPanel chCol = new StackPanel();
            chCol.Children.Add(MakeFieldLabel("Channels"));
            _cmbChannels = new ComboBox();
            _cmbChannels.Items.Add("Auto (Smart)");
            _cmbChannels.Items.Add("Stereo (2 ch)");
            _cmbChannels.Items.Add("Mono (1 ch)");
            _cmbChannels.SelectedIndex = 0;
            chCol.Children.Add(_cmbChannels);
            Grid.SetColumn(chCol, 2);
            g2.Children.Add(chCol);
            g2.Margin = new Thickness(0, 0, 0, 6);
            sp.Children.Add(g2);

            _chkSmartLowBitrate = new CheckBox();
            _chkSmartLowBitrate.Content = "Smart Low-Bitrate Adaptation (Auto-Mono <56k)";
            _chkSmartLowBitrate.IsChecked = true;
            sp.Children.Add(_chkSmartLowBitrate);

            _chkAntiInflation = new CheckBox();
            _chkAntiInflation.Content = "Anti-Inflation Guard (never grow matching MP3)";
            _chkAntiInflation.IsChecked = true;
            sp.Children.Add(_chkAntiInflation);

            _chkSkipUnderTarget = new CheckBox();
            _chkSkipUnderTarget.Content = "Skip matching files already under cap";
            _chkSkipUnderTarget.IsChecked = true;
            sp.Children.Add(_chkSkipUnderTarget);

            return WrapSidebarCard(sp);
        }

        private Border BuildMetadataAndCleanupCard()
        {
            StackPanel sp = new StackPanel();
            sp.Children.Add(MakeSectionHeader("4. ID3 Tags, Cover Art & Cleanup"));

            sp.Children.Add(MakeFieldLabel("ID3 Metadata & Embedded Album Art"));
            _cmbMetadataPolicy = new ComboBox();
            _cmbMetadataPolicy.Items.Add("Smart Shrink Cover + Keep ID3 Tags (Recommended)");
            _cmbMetadataPolicy.Items.Add("Keep Original Cover Art + All Tags");
            _cmbMetadataPolicy.Items.Add("Strip All Metadata & Cover Art (Smallest)");
            _cmbMetadataPolicy.SelectedIndex = 0;
            _cmbMetadataPolicy.Margin = new Thickness(0, 0, 0, 6);
            sp.Children.Add(_cmbMetadataPolicy);

            _chkTrimSilence = new CheckBox();
            _chkTrimSilence.Content = "Trim leading & trailing dead silence";
            _chkTrimSilence.IsChecked = false;
            sp.Children.Add(_chkTrimSilence);

            _chkLoudnessNorm = new CheckBox();
            _chkLoudnessNorm.Content = "Loudness Normalization (EBU R128 -16 LUFS)";
            _chkLoudnessNorm.IsChecked = false;
            sp.Children.Add(_chkLoudnessNorm);

            return WrapSidebarCard(sp);
        }

        private Border BuildOutputCard()
        {
            StackPanel sp = new StackPanel();
            sp.Children.Add(MakeSectionHeader("5. Output Destination & Safety"));

            _cmbOutputMode = new ComboBox();
            _cmbOutputMode.Items.Add("Separate Mirrored Folder (Originals Safe)");
            _cmbOutputMode.Items.Add("Next to Originals (_compressed)");
            _cmbOutputMode.Items.Add("Replace Originals (via Recycle Bin)");
            _cmbOutputMode.SelectedIndex = 0;
            _cmbOutputMode.Margin = new Thickness(0, 0, 0, 7);
            sp.Children.Add(_cmbOutputMode);

            _panelOutputFolder = new Grid();
            _panelOutputFolder.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _panelOutputFolder.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            _panelOutputFolder.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _txtOutputFolder = new TextBox();
            _txtOutputFolder.ToolTip = "Leave blank to auto-create <SourceFolder>_AudioForge";
            Grid.SetColumn(_txtOutputFolder, 0);
            _panelOutputFolder.Children.Add(_txtOutputFolder);

            Button btnBrowse = new Button();
            btnBrowse.Content = "Browse";
            btnBrowse.Click += OnBrowseOutputFolderClick;
            Grid.SetColumn(btnBrowse, 2);
            _panelOutputFolder.Children.Add(btnBrowse);
            _panelOutputFolder.Margin = new Thickness(0, 0, 0, 4);
            sp.Children.Add(_panelOutputFolder);

            _txtOutputHint = MakeSmallMuted("Auto-creates <Folder>_AudioForge when left blank.");
            _txtOutputHint.Margin = new Thickness(0, 0, 0, 6);
            sp.Children.Add(_txtOutputHint);

            _chkPreserveTimestamps = new CheckBox();
            _chkPreserveTimestamps.Content = "Preserve original Created / Modified dates";
            _chkPreserveTimestamps.IsChecked = true;
            sp.Children.Add(_chkPreserveTimestamps);

            _chkCrashSafeResume = new CheckBox();
            _chkCrashSafeResume.Content = "Crash-Safe Resume (.audioforge-resume.tsv)";
            _chkCrashSafeResume.IsChecked = true;
            sp.Children.Add(_chkCrashSafeResume);

            return WrapSidebarCard(sp);
        }

        private Button MakePlatformPill(string label, string valText, int unitIndex)
        {
            Button b = new Button();
            b.Style = (Style)Application.Current.FindResource("PillButton");
            b.Content = label;
            b.Margin = new Thickness(0, 0, 5, 5);
            b.Click += delegate
            {
                _cmbTargetMode.SelectedIndex = 1;
                _txtMaxFileVal.Text = valText;
                _cmbMaxFileUnit.SelectedIndex = unitIndex;
                RefreshTargetPreviews();
            };
            return b;
        }

        private void SetupCollectionView()
        {
            _itemsView = CollectionViewSource.GetDefaultView(_items);
            _itemsView.Filter = delegate(object obj)
            {
                QueueItem it = obj as QueueItem;
                if (it == null) return false;

                if (_activeFilter == "MP3" && it.Kind != SourceMediaKind.Mp3) return false;
                if (_activeFilter == "Other Audio" && it.Kind != SourceMediaKind.OtherAudio) return false;
                if (_activeFilter == "Video\u2192Aud" && it.Kind != SourceMediaKind.VideoExtract) return false;
                if (_activeFilter == "Done" && it.Status != ItemStatus.Done) return false;
                if (_activeFilter == "Skipped" && it.Status != ItemStatus.Skipped) return false;
                if (_activeFilter == "Failed" && it.Status != ItemStatus.Failed) return false;

                string q = _searchBox != null ? _searchBox.Text.Trim() : string.Empty;
                if (!string.IsNullOrEmpty(q))
                {
                    if (it.DisplayLocation.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) return false;
                }
                return true;
            };
        }

        private void WireEvents()
        {
            DragOver += delegate(object s, DragEventArgs e)
            {
                e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            Drop += delegate(object s, DragEventArgs e)
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    string[] paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                    if (paths != null && paths.Length > 0) AddPathsAsync(paths);
                }
            };

            _cmbOutputFormat.SelectionChanged += delegate { RefreshTargetPreviews(); };
            _cmbTargetMode.SelectionChanged += delegate { SyncTargetModePanels(); RefreshTargetPreviews(); };
            _sliderPercent.ValueChanged += delegate
            {
                if (_txtPercentValue != null) _txtPercentValue.Text = ((int)Math.Round(_sliderPercent.Value)) + "%";
                RefreshTargetPreviews();
            };
            _txtMaxFileVal.TextChanged += delegate { RefreshTargetPreviews(); };
            _cmbMaxFileUnit.SelectionChanged += delegate { RefreshTargetPreviews(); };
            _txtBatchBudgetVal.TextChanged += delegate { RefreshTargetPreviews(); };
            _cmbBatchBudgetUnit.SelectionChanged += delegate { RefreshTargetPreviews(); };
            _cmbQualityPreset.SelectionChanged += delegate { RefreshTargetPreviews(); };
            _txtCustomKbps.TextChanged += delegate { RefreshTargetPreviews(); };
            _cmbOutputMode.SelectionChanged += delegate { SyncOutputModePanels(); };

            _chkMultiTarget.Checked += delegate { SyncFanOutPanel(); RefreshTargetPreviews(); };
            _chkMultiTarget.Unchecked += delegate { SyncFanOutPanel(); RefreshTargetPreviews(); };

            for (int i = 0; i < _fanOutProfiles.Count; i++)
            {
                _fanOutProfiles[i].PropertyChanged += delegate { UpdateFanOutBadge(); RefreshTargetPreviews(); };
            }
        }

        private void BeginEngineProbe()
        {
            Task.Run(delegate
            {
                try
                {
                    AudioEngineCapabilities caps = FfmpegRuntime.ProbeAudioCapabilities();
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        _engineBadgeText.Text = caps.FriendlySummary;
                        _engineBadge.BorderBrush = Theme.Success;
                    }));
                }
                catch (Exception ex)
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        _engineBadgeText.Text = "FFmpeg Error: " + ex.Message;
                        _engineBadge.BorderBrush = Theme.Danger;
                    }));
                }
            });
        }

        private void SyncTargetModePanels()
        {
            int idx = _cmbTargetMode.SelectedIndex;
            _panelPercent.Visibility = idx == 0 ? Visibility.Visible : Visibility.Collapsed;
            _panelPerFile.Visibility = idx == 1 ? Visibility.Visible : Visibility.Collapsed;
            _panelBatchBudget.Visibility = idx == 2 ? Visibility.Visible : Visibility.Collapsed;
            _panelPreset.Visibility = idx == 3 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void SyncFanOutPanel()
        {
            bool on = _chkMultiTarget.IsChecked == true;
            _panelFanOutBody.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            UpdateFanOutBadge();
        }

        private void UpdateFanOutBadge()
        {
            if (_chkMultiTarget.IsChecked != true)
            {
                _txtFanOutCount.Text = "Single Target";
                _txtFanOutCount.Foreground = Theme.TextMuted;
                return;
            }
            int active = 0;
            for (int i = 0; i < _fanOutProfiles.Count; i++)
            {
                if (_fanOutProfiles[i].IsEnabled) active++;
            }
            _txtFanOutCount.Text = active + " active";
            _txtFanOutCount.Foreground = active > 0 ? Theme.Success : Theme.Warning;
        }

        private void SyncOutputModePanels()
        {
            int idx = _cmbOutputMode.SelectedIndex;
            _panelOutputFolder.Visibility = idx == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (idx == 0) _txtOutputHint.Text = "Mirrors subfolder structure safely without modifying originals.";
            else if (idx == 1) _txtOutputHint.Text = "Saves compressed audio next to original files.";
            else _txtOutputHint.Text = "Verifies output, moves original safely to Windows Recycle Bin.";
        }

        private BatchSettings CaptureSettings()
        {
            BatchSettings s = new BatchSettings();
            s.OutputFormat = (OutputAudioFormat)Math.Max(0, _cmbOutputFormat.SelectedIndex);
            s.Mode = (AudioTargetMode)Math.Max(0, _cmbTargetMode.SelectedIndex);
            s.TargetPercentage = (int)Math.Round(_sliderPercent.Value);

            double maxVal;
            if (!double.TryParse(_txtMaxFileVal.Text, NumberStyles.Any, CultureInfo.InvariantCulture, out maxVal) || maxVal <= 0) maxVal = 2.0;
            long maxUnit = _cmbMaxFileUnit.SelectedIndex == 0 ? 1024L : (1024L * 1024L);
            s.PerFileMaxBytes = Math.Max(8192L, (long)Math.Round(maxVal * maxUnit));

            double bbVal;
            if (!double.TryParse(_txtBatchBudgetVal.Text, NumberStyles.Any, CultureInfo.InvariantCulture, out bbVal) || bbVal <= 0) bbVal = 50.0;
            long bbUnit = _cmbBatchBudgetUnit.SelectedIndex == 0 ? (1024L * 1024L) : (1024L * 1024L * 1024L);
            s.TotalBatchBudgetBytes = Math.Max(65536L, (long)Math.Round(bbVal * bbUnit));

            s.QualityPreset = (AudioQualityPreset)Math.Max(0, _cmbQualityPreset.SelectedIndex);

            s.EnableMultiTargetFanOut = _chkMultiTarget.IsChecked == true;
            s.FanOutProfiles = new List<TargetProfile>();
            for (int i = 0; i < _fanOutProfiles.Count; i++)
            {
                s.FanOutProfiles.Add(_fanOutProfiles[i].Clone());
            }

            s.RateControl = (RateControlMode)Math.Max(0, _cmbRateControl.SelectedIndex);
            int customKbps;
            if (!int.TryParse(_txtCustomKbps.Text, out customKbps) || customKbps < 0) customKbps = 0;
            if (customKbps > 320) customKbps = 320;
            s.CustomBitrateKbps = customKbps;

            int[] srMap = new int[] { 0, 48000, 44100, 32000, 24000, 22050, 16000 };
            int srIdx = Math.Max(0, Math.Min(srMap.Length - 1, _cmbSampleRate.SelectedIndex));
            s.SampleRateHz = srMap[srIdx];

            int[] chMap = new int[] { 0, 2, 1 };
            int chIdx = Math.Max(0, Math.Min(chMap.Length - 1, _cmbChannels.SelectedIndex));
            s.Channels = chMap[chIdx];

            s.EnableSmartLowBitrate = _chkSmartLowBitrate.IsChecked == true;
            s.AntiInflationGuard = _chkAntiInflation.IsChecked == true;
            s.SkipIfAlreadyUnderTarget = _chkSkipUnderTarget.IsChecked == true;

            s.MetadataPolicy = (MetadataPolicy)Math.Max(0, _cmbMetadataPolicy.SelectedIndex);
            s.TrimSilence = _chkTrimSilence.IsChecked == true;
            s.LoudnessNormalize = _chkLoudnessNorm.IsChecked == true;

            s.OutputMode = (OutputDestinationMode)Math.Max(0, _cmbOutputMode.SelectedIndex);
            s.OutputRootFolder = (_txtOutputFolder.Text ?? string.Empty).Trim();
            s.PreserveTimestamps = _chkPreserveTimestamps.IsChecked == true;
            s.EnableCrashSafeResume = _chkCrashSafeResume.IsChecked == true;

            return s;
        }

        private void OnAddCurrentProfileClick(object sender, RoutedEventArgs e)
        {
            BatchSettings s = CaptureSettings();
            TargetProfile p = s.BuildPrimaryProfile();
            p.Id = Guid.NewGuid().ToString("N").Substring(0, 8);
            p.IsEnabled = true;
            p.PropertyChanged += delegate { UpdateFanOutBadge(); RefreshTargetPreviews(); };
            _fanOutProfiles.Add(p);
            UpdateFanOutBadge();
            RefreshTargetPreviews();
        }

        private void OnRemoveProfileClick(object sender, RoutedEventArgs e)
        {
            TargetProfile sel = _lstFanOutProfiles.SelectedItem as TargetProfile;
            if (sel != null)
            {
                _fanOutProfiles.Remove(sel);
                UpdateFanOutBadge();
                RefreshTargetPreviews();
            }
        }

        private void OnAddFilesClick(object sender, RoutedEventArgs e)
        {
            OpenFileDialog dlg = new OpenFileDialog();
            dlg.Title = "Select Audio or Video Files to Compress";
            dlg.Multiselect = true;
            dlg.Filter = "All Supported Audio & Video|*.mp3;*.wav;*.flac;*.m4a;*.aac;*.ogg;*.opus;*.wma;*.aiff;*.mp4;*.mkv;*.mov;*.avi;*.webm|MP3 Files|*.mp3|Audio Files|*.mp3;*.wav;*.flac;*.m4a;*.aac;*.ogg;*.opus;*.wma;*.aiff|Video Files (Extract Audio)|*.mp4;*.mkv;*.mov;*.avi;*.webm|All Files|*.*";
            if (dlg.ShowDialog(this) == true && dlg.FileNames.Length > 0)
            {
                AddPathsAsync(dlg.FileNames);
            }
        }

        private void OnAddFolderClick(object sender, RoutedEventArgs e)
        {
            using (System.Windows.Forms.FolderBrowserDialog fbd = new System.Windows.Forms.FolderBrowserDialog())
            {
                fbd.Description = "Select a folder containing MP3 / audio / video files (nested folders included)";
                if (fbd.ShowDialog() == System.Windows.Forms.DialogResult.OK && !string.IsNullOrEmpty(fbd.SelectedPath))
                {
                    AddPathsAsync(new string[] { fbd.SelectedPath });
                }
            }
        }

        private void OnBrowseOutputFolderClick(object sender, RoutedEventArgs e)
        {
            using (System.Windows.Forms.FolderBrowserDialog fbd = new System.Windows.Forms.FolderBrowserDialog())
            {
                fbd.Description = "Choose output root folder for compressed audio";
                if (fbd.ShowDialog() == System.Windows.Forms.DialogResult.OK && !string.IsNullOrEmpty(fbd.SelectedPath))
                {
                    _txtOutputFolder.Text = fbd.SelectedPath;
                }
            }
        }

        private void AddPathsAsync(string[] paths)
        {
            _txtProgressStats.Text = "Scanning files...";
            HashSet<string> snapshotKnown = new HashSet<string>(_knownPaths, StringComparer.OrdinalIgnoreCase);

            Task.Run(delegate
            {
                List<QueueItem> found = BatchCoordinator.ScanInputs(paths, snapshotKnown, null, CancellationToken.None);
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    for (int i = 0; i < found.Count; i++)
                    {
                        if (!_knownPaths.Contains(found[i].SourcePath))
                        {
                            _knownPaths.Add(found[i].SourcePath);
                            _items.Add(found[i]);
                        }
                    }
                    RefreshTargetPreviews();
                    UpdateQueueSummary();
                    _txtProgressStats.Text = string.Format("Added {0} file(s). Ready to compress.", found.Count);
                }));
            });
        }

        private void RefreshTargetPreviews()
        {
            if (_items.Count == 0) return;
            BatchSettings s = CaptureSettings();
            long totalOrig = 0;
            for (int i = 0; i < _items.Count; i++) totalOrig += _items[i].OriginalBytes;
            for (int i = 0; i < _items.Count; i++)
            {
                _items[i].TargetText = BatchCoordinator.DescribeTargetForItem(_items[i], s, totalOrig);
            }
        }

        private void UpdateQueueSummary()
        {
            long totalBytes = 0;
            for (int i = 0; i < _items.Count; i++) totalBytes += _items[i].OriginalBytes;
            _queueSummaryHeader.Text = string.Format("{0} files ({1})", _items.Count, QueueItem.FormatBytes(totalBytes));
            _dropPlaceholder.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnClearDoneClick(object sender, RoutedEventArgs e)
        {
            if (_isRunning) return;
            for (int i = _items.Count - 1; i >= 0; i--)
            {
                if (_items[i].Status == ItemStatus.Done || _items[i].Status == ItemStatus.Skipped)
                {
                    _knownPaths.Remove(_items[i].SourcePath);
                    _items.RemoveAt(i);
                }
            }
            UpdateQueueSummary();
        }

        private void OnClearAllClick(object sender, RoutedEventArgs e)
        {
            if (_isRunning) return;
            _items.Clear();
            _knownPaths.Clear();
            UpdateQueueSummary();
            _progressBar.Value = 0;
            _txtProgressStats.Text = "Queue cleared.";
        }

        private void OnSamplePreviewClick(object sender, RoutedEventArgs e)
        {
            if (_isRunning) return;
            if (_items.Count == 0)
            {
                MessageBox.Show(this, "Add at least one audio or video file to test A/B Audio Preview.", "AudioForge", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            QueueItem target = _queueList.SelectedItem as QueueItem;
            if (target == null) target = _items[0];

            BatchSettings settings = CaptureSettings();
            List<QueueItem> snapshot = new List<QueueItem>(_items);
            _btnPreview.IsEnabled = false;
            _txtProgressStats.Text = "Building A/B audio preview clip for " + target.FileName + "...";

            Task.Run(delegate
            {
                try
                {
                    SamplePreviewReport report = BatchCoordinator.RunSamplePreview(target, snapshot, settings, CancellationToken.None);
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        _btnPreview.IsEnabled = true;
                        _txtProgressStats.Text = "A/B Preview ready.";
                        try
                        {
                            PreviewDialog dlg = new PreviewDialog(report);
                            dlg.Owner = this;
                            dlg.ShowDialog();
                        }
                        finally
                        {
                            if (!string.IsNullOrEmpty(report.TempDir) && Directory.Exists(report.TempDir))
                            {
                                try { Directory.Delete(report.TempDir, true); } catch { }
                            }
                        }
                    }));
                }
                catch (Exception ex)
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        _btnPreview.IsEnabled = true;
                        _txtProgressStats.Text = "Preview failed.";
                        MessageBox.Show(this, "Preview failed: " + ex.Message, "AudioForge", MessageBoxButton.OK, MessageBoxImage.Error);
                    }));
                }
            });
        }

        private void OnStartBatchClick(object sender, RoutedEventArgs e)
        {
            if (_isRunning || _items.Count == 0) return;

            BatchSettings settings = CaptureSettings();
            if (settings.OutputMode == OutputDestinationMode.ReplaceOriginals && !settings.EnableMultiTargetFanOut)
            {
                MessageBoxResult warn = MessageBox.Show(
                    this,
                    "Replace Originals will verify each compressed audio file and send the original to the Windows Recycle Bin. Continue?",
                    "Confirm Replace Originals",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (warn != MessageBoxResult.Yes) return;
            }

            List<QueueItem> snapshot = new List<QueueItem>(_items);
            for (int i = 0; i < snapshot.Count; i++) snapshot[i].ResetForRun();

            _lastOutputFolderUsed = BatchCoordinator.ResolveOutputDirectory(snapshot[0], settings, string.Empty);
            if (!string.IsNullOrWhiteSpace(settings.OutputRootFolder))
            {
                _lastOutputFolderUsed = settings.OutputRootFolder;
            }

            _isRunning = true;
            _isPaused = false;
            _batchCts = new CancellationTokenSource();
            _pauseGate = new ManualResetEventSlim(true);
            _batchWatch = Stopwatch.StartNew();

            SetRunningControls(true);
            _progressBar.Value = 0;
            _txtProgressStats.Text = "Starting batch compression...";

            CancellationToken ct = _batchCts.Token;
            Task.Run(delegate
            {
                BatchRunSummary sum = BatchCoordinator.ExecuteBatch(
                    snapshot,
                    settings,
                    _pauseGate,
                    ct,
                    delegate(QueueItem updated, bool isFinal)
                    {
                        if (isFinal)
                        {
                            Dispatcher.BeginInvoke(new Action(delegate
                            {
                                if (_activeFilter != "All" && _itemsView != null) _itemsView.Refresh();
                            }));
                        }
                    },
                    delegate(int doneJobs, int totalJobs, long aggOrig, long aggOut)
                    {
                        Dispatcher.BeginInvoke(new Action(delegate
                        {
                            double pct = totalJobs > 0 ? (doneJobs * 100.0 / totalJobs) : 0.0;
                            _progressBar.Value = pct;
                            long savedBytes = Math.Max(0L, aggOrig - aggOut);
                            double savedPct = aggOrig > 0 ? (savedBytes * 100.0 / aggOrig) : 0.0;
                            double elapsed = _batchWatch != null ? _batchWatch.Elapsed.TotalSeconds : 0.0;
                            double eta = (doneJobs > 0 && doneJobs < totalJobs) ? (elapsed / doneJobs) * (totalJobs - doneJobs) : 0.0;
                            _txtProgressStats.Text = string.Format(
                                CultureInfo.InvariantCulture,
                                "{0}/{1} targets ({2:0}%)  \u2022  Saved {3} ({4:0.0}%)  \u2022  Elapsed {5}  \u2022  ETA {6}",
                                doneJobs, totalJobs, pct,
                                QueueItem.FormatBytes(savedBytes), savedPct,
                                QueueItem.FormatDuration(elapsed),
                                QueueItem.FormatDuration(eta));
                        }));
                    });

                Dispatcher.BeginInvoke(new Action(delegate
                {
                    _isRunning = false;
                    _isPaused = false;
                    SetRunningControls(false);
                    _progressBar.Value = sum.CancelledCount > 0 ? _progressBar.Value : 100.0;
                    long saved = Math.Max(0L, sum.TotalOriginalBytes - sum.TotalOutputBytes);
                    double savedPct = sum.TotalOriginalBytes > 0 ? (saved * 100.0 / sum.TotalOriginalBytes) : 0.0;
                    _txtProgressStats.Text = string.Format(
                        CultureInfo.InvariantCulture,
                        "Finished in {0}  \u2022  Done: {1}  Skipped: {2}  Failed: {3}  \u2022  Saved {4} ({5:0.0}%)",
                        QueueItem.FormatDuration(sum.ElapsedSeconds),
                        sum.SucceededCount, sum.SkippedCount, sum.FailedCount,
                        QueueItem.FormatBytes(saved), savedPct);
                    if (_itemsView != null) _itemsView.Refresh();
                }));
            });
        }

        private void OnPauseResumeClick(object sender, RoutedEventArgs e)
        {
            if (!_isRunning || _pauseGate == null) return;
            if (!_isPaused)
            {
                _isPaused = true;
                _pauseGate.Reset();
                FfmpegRuntime.SuspendActiveProcesses();
                _btnPause.Content = "Resume";
                _txtProgressStats.Text = "Paused (active FFmpeg processes suspended cleanly).";
            }
            else
            {
                _isPaused = false;
                FfmpegRuntime.ResumeActiveProcesses();
                _pauseGate.Set();
                _btnPause.Content = "Pause";
                _txtProgressStats.Text = "Resuming batch compression...";
            }
        }

        private void CancelBatch()
        {
            if (!_isRunning) return;
            if (_isPaused)
            {
                _isPaused = false;
                FfmpegRuntime.ResumeActiveProcesses();
                if (_pauseGate != null) _pauseGate.Set();
            }
            if (_batchCts != null) _batchCts.Cancel();
            FfmpegRuntime.KillAllActiveProcesses();
            _txtProgressStats.Text = "Cancelling batch...";
        }

        private void OnOpenOutputClick(object sender, RoutedEventArgs e)
        {
            string dir = _lastOutputFolderUsed;
            if (string.IsNullOrWhiteSpace(dir)) dir = (_txtOutputFolder.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(dir) && _items.Count > 0)
            {
                dir = BatchCoordinator.ResolveOutputDirectory(_items[0], CaptureSettings(), string.Empty);
            }
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                Process.Start("explorer.exe", "\"" + dir + "\"");
            }
            else
            {
                MessageBox.Show(this, "Run a batch or select an existing output folder first.", "AudioForge", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void SetRunningControls(bool running)
        {
            _btnStart.IsEnabled = !running;
            _btnPreview.IsEnabled = !running;
            _btnClearDone.IsEnabled = !running;
            _btnClearAll.IsEnabled = !running;
            _btnPause.IsEnabled = running;
            _btnCancel.IsEnabled = running;
        }

        private Button MakeFilterTab(string label, bool selected)
        {
            Button b = new Button();
            b.Content = label;
            b.Padding = new Thickness(9, 4, 9, 4);
            b.Margin = new Thickness(0, 0, 5, 0);
            b.FontSize = 11.5;
            if (selected)
            {
                b.Background = Theme.AccentSoft;
                b.BorderBrush = Theme.Primary;
                b.Foreground = Theme.TextPrimary;
            }
            b.Click += delegate
            {
                _activeFilter = label;
                HighlightFilterTab(b);
                if (_itemsView != null) _itemsView.Refresh();
            };
            return b;
        }

        private void HighlightFilterTab(Button active)
        {
            Button[] all = new Button[] { _tabAll, _tabMp3, _tabOtherAudio, _tabVideo, _tabDone, _tabSkipped, _tabFailed };
            for (int i = 0; i < all.Length; i++)
            {
                bool isSel = all[i] == active;
                all[i].Background = isSel ? Theme.AccentSoft : Theme.Elevated;
                all[i].BorderBrush = isSel ? Theme.Primary : Theme.Border;
                all[i].Foreground = isSel ? Theme.TextPrimary : Theme.TextSecondary;
            }
        }

        private static Button MakeIconButton(IconKind icon, string text, Brush iconBrush)
        {
            Button b = new Button();
            StackPanel sp = new StackPanel();
            sp.Orientation = Orientation.Horizontal;
            sp.Children.Add(Theme.CreateIcon(icon, 14, iconBrush));
            TextBlock tb = new TextBlock();
            tb.Text = text;
            tb.Margin = new Thickness(6, 0, 0, 0);
            tb.VerticalAlignment = VerticalAlignment.Center;
            sp.Children.Add(tb);
            b.Content = sp;
            return b;
        }

        private static Border WrapSidebarCard(UIElement child)
        {
            Border bd = new Border();
            bd.Background = Theme.Elevated;
            bd.BorderBrush = Theme.Border;
            bd.BorderThickness = new Thickness(1);
            bd.CornerRadius = new CornerRadius(8);
            bd.Padding = new Thickness(11, 10, 11, 10);
            bd.Margin = new Thickness(0, 0, 0, 10);
            bd.Child = child;
            return bd;
        }

        private static TextBlock MakeSectionHeader(string title)
        {
            TextBlock tb = new TextBlock();
            tb.Text = title;
            tb.FontSize = 12.2;
            tb.FontWeight = FontWeights.Bold;
            tb.Foreground = Theme.TextPrimary;
            tb.Margin = new Thickness(0, 0, 0, 7);
            return tb;
        }

        private static TextBlock MakeFieldLabel(string text)
        {
            TextBlock tb = new TextBlock();
            tb.Text = text;
            tb.FontSize = 11.2;
            tb.Foreground = Theme.TextSecondary;
            tb.Margin = new Thickness(0, 0, 0, 3);
            return tb;
        }

        private static TextBlock MakeSmallMuted(string text)
        {
            TextBlock tb = new TextBlock();
            tb.Text = text;
            tb.FontSize = 11;
            tb.Foreground = Theme.TextMuted;
            tb.TextWrapping = TextWrapping.Wrap;
            return tb;
        }

        private static GridViewColumn BuildTextColumn(string header, string bindingProp, double width, Brush fg, FontWeight fw)
        {
            GridViewColumn col = new GridViewColumn();
            col.Header = header;
            col.Width = width;
            DataTemplate dt = new DataTemplate();
            FrameworkElementFactory tb = new FrameworkElementFactory(typeof(TextBlock));
            tb.SetBinding(TextBlock.TextProperty, new Binding(bindingProp));
            tb.SetValue(TextBlock.ForegroundProperty, fg);
            tb.SetValue(TextBlock.FontWeightProperty, fw);
            tb.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            tb.SetValue(FrameworkElement.MarginProperty, new Thickness(4, 0, 4, 0));
            dt.VisualTree = tb;
            col.CellTemplate = dt;
            return col;
        }

        private static GridViewColumn BuildBoundBrushColumn(string header, string textProp, string brushProp, double width)
        {
            GridViewColumn col = new GridViewColumn();
            col.Header = header;
            col.Width = width;
            DataTemplate dt = new DataTemplate();
            FrameworkElementFactory tb = new FrameworkElementFactory(typeof(TextBlock));
            tb.SetBinding(TextBlock.TextProperty, new Binding(textProp));
            tb.SetBinding(TextBlock.ForegroundProperty, new Binding(brushProp));
            tb.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
            tb.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            tb.SetValue(FrameworkElement.MarginProperty, new Thickness(4, 0, 4, 0));
            dt.VisualTree = tb;
            col.CellTemplate = dt;
            return col;
        }

        private static GridViewColumn BuildBadgeColumn(string header, string textProp, string brushProp, double width)
        {
            GridViewColumn col = new GridViewColumn();
            col.Header = header;
            col.Width = width;
            DataTemplate dt = new DataTemplate();
            FrameworkElementFactory bd = new FrameworkElementFactory(typeof(Border));
            bd.SetValue(Border.BackgroundProperty, Theme.Bg);
            bd.SetBinding(Border.BorderBrushProperty, new Binding(brushProp));
            bd.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
            bd.SetValue(Border.PaddingProperty, new Thickness(5, 1, 5, 1));
            bd.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);

            FrameworkElementFactory tb = new FrameworkElementFactory(typeof(TextBlock));
            tb.SetBinding(TextBlock.TextProperty, new Binding(textProp));
            tb.SetBinding(TextBlock.ForegroundProperty, new Binding(brushProp));
            tb.SetValue(TextBlock.FontSizeProperty, 10.2);
            tb.SetValue(TextBlock.FontWeightProperty, FontWeights.Bold);
            bd.AppendChild(tb);
            dt.VisualTree = bd;
            col.CellTemplate = dt;
            return col;
        }

        public void PopulateShowcaseDemoState()
        {
            _engineBadgeText.Text = "Offline: MP3 \u2022 Opus \u2022 AAC \u2022 OGG";
            _engineBadge.BorderBrush = Theme.Success;
            _cmbTargetMode.SelectedIndex = 1;
            _txtMaxFileVal.Text = "9.8";
            _cmbMaxFileUnit.SelectedIndex = 1;
            _chkMultiTarget.IsChecked = true;
            SyncTargetModePanels();
            SyncFanOutPanel();

            QueueItem q1 = new QueueItem("C:\\Audio\\Podcast\\Episode_42_Master.wav", "C:\\Audio", "Podcast", SourceMediaKind.OtherAudio, 84500000L, 1L);
            q1.DurationText = "14:22";
            q1.TargetText = "Fan-Out (2 targets)";
            q1.Status = ItemStatus.Done;
            q1.StatusText = "Done";
            q1.StatusBrush = Theme.Success;
            q1.OutputSummary = "2 targets exported";
            q1.OutputSizeText = "18.4 MB";
            q1.SavingsText = "-89.1%";
            q1.SavingsBrush = Theme.Success;

            QueueItem q2 = new QueueItem("C:\\Audio\\Albums\\Midnight_Synth_320k.mp3", "C:\\Audio", "Albums", SourceMediaKind.Mp3, 14200000L, 1L);
            q2.DurationText = "4:18";
            q2.TargetText = "Fan-Out (2 targets)";
            q2.Status = ItemStatus.Done;
            q2.StatusText = "Done";
            q2.StatusBrush = Theme.Success;
            q2.OutputSummary = "2 targets exported";
            q2.OutputSizeText = "6.8 MB";
            q2.SavingsText = "-76.1%";
            q2.SavingsBrush = Theme.Success;

            QueueItem q3 = new QueueItem("C:\\Audio\\Lectures\\Week07_Recording.mp4", "C:\\Audio", "Lectures", SourceMediaKind.VideoExtract, 128000000L, 1L);
            q3.DurationText = "42:10";
            q3.TargetText = "Fan-Out (2 targets)";
            q3.Status = ItemStatus.Processing;
            q3.StatusText = "Target 2/2 (64%)";
            q3.StatusBrush = Theme.Primary;
            q3.OutputSummary = "MP3 32k Mono \u2022 22kHz";

            QueueItem q4 = new QueueItem("C:\\Audio\\VoiceNotes\\Memo_09.mp3", "C:\\Audio", "VoiceNotes", SourceMediaKind.Mp3, 380000L, 1L);
            q4.DurationText = "1:04";
            q4.TargetText = "MP3 \u2264 9.8 MB";
            q4.Status = ItemStatus.Skipped;
            q4.StatusText = "Skipped";
            q4.StatusBrush = Theme.Warning;
            q4.OutputSummary = "Skipped (Anti-Inflation)";
            q4.OutputSizeText = "380 KB";
            q4.SavingsText = "0.0%";

            _items.Add(q1);
            _items.Add(q2);
            _items.Add(q3);
            _items.Add(q4);
            UpdateQueueSummary();
            _progressBar.Value = 74;
            _txtProgressStats.Text = "6/8 targets (75%)  \u2022  Saved 192.4 MB (84.2%)  \u2022  Elapsed 0:04  \u2022  ETA 0:01";
        }
    }
}
