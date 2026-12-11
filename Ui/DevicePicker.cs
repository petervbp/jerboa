using Jerboa.Audio;
using NAudio.CoreAudioApi;

namespace Jerboa.Ui;

/// <summary>
/// The device list with the one thing the settings panel cannot tell you: where sound is
/// actually moving. Four entries of the same headset look alike in a dropdown; here the one
/// the meeting is using is the one whose bar moves.
///
/// It opens by itself when a recording is taking in nothing at all, which is the moment the
/// answer is needed, and it can be dismissed without changing anything.
/// </summary>
internal sealed class DevicePicker : Form
{
    private static readonly Color Ink = Color.FromArgb(32, 32, 30);
    private static readonly Color Muted = Color.FromArgb(112, 112, 110);
    private static readonly Color PauseAmber = Color.FromArgb(133, 79, 11);
    private static readonly Color WarnBack = Color.FromArgb(252, 240, 219);

    private readonly DeviceMeters _meters;
    private readonly List<Row> _rows = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 100 };
    private readonly ToolTip _tips = new();

    /// <summary>How much room a device name gets, and how long the bar beside it is. Both are
    /// counted in line heights rather than pixels, so 150% display scaling grows them with
    /// the text instead of leaving a stub beside it.</summary>
    private int NameWidth => Font.Height * 22;
    private int BarWidth => Font.Height * 5;

    public string PlaybackId { get; private set; } = AudioDevice.DefaultId;
    public string MicrophoneId { get; private set; } = AudioDevice.DefaultId;

    private enum DeviceFlow { Playback, Microphone }

    private sealed class Row
    {
        public required string Id { get; init; }
        public required DeviceFlow Flow { get; init; }
        public required RadioButton Button { get; init; }
        public required LevelMeter Bar { get; init; }

        /// <summary>Null for a device that no longer exists; its bar then simply stays empty.</summary>
        public DeviceMeter? Meter { get; init; }
    }

    public DevicePicker(DeviceMeters meters, string? playbackId, string? microphoneId,
                        string headline, string explanation)
    {
        _meters = meters;

        Text = "Jerboa — audio devices";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.White;
        ForeColor = Ink;
        Font = new Font("Segoe UI", 9f);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var root = Column();
        root.Padding = new Padding(14);

        root.Controls.Add(BuildBanner(headline, explanation));

        // Said plainly, because the bars invite the opposite reading: a device at rest is not
        // a broken one. What they find is where sound is moving — which is where the meeting is.
        root.Controls.Add(new Label
        {
            Text = "The bars show where sound is moving right now.\nA device at rest may still work.",
            ForeColor = Muted,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 0, 0, 14)
        });

        root.Controls.Add(BuildGroup("System audio", DeviceFlow.Playback, playbackId));
        root.Controls.Add(BuildGroup("Microphone", DeviceFlow.Microphone, microphoneId));
        root.Controls.Add(BuildButtons());

        Controls.Add(root);

        _timer.Tick += (_, _) => { foreach (var row in _rows) row.Bar.Value = row.Meter?.Peak ?? 0f; };
        _timer.Start();
    }

    /// <summary>A stack of rows, each as tall as it needs to be — the same scaffolding the
    /// main window uses, and for the same reason: nothing here states a height.</summary>
    private static TableLayoutPanel Column() => new()
    {
        ColumnCount = 1,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        Dock = DockStyle.Fill,
        Margin = Padding.Empty
    };

    private Control BuildBanner(string headline, string explanation)
    {
        var banner = Column();
        banner.BackColor = WarnBack;
        banner.Padding = new Padding(10, 8, 10, 9);
        banner.Margin = new Padding(0, 0, 0, 12);

        banner.Controls.Add(new Label
        {
            Text = headline,
            ForeColor = PauseAmber,
            Font = new Font(Font, FontStyle.Bold),
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 0, 0, 4)
        });

        banner.Controls.Add(new Label
        {
            Text = explanation,
            ForeColor = PauseAmber,
            AutoSize = true,
            // The explanation names a device, so it can run long; it wraps rather than
            // stretching the dialog to the width of a Bluetooth endpoint's full name.
            MaximumSize = new Size(NameWidth + BarWidth, 0),
            Anchor = AnchorStyles.Left,
            Margin = Padding.Empty
        });

        return banner;
    }

    private Control BuildGroup(string caption, DeviceFlow flow, string? selectedId)
    {
        var group = Column();
        group.Margin = new Padding(0, 0, 0, 12);

        group.Controls.Add(new Label
        {
            Text = caption,
            ForeColor = Muted,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 0, 0, 2)
        });

        // The radio buttons group by their container, so each direction gets a panel of its
        // own; otherwise picking a microphone would clear the playback choice.
        var list = new TableLayoutPanel
        {
            ColumnCount = 2,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty
        };
        list.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, NameWidth));
        list.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var devices = flow == DeviceFlow.Playback ? _meters.Playback : _meters.Microphones;
        var defaultDevice = Devices.Resolve(null, flow == DeviceFlow.Playback ? DataFlow.Render : DataFlow.Capture);
        string defaultName = defaultDevice?.FriendlyName ?? "none";

        // "Default" first, saying out loud which device that currently is — the whole trouble
        // starts with nobody knowing which one Windows means by it.
        AddRow(list, flow, AudioDevice.DefaultId, $"Default — {defaultName}", defaultName,
               devices.FirstOrDefault(m => m.Id == defaultDevice?.ID),
               string.IsNullOrEmpty(selectedId) || selectedId == AudioDevice.DefaultId);

        foreach (var meter in devices)
            AddRow(list, flow, meter.Id, meter.Name, meter.Name, meter, meter.Id == selectedId);

        group.Controls.Add(list);
        return group;
    }

    private void AddRow(TableLayoutPanel list, DeviceFlow flow, string id, string label, string fullName,
                        DeviceMeter? meter, bool selected)
    {
        int row = list.RowStyles.Count;
        list.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var button = new RadioButton
        {
            Text = Fit(label, NameWidth - Font.Height * 2),
            AutoSize = false,
            Checked = selected,
            Dock = DockStyle.Fill,
            Height = Font.Height + 8,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding(2, 1, 10, 1)
        };
        _tips.SetToolTip(button, fullName);

        var bar = new LevelMeter
        {
            Width = BarWidth,
            Anchor = AnchorStyles.None,
            Margin = new Padding(0, 6, 0, 6)
        };

        list.Controls.Add(button, 0, row);
        list.Controls.Add(bar, 1, row);
        _rows.Add(new Row { Id = id, Flow = flow, Button = button, Bar = bar, Meter = meter });
    }

    /// <summary>
    /// Device names run long — "Freisprechtelefon mit Echoausschaltung (SPACE MAX)" — and a
    /// dialog as wide as the longest of them is unreadable. Where it has to be cut is measured
    /// rather than counted in characters, because the same name is wider at 150% scaling.
    /// The whole of it stays available in the tooltip.
    /// </summary>
    private string Fit(string name, int pixels)
    {
        if (TextRenderer.MeasureText(name, Font).Width <= pixels) return name;

        for (int length = name.Length - 1; length > 6; length--)
        {
            var candidate = name[..length].TrimEnd() + "…";
            if (TextRenderer.MeasureText(candidate, Font).Width <= pixels) return candidate;
        }
        return name[..6] + "…";
    }

    private Control BuildButtons()
    {
        var buttons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 2, 0, 0),
            WrapContents = false
        };

        var use = new Button
        {
            Text = "Use these devices",
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlatStyle = FlatStyle.System,
            Margin = new Padding(6, 0, 0, 0)
        };
        use.Click += (_, _) =>
        {
            PlaybackId = Chosen(DeviceFlow.Playback);
            MicrophoneId = Chosen(DeviceFlow.Microphone);
            DialogResult = DialogResult.OK;
            Close();
        };

        var leave = new Button
        {
            Text = "Leave it",
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlatStyle = FlatStyle.System,
            Margin = Padding.Empty
        };
        leave.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };

        AcceptButton = use;
        CancelButton = leave;

        buttons.Controls.Add(use);
        buttons.Controls.Add(leave);
        return buttons;
    }

    private string Chosen(DeviceFlow flow) =>
        _rows.FirstOrDefault(r => r.Flow == flow && r.Button.Checked)?.Id ?? AudioDevice.DefaultId;

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _timer.Stop();
        _timer.Dispose();
        base.OnFormClosed(e);
    }
}
