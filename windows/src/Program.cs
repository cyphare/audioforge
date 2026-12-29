using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AudioForge
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            AppDomain.CurrentDomain.ProcessExit += delegate
            {
                FfmpegRuntime.KillAllActiveProcesses();
            };

            if (args != null && args.Length >= 2 && string.Equals(args[0], "--selftest", StringComparison.OrdinalIgnoreCase))
            {
                return SelfTestRunner.Run(args[1]);
            }

            if (args != null && args.Length >= 2 && string.Equals(args[0], "--capture-docs", StringComparison.OrdinalIgnoreCase))
            {
                return CaptureDocsScreenshots(args[1]);
            }

            Application app = new Application();
            app.ShutdownMode = ShutdownMode.OnMainWindowClose;
            Theme.ApplyDarkTheme(app);
            app.Exit += delegate
            {
                FfmpegRuntime.KillAllActiveProcesses();
            };

            MainWindow window = new MainWindow(args);
            app.MainWindow = window;
            app.Run(window);
            return 0;
        }

        private static int CaptureDocsScreenshots(string docsDir)
        {
            try
            {
                string shotsDir = Path.Combine(docsDir, "screenshots");
                if (!Directory.Exists(shotsDir)) Directory.CreateDirectory(shotsDir);

                Application app = new Application();
                Theme.ApplyDarkTheme(app);

                MainWindow mainWin = new MainWindow(null);
                mainWin.PopulateShowcaseDemoState();
                UIElement mainContent = mainWin.Content as UIElement;
                mainWin.Content = null;
                RenderElementToPng(mainContent, 1220, 720, Path.Combine(shotsDir, "studio-main.png"));

                // 2. Capture Before / After A/B Audio Sample Preview Dialog
                SamplePreviewReport demoReport = BuildShowcasePreviewReport();
                PreviewDialog prevDlg = new PreviewDialog(demoReport);
                UIElement prevContent = prevDlg.Content as UIElement;
                prevDlg.Content = null;
                Border prevHost = new Border();
                prevHost.Width = 900;
                prevHost.Height = 580;
                prevHost.Background = Theme.Bg;
                prevHost.Child = prevContent;
                prevHost.Measure(new System.Windows.Size(900, 580));
                prevHost.Arrange(new Rect(0, 0, 900, 580));
                prevHost.UpdateLayout();
                prevDlg.ForceRenderWaveformsForCapture(398, 224);
                prevHost.UpdateLayout();
                RenderBorderToPng(prevHost, 900, 580, Path.Combine(shotsDir, "ab-preview.png"));
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("CaptureDocsScreenshots failed: " + ex.ToString());
                return 1;
            }
        }

        private static SamplePreviewReport BuildShowcasePreviewReport()
        {
            QueueItem q = new QueueItem("C:\\Audio\\Albums\\Midnight_Synth_320k.mp3", "C:\\Audio", "Albums", SourceMediaKind.Mp3, 14200000L, 1L);
            AudioProbeInfo probe = new AudioProbeInfo();
            probe.DurationSeconds = 258.0;
            probe.AudioCodec = "mp3";
            probe.BitrateKbps = 320;
            probe.SampleRateHz = 44100;
            probe.Channels = 2;
            probe.HasAudioStream = true;
            probe.HasAttachedCoverArt = true;

            EncodingPlan plan = new EncodingPlan();
            plan.OutputFormat = OutputAudioFormat.Mp3;
            plan.CodecName = "libmp3lame";
            plan.OutputExtension = ".mp3";
            plan.BitrateKbps = 96;
            plan.UseAbr = true;
            plan.SampleRateHz = 44100;
            plan.Channels = 2;
            plan.SummaryLabel = "MP3 96k ABR \u2022 44.1kHz Stereo";

            float[] beforePeaks = new float[120];
            float[] afterPeaks = new float[120];
            for (int i = 0; i < 120; i++)
            {
                double t = i / 120.0;
                double env = 0.25 + 0.65 * Math.Abs(Math.Sin(t * Math.PI * 5.2)) * (0.55 + 0.45 * Math.Cos(t * Math.PI * 19.0));
                double beat = (i % 7 == 0) ? 0.92 : env;
                float v = (float)Math.Max(0.08, Math.Min(0.96, beat));
                beforePeaks[i] = v;
                afterPeaks[i] = (float)Math.Max(0.08, Math.Min(0.94, v * 0.97));
            }

            SamplePreviewReport r = new SamplePreviewReport();
            r.SourceItem = q;
            r.Probe = probe;
            r.Plan = plan;
            r.ClipStartSeconds = 15.0;
            r.ClipDurationSeconds = 20.0;
            r.BeforePeaks = beforePeaks;
            r.AfterPeaks = afterPeaks;
            r.ProjectedTrackOutputBytes = 3120000L;
            r.ProjectedBatchOutputBytes = 47800000L;
            r.ProjectedBatchSeconds = 11.0;
            r.TotalBatchCount = 18;
            r.TotalBatchOriginalBytes = 216560000L;
            r.ActiveProfileCount = 1;
            return r;
        }

        private static void RenderElementToPng(UIElement content, int width, int height, string outPath)
        {
            Border host = new Border();
            host.Width = width;
            host.Height = height;
            host.Background = Theme.Bg;
            host.Child = content;

            host.Measure(new System.Windows.Size(width, height));
            host.Arrange(new Rect(0, 0, width, height));
            host.UpdateLayout();
            RenderBorderToPng(host, width, height, outPath);
        }

        private static void RenderBorderToPng(Border host, int width, int height, string outPath)
        {
            RenderTargetBitmap rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(host);

            PngBitmapEncoder enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (FileStream fs = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                enc.Save(fs);
            }
        }
    }
}
