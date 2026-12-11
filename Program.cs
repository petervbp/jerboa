using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using Jerboa.Audio;
using Jerboa.Ui;

namespace Jerboa;

internal static class Program
{
    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--selftest")
        {
            AttachConsole(-1);
            return SelfTest(args.Length > 1 && int.TryParse(args[1], out var s) ? s : 10,
                            args.Length > 2 ? args[2] : null);
        }

        if (args.Length > 0 && args[0] == "--videotest")
        {
            AttachConsole(-1);
            return VideoTest(
                args.Length > 1 && int.TryParse(args[1], out var vs) ? vs : 10,
                args.Length > 2 ? args[2] : null);
        }

        if (args.Length > 0 && args[0] == "--devices")
        {
            AttachConsole(-1);
            return DeviceTest(args.Length > 1 && int.TryParse(args[1], out var d) ? d : 10,
                              args.Length > 2 ? args[2] : null);
        }

        if (args.Length > 1 && args[0] == "--screenshot")
        {
            ApplicationConfiguration.Initialize();
            return Screenshot(args[1], args.Length > 2 ? args[2] : null);
        }

        bool minimized = args.Contains("--minimized");

        if (!SingleInstance.Claim())
        {
            // Already running: bring that window forward rather than opening a second recorder.
            if (!minimized) SingleInstance.AskRunningInstanceToShow();
            return 0;
        }

        try
        {
            ApplicationConfiguration.Initialize();
            Application.Run(new MainForm(startHidden: minimized));
        }
        finally
        {
            SingleInstance.Release();
        }
        return 0;
    }

    /// <summary>
    /// Captures a window (or the main screen) without any interface and reports what it
    /// cost — how many frames the compositor offered, and how much time was spent getting
    /// each one out of video memory. That read-back is the price of the whole feature, so
    /// it gets measured before anything is built on top of it.
    /// </summary>
    private static int VideoTest(int seconds, string? windowTitle)
    {
        using var capture = new Video.WindowCapture();
        Windows.Graphics.Capture.GraphicsCaptureItem item;

        if (windowTitle == null)
        {
            Console.WriteLine("source     : primary monitor");
            item = Video.Interop.CreateItemForMonitor(Video.WindowList.PrimaryMonitor());
        }
        else
        {
            var (handle, title) = Video.WindowList.FindByTitle(windowTitle);
            if (handle == IntPtr.Zero)
            {
                Console.WriteLine($"no visible window matching \"{windowTitle}\"");
                return 1;
            }
            Console.WriteLine($"source     : {title}");
            item = Video.Interop.CreateItemForWindow(handle);
        }

        if (!Video.Ffmpeg.IsAvailable)
        {
            Console.WriteLine("ffmpeg was not found on PATH; video cannot be encoded.");
            return 1;
        }

        var folder = Path.Combine(Path.GetTempPath(), "jerboa-selftest");
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, "videotest.mp4");

        using var writer = new Video.VideoWriter(target, item.Size.Width, item.Size.Height);
        capture.MinimumInterval = TimeSpan.FromSeconds(0.9 / Video.VideoWriter.FramesPerSecond);
        capture.FrameReceived = (in Video.CapturedFrame frame) => writer.Accept(frame);
        capture.Closed += () => Console.WriteLine("  source closed");

        var cpuBefore = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        capture.Start(item);
        writer.Start();

        // Pause through the middle third, exactly as the audio self-test does.
        int pauseFrom = seconds / 3;
        int pauseTo = seconds * 2 / 3;

        for (int second = 0; second < seconds; second++)
        {
            if (second == pauseFrom) { writer.Pause(); Console.WriteLine("  -- paused --"); }
            if (second == pauseTo) { writer.Resume(); Console.WriteLine("  -- resumed --"); }
            Thread.Sleep(1000);
            Console.WriteLine($"  {clock.Elapsed:mm\\:ss}  received {capture.FramesReceived,4}  " +
                              $"written {writer.FramesWritten,4}  {capture.ContentSize.Width}x{capture.ContentSize.Height}");
        }

        capture.Stop();
        writer.Stop();
        var cpu = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime - cpuBefore;

        double elapsed = clock.Elapsed.TotalSeconds;
        double recorded = elapsed - (pauseTo - pauseFrom);
        long bytes = File.Exists(target) ? new FileInfo(target).Length : 0;

        Console.WriteLine($"source     : {capture.ContentSize.Width}x{capture.ContentSize.Height}");
        Console.WriteLine($"offered    : {capture.FramesReceived + capture.FramesSkipped} frames, " +
                          $"{capture.FramesSkipped} skipped before read-back, {capture.FramesDropped} unreadable");
        Console.WriteLine($"read back  : {capture.FramesReceived} frames " +
                          $"({capture.FramesReceived / elapsed:F1} per second)");
        if (writer.FramesAccepted == 0)
            Console.WriteLine("warning    : no picture at all - a minimised window cannot be captured");
        Console.WriteLine($"written    : {writer.FramesWritten} frames, expected about " +
                          $"{recorded * Video.VideoWriter.FramesPerSecond:F0} for {recorded:F0} s of recording");
        Console.WriteLine($"file       : {bytes / 1024} KB  ({bytes / 1024.0 / 1024.0 / recorded * 3600:F0} MB per hour)");
        Console.WriteLine($"cpu        : {cpu.TotalSeconds / elapsed * 100:F0}% of one core");
        if (writer.Failure != null) Console.WriteLine($"failure    : {writer.Failure}");
        Console.WriteLine($"path       : {target}");

        return bytes > 1024 ? 0 : 1;
    }

    /// <summary>
    /// Lists every active endpoint and watches its level, which is what the device picker
    /// shows in bars. It answers the one question the picker rests on: does Windows report
    /// a usable level for a device Jerboa has not opened itself — including the one some
    /// other program is holding?
    /// </summary>
    private static int DeviceTest(int seconds, string? reportPath)
    {
        using var meters = new DeviceMeters();
        var report = new System.Text.StringBuilder();

        // A window application has no console of its own, and the one it borrows is gone by
        // the time a shell could read it. Everything is collected and written out at the end.
        void Line(string text = "") => report.AppendLine(text);

        var defaultPlayback = Devices.Resolve(null, DataFlow.Render);
        var defaultMicrophone = Devices.Resolve(null, DataFlow.Capture);
        Line($"default playback   : {defaultPlayback?.FriendlyName ?? "none"}");
        Line($"default microphone : {defaultMicrophone?.FriendlyName ?? "none"}");
        Line();

        int width = meters.Playback.Concat(meters.Microphones)
            .Select(m => m.Name.Length).DefaultIfEmpty(20).Max();
        width = Math.Min(width, 52);

        // Peak is a momentary value, so a single reading mostly catches the gaps between
        // sounds. What matters for the picker is whether anything came through at all.
        var loudest = new Dictionary<DeviceMeter, float>();
        foreach (var meter in meters.Playback.Concat(meters.Microphones)) loudest[meter] = 0f;

        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            foreach (var meter in loudest.Keys.ToList())
                loudest[meter] = Math.Max(loudest[meter], meter.Peak);
            Thread.Sleep(50);
        }

        void Report(string heading, IReadOnlyList<DeviceMeter> group)
        {
            Line($"{heading}{new string(' ', Math.Max(1, width - heading.Length))}  now    peak");
            foreach (var meter in group)
            {
                string name = meter.Name.Length <= width ? meter.Name : meter.Name[..(width - 1)] + "…";
                Line($"  {name.PadRight(width)}{meter.Peak,6:F3}  {loudest[meter],6:F3}" +
                     (loudest[meter] > 0.004f ? "  <-- sound here" : ""));
            }
            Line();
        }

        Report("Playback", meters.Playback);
        Report("Microphones", meters.Microphones);

        Line($"watched for {seconds} s. A device at 0.000 is one nothing is using right now;");
        Line("that is not the same as a device that does not work.");

        Console.Write(report.ToString());
        if (reportPath != null)
        {
            try { File.WriteAllText(reportPath, report.ToString()); }
            catch (Exception ex) { Console.WriteLine("could not write the report: " + ex.Message); }
        }
        return 0;
    }

    /// <summary>Renders each layout state to a PNG, so the window can be checked without opening it.</summary>
    private static int Screenshot(string prefix, string? videoTitle = null)
    {
        var form = new MainForm();
        form.PlaceForCapture();
        form.Show();

        Capture(form, prefix + "-idle.png");
        form.PreviewNotice();
        Capture(form, prefix + "-stored.png");
        form.PreviewSettings();
        Capture(form, prefix + "-settings.png");

        if (videoTitle != null)
        {
            var (handle, _) = Video.WindowList.FindByTitle(videoTitle);
            if (handle != IntPtr.Zero)
            {
                form.PreviewVideoSource(Video.Interop.CreateItemForWindow(handle));
                Capture(form, prefix + "-video.png");
            }
        }

        form.PreviewRecording(0.0);
        Capture(form, prefix + "-recording-dim.png");
        form.PreviewRecording(1.0);
        Capture(form, prefix + "-recording-full.png");
        form.PreviewSilenceWarning();
        Capture(form, prefix + "-silence.png");

        // The picker is a window of its own, so it is photographed on its own.
        using (var meters = new DeviceMeters())
        using (var picker = new Ui.DevicePicker(meters, null, null,
                   "Nothing is being recorded",
                   "The microphone is delivering silence, and sound is playing on Kopfhörer (SPACE MAX)."))
        {
            picker.StartPosition = FormStartPosition.Manual;
            picker.Location = new Point(60, 60);
            picker.TopMost = true;
            picker.Show();
            Capture(picker, prefix + "-devices.png");
            picker.Close();
        }

        form.ForceClose();
        return 0;
    }

    private static void Capture(Form form, string path)
    {
        // Twice: the first round settles the layout, the second lets the window repaint
        // at its new size. One round captures a state that was already on its way out.
        Application.DoEvents();
        form.Refresh();
        Application.DoEvents();
        Thread.Sleep(120);
        Application.DoEvents();

        using var bitmap = new Bitmap(form.Width, form.Height);
        using (var canvas = Graphics.FromImage(bitmap))
            canvas.CopyFromScreen(form.Location, Point.Empty, bitmap.Size);
        bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }

    /// <summary>Records for a few seconds without any UI, to verify the audio path end to end.</summary>
    private static int SelfTest(int seconds, string? videoTitle = null)
    {
        var folder = Path.Combine(Path.GetTempPath(), "jerboa-selftest");
        var session = new RecordingSession();
        session.Warning += m => Console.WriteLine("  warning: " + m);
        session.DeviceLost += m => Console.WriteLine("  device lost: " + m);

        var playback = Devices.Resolve(null, DataFlow.Render);
        var microphone = Devices.Resolve(null, DataFlow.Capture);
        Console.WriteLine($"playback   : {playback?.FriendlyName ?? "none"}");
        Console.WriteLine($"microphone : {microphone?.FriendlyName ?? "none"}");

        try
        {
            Windows.Graphics.Capture.GraphicsCaptureItem? source = null;
            if (videoTitle != null)
            {
                var (handle, title) = Video.WindowList.FindByTitle(videoTitle);
                if (handle == IntPtr.Zero)
                {
                    Console.WriteLine($"no visible window matching \"{videoTitle}\"");
                    return 1;
                }
                Console.WriteLine($"video      : {title}");
                source = Video.Interop.CreateItemForWindow(handle);
            }

            session.Start(playback, microphone, folder, DateTime.Now, source);
        }
        catch (Exception ex)
        {
            Console.WriteLine("start failed: " + ex.Message);
            return 1;
        }

        // Pause through the middle third, so the cut-out behaviour is exercised too.
        int pauseFrom = seconds / 3;
        int pauseTo = seconds * 2 / 3;

        for (int i = 0; i < seconds; i++)
        {
            if (i == pauseFrom) { session.Pause(); Console.WriteLine("  -- paused --"); }
            if (i == pauseTo) { session.Resume(); Console.WriteLine("  -- resumed --"); }
            Thread.Sleep(1000);
            Console.WriteLine($"  {session.Duration:mm\\:ss}  mic {session.MicrophonePeak:F3}  system {session.SystemPeak:F3}  " +
                              $"silent for {session.SilenceDuration.TotalSeconds:F1} s  " +
                              $"empty: mic {session.MicrophoneDeadFor.TotalSeconds:F1} s / " +
                              $"system {session.SystemDeadFor.TotalSeconds:F1} s");
        }

        var result = session.Stop();
        var info = new FileInfo(result.FilePath);

        Console.WriteLine($"file    : {result.FilePath}");
        Console.WriteLine($"size    : {info.Length / 1024} KB");
        Console.WriteLine($"expected: {seconds - (seconds * 2 / 3 - seconds / 3)} s recorded of {seconds} s wall clock");
        Console.WriteLine($"actual  : {result.Duration.TotalSeconds:F1} s");
        Console.WriteLine($"drift   : {session.LastDriftReport}");
        if (result.Problem != null) Console.WriteLine($"problem : {result.Problem}");
        session.Dispose();

        return info.Length > 1024 ? 0 : 1;
    }
}
