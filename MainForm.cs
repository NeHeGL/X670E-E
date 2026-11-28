using System.Drawing.Drawing2D;
using System.Reflection;

namespace X670E_E;

public partial class MainForm : Form
{
    // Fractional (x, y) position of each M.2 connector on the board image,
    // measured directly against the manual's own PCB diagram (p. xii).
    private static readonly Dictionary<int, (float X, float Y)> SlotAnchors = new()
    {
        [1] = (0.595f, 0.537f),
        [4] = (0.626f, 0.783f),
        [3] = (0.580f, 0.863f),
        [2] = (0.626f, 0.863f),
    };

    // All four slots lie horizontally on this board. SlotAnchors marks each
    // connector's position; the drive body extends outward from there toward
    // that slot's screw-hole row, per the manual's own PCB diagram (p. xii).
    // Direction: +1 = extends rightward from the connector, -1 = leftward.
    private static readonly Dictionary<int, int> SlotDirection = new()
    {
        [1] = -1,
        [2] = 1,
        [3] = -1,
        [4] = 1,
    };

    // Length/width measured against the board image: connector-to-farthest-screw-hole
    // distance and the mounting rect's height, in board-image pixels (pre-DisplayScale).
    private static readonly Dictionary<int, (float Length, float Width)> SlotDriveSize = new()
    {
        [1] = (235f, 53f),
        [2] = (215f, 53f),
        [3] = (225f, 53f),
        [4] = (215f, 53f),
    };

    // Fine-tuning nudge (display pixels) for the slot number when a slot is empty
    // (populated slots center their number on the connector strip instead, so
    // this doesn't apply to them).
    private static readonly Dictionary<int, float> EmptyNumberOffsetX = new()
    {
        [1] = 8f,
        [2] = -6f,
        [3] = 8f,
        [4] = -6f,
    };

    // CPU socket badge: covers the "SOCKET AM5" text with the actual CPU model.
    // Measured against the board image (fraction of image width/height for the
    // center, size in board-image pixels pre-DisplayScale).
    private static readonly (float X, float Y) CpuAnchor = (339.86f / 655f, 253.0f / 805f);
    private const float CpuBadgeWidth = 97.0f;
    private const float CpuBadgeHeight = 102f;

    // PCIEX16_1 — primary graphics slot. Left-aligned just inside the board's
    // left outline (black line); right edge aligns under DIMM_B2.
    // Dual-slot height: top stays on the PCIe slot, body grows downward.
    private const float Pciex16_1Left = 10f;
    private const float Pciex16_1Top = (498f - 58f / 2f) / 805f;
    private const float Pciex16_1Height = 116f;

    // Empty secondary PCIe slots (board-image pixels) — faint dashed outlines only.
    private static readonly (string Label, float Left, float Top, float Width, float Height)[] EmptyPcieSlots =
    {
        ("PCIEX16_2", 116f, 630f, 232f, 24f),
        ("PCIEX16_3", 116f, 734f, 232f, 25f),
    };

    // DIMM slot positions, left to right as silkscreened: A1, A2, B1, B2.
    // Bars are already printed with their own label text, so these are tinted
    // (not covered/replaced) and sized to match each bar's real footprint.
    private static readonly Dictionary<string, (float X, float Y)> DimmAnchors = new()
    {
        ["A1"] = (482.0f / 655f, 246.86f / 805f),
        ["A2"] = (506.71f / 655f, 246.86f / 805f),
        ["B1"] = (530.14f / 655f, 246.86f / 805f),
        ["B2"] = (554.43f / 655f, 246.86f / 805f),
    };
    private const float DimmBarWidth = 20f;

    // A1's highlight needs to be a touch narrower than the others (see DimmAnchors
    // comment above for why these are tuned per-pixel against the rendered app).
    private static readonly Dictionary<string, float> DimmBarWidthOverride = new()
    {
        ["A1"] = 17.14f,
        ["A2"] = 16.57f,
        ["B1"] = 17.14f,
        ["B2"] = 16.57f,
    };
    private const float DimmBarHeight = 359.57f;

    private const float DisplayScale = 1.75f;
    private const int SideWidth = 460;
    private const int CardWidth = 420;
    private const int RowContentWidth = 400;

    // Compact side-column typography — sized so NVMe + DIMM + notes fit without scrolling
    // on a typical working-area height (~1200–1300px side panel).
    private const float TitleFontSize = 11f;
    private const float CardHeaderFontSize = 10f;
    private const float CardMetaFontSize = 7.5f;
    private const float CardBodyFontSize = 8.5f;
    private const float NotesBodyFontSize = 8f;
    private const int CardPadX = 8;
    private const int CardPadTop = 5;
    private const int CardPadBottom = 6;
    private const int CardInnerGap = 1;
    private const int CardBodyGap = 4;
    private const int CardStackGap = 4;
    private const int NoteAccentWidth = 3;

    private PictureBox _pictureBox = null!;
    private Panel _detailPanel = null!;
    private Panel _memoryPanel = null!;
    private Panel _nvmeNotesPanel = null!;
    private Panel _memoryNotesPanel = null!;
    private Panel _sectionDivider = null!;
    private Label _nvmeTitle = null!;
    private Label _nvmeNotesLabel = null!;
    private Label _memoryTitle = null!;
    private Label _memoryNotesLabel = null!;
    private Label _creditLabel = null!;
    private Panel _sidePanel = null!;
    private int _boardAreaWidth;
    private Image _boardImage = null!;
    private Size _displaySize;
    private string _cpuName = "";
    private GpuInfo? _gpuInfo;
    private List<MemoryModule> _memoryModules = new();

    public MainForm()
    {
        // This form is laid out entirely in code with pixel coordinates computed
        // from actual image/screen dimensions -- opt out of WinForms' implicit
        // font-based auto-scaling so it can't rescale that layout unexpectedly.
        AutoScaleMode = AutoScaleMode.None;

        Text = "ASUS ROG STRIX X670E-E Gaming WiFi — Board Map";
        Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? Application.ExecutablePath);
        StartPosition = FormStartPosition.Manual;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        MinimizeBox = true;
        BackColor = Color.FromArgb(30, 30, 30);
        ForeColor = Color.Gainsboro;
        Font = new Font("Segoe UI", 9f);

        _boardImage = LoadEmbeddedImage("X670E_E.Assets.board.png");
        _displaySize = new Size((int)(_boardImage.Width * DisplayScale), (int)(_boardImage.Height * DisplayScale));

        BuildLayout();
        RefreshData();
    }

    private static Image LoadEmbeddedImage(string resourceName)
    {
        var asm = Assembly.GetExecutingAssembly();
        using var stream = asm.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{resourceName}' not found.");
        return Image.FromStream(stream);
    }

    private void BuildLayout()
    {
        var workingArea = Screen.FromControl(this).WorkingArea;
        var formHeight = Math.Min(_displaySize.Height + 60, workingArea.Height - 60);

        var maxFormWidth = workingArea.Width - 80;
        var desiredWidth = _displaySize.Width + SideWidth + 60;
        var formWidth = Math.Min(desiredWidth, maxFormWidth);
        var boardAreaWidth = formWidth - SideWidth - 20;
        _boardAreaWidth = boardAreaWidth;

        ClientSize = new Size(formWidth, formHeight);

        _pictureBox = new PictureBox
        {
            Location = new Point(20, 20),
            Size = _displaySize,
            SizeMode = PictureBoxSizeMode.AutoSize,
            BorderStyle = BorderStyle.FixedSingle,
        };
        var boardScroll = new Panel
        {
            Location = new Point(0, 0),
            Size = new Size(boardAreaWidth, formHeight),
            AutoScroll = true,
        };
        boardScroll.Controls.Add(_pictureBox);
        Controls.Add(boardScroll);

        _sidePanel = new Panel
        {
            Location = new Point(boardAreaWidth + 10, 20),
            Size = new Size(SideWidth - 20, formHeight - 40),
            AutoScroll = false,
        };
        Controls.Add(_sidePanel);

        _nvmeTitle = SectionTitle("NVMe");
        _nvmeTitle.Location = new Point(0, 0);
        _sidePanel.Controls.Add(_nvmeTitle);

        _detailPanel = new Panel
        {
            Location = new Point(0, _nvmeTitle.Bottom + 6),
            Size = new Size(CardWidth, 10),
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
        };
        _sidePanel.Controls.Add(_detailPanel);

        (_nvmeNotesPanel, _nvmeNotesLabel) = CreateNotesFooter();
        _sidePanel.Controls.Add(_nvmeNotesPanel);

        _sectionDivider = new Panel
        {
            Width = CardWidth,
            Height = 1,
            BackColor = Color.FromArgb(70, 70, 70),
        };
        _sidePanel.Controls.Add(_sectionDivider);

        _memoryTitle = SectionTitle("DIMM");
        _sidePanel.Controls.Add(_memoryTitle);

        _memoryPanel = new Panel
        {
            Size = new Size(CardWidth, 10),
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
        };
        _sidePanel.Controls.Add(_memoryPanel);

        (_memoryNotesPanel, _memoryNotesLabel) = CreateNotesFooter();
        _sidePanel.Controls.Add(_memoryNotesPanel);

        _creditLabel = new Label
        {
            Text = "Created by Jeff Molofee (NeHe)",
            AutoSize = true,
            Font = new Font("Segoe UI", 8.5f, FontStyle.Italic),
            ForeColor = Color.FromArgb(160, 155, 148),
        };
        _sidePanel.Controls.Add(_creditLabel);


        // FixedSingle + no MaximizeBox already blocks resizing; pinning Min/MaximumSize
        // too is just extra insurance against the window ever changing size.
        MinimumSize = Size;
        MaximumSize = Size;

        // Center explicitly against the same workingArea used for sizing above --
        // StartPosition.CenterScreen was landing off-center on this DPI setup.
        Location = new Point(
            workingArea.Left + (workingArea.Width - Width) / 2,
            workingArea.Top + (workingArea.Height - Height) / 2);
    }

    private static Label SectionTitle(string text) => new()
    {
        Text = text,
        Font = new Font("Segoe UI", TitleFontSize, FontStyle.Bold),
        AutoSize = true,
        ForeColor = Color.FromArgb(220, 220, 220),
    };

    /// <summary>
    /// Status footer under a section's cards — left accent bar + note text, so it
    /// reads as part of that section instead of a separate "Notes" heading.
    /// </summary>
    private static (Panel Panel, Label Label) CreateNotesFooter()
    {
        var panel = new Panel
        {
            Width = CardWidth,
            BackColor = Color.FromArgb(38, 38, 38),
            Tag = Color.FromArgb(111, 227, 160),
        };

        var label = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(CardWidth - NoteAccentWidth - 16, 0),
            Font = new Font("Segoe UI", NotesBodyFontSize),
            Location = new Point(NoteAccentWidth + 8, 6),
        };
        panel.Controls.Add(label);

        panel.Paint += (sender, e) =>
        {
            var accent = sender is Panel p && p.Tag is Color c ? c : Color.FromArgb(111, 227, 160);
            using var brush = new SolidBrush(accent);
            e.Graphics.FillRectangle(brush, 0, 0, NoteAccentWidth, ((Panel)sender!).Height);
        };

        return (panel, label);
    }

    private static void SetNotesFooter(Panel panel, Label label, string text, Color accent)
    {
        label.Text = text;
        label.ForeColor = accent;
        panel.Tag = accent;
        // Force label to measure with current text before sizing the footer.
        label.MaximumSize = new Size(CardWidth - NoteAccentWidth - 16, 0);
        panel.Height = Math.Max(28, label.PreferredHeight + 12);
        panel.Invalidate();
    }

    /// <summary>
    /// Lays out the side-panel sections top-to-bottom based on each control's
    /// actual (AutoSize) height, instead of hardcoded absolute Y offsets -- so
    /// spacing stays tight and consistent regardless of how much text a section has.
    /// </summary>
    private void LayoutSidePanelFlow()
    {
        const int titleToBodyGap = 5;
        const int cardsToNotesGap = 5;
        const int sectionGap = 34;

        var y = _detailPanel.Bottom + cardsToNotesGap;
        _nvmeNotesPanel.Location = new Point(0, y);
        y = _nvmeNotesPanel.Bottom + sectionGap;

        _sectionDivider.Location = new Point(0, y);
        y = _sectionDivider.Bottom + sectionGap;

        _memoryTitle.Location = new Point(0, y);
        y = _memoryTitle.Bottom + titleToBodyGap;

        _memoryPanel.Location = new Point(0, y);
        y = _memoryPanel.Bottom + cardsToNotesGap;

        _memoryNotesPanel.Location = new Point(0, y);

        // Align credit baseline with the board image bottom (both columns start at form Y=20).
        var imageAlignedY = _displaySize.Height - _creditLabel.Height;
        var panelMaxY = Math.Max(0, _sidePanel.ClientSize.Height - _creditLabel.Height);
        var minY = _memoryNotesPanel.Bottom + 18;
        var creditY = Math.Clamp(imageAlignedY, minY, panelMaxY);
        _creditLabel.Location = new Point(Math.Max(0, CardWidth - _creditLabel.Width), creditY);
    }

    private void RefreshData()
    {
        List<SlotStatus> slots;
        try
        {
            slots = NvmeSlotMapper.GetSlotStatuses();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Couldn't read slot/drive data:\n{ex.Message}", "Board Map",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        _cpuName = SystemInfoReader.GetCpuName();
        _gpuInfo = PciTopology.GetPrimaryGpuInfo();
        _memoryModules = SystemInfoReader.GetMemoryModules();

        _pictureBox.Image = ComposeBoardImage(slots);

        _detailPanel.Controls.Clear();
        var y = 0;
        foreach (var slot in slots.OrderBy(s => s.Number))
        {
            var row = BuildSlotDetailRow(slot);
            row.Location = new Point(0, y);
            _detailPanel.Controls.Add(row);
            y += row.Height + CardStackGap;
        }

        var (nvmeOk, nvmeNotes) = BuildNvmeNotes(slots);
        SetNotesFooter(_nvmeNotesPanel, _nvmeNotesLabel, nvmeNotes,
            nvmeOk ? Color.FromArgb(111, 227, 160) : Color.FromArgb(240, 105, 105));

        PopulateMemoryCards(_memoryModules);

        var memory = SystemInfoReader.AssessMemory(_memoryModules);
        SetNotesFooter(_memoryNotesPanel, _memoryNotesLabel, memory.Notes, SeverityForeColor(memory.Severity));

        LayoutSidePanelFlow();
    }

    private static Color SeverityForeColor(MemorySeverity s) => s switch
    {
        MemorySeverity.Ok => Color.FromArgb(111, 227, 160),
        MemorySeverity.Warn => Color.FromArgb(230, 190, 70),
        _ => Color.FromArgb(240, 105, 105),
    };

    private static Color SeverityCardBack(MemorySeverity s) => s switch
    {
        MemorySeverity.Ok => Color.FromArgb(22, 53, 31),
        MemorySeverity.Warn => Color.FromArgb(53, 46, 18),
        _ => Color.FromArgb(53, 28, 28),
    };

    private static Color SeverityTint(MemorySeverity s) => s switch
    {
        MemorySeverity.Ok => Color.FromArgb(55, 80, 190, 130),
        MemorySeverity.Warn => Color.FromArgb(70, 230, 190, 50),
        _ => Color.FromArgb(70, 230, 90, 90),
    };

    private static Color SeverityBorder(MemorySeverity s) => s switch
    {
        MemorySeverity.Ok => Color.FromArgb(140, 35, 130, 75),
        MemorySeverity.Warn => Color.FromArgb(160, 180, 140, 30),
        _ => Color.FromArgb(160, 200, 60, 60),
    };

    private static (bool Ok, string Notes) BuildNvmeNotes(List<SlotStatus> slots)
    {
        var lines = new List<string>();
        var slot3 = slots.First(s => s.Number == 3);
        var gpu = PciTopology.GetPrimaryGpuLink();
        var gpuWidth = gpu?.CurrentWidth;
        var ok = slot3.Drive is null;

        // Live GPU link width is the ground truth for whether M.2_3 is stealing lanes.
        if (gpuWidth is > 0 and <= 8)
            ok = false;
        else if (gpuWidth is >= 16 && slot3.Drive is null)
            ok = true;

        if (ok)
        {
            var confirmed = gpuWidth is >= 16
                ? $" PCIEX16_1 confirmed at x{gpuWidth}"
                  + (gpu?.Name is { Length: > 0 } ? $" ({gpu.Name})." : ".")
                : " PCIEX16_1 should be at full x16.";
            lines.Add("M.2_3 is empty —" + confirmed + " No GPU bandwidth conflicts.");
        }
        else
        {
            var linkNote = gpuWidth is > 0
                ? $" PCIEX16_1 is currently at x{gpuWidth}"
                  + (gpu?.Name is { Length: > 0 } ? $" ({gpu.Name})" : "")
                  + "."
                : " PCIEX16_1 should drop to x8.";

            if (slot3.Drive is not null)
            {
                var caveat = slot3.Ambiguous ? " (3 vs 4 was ambiguous; GPU link width used to confirm.)" : "";
                lines.Add("M.2_3 has a drive —" + linkNote + caveat);
            }
            else
            {
                lines.Add("PCIEX16_1 is running below x16 —" + linkNote
                    + " That usually means M.2_3 is populated even if slot mapping was unclear.");
            }

            var freeSlot = slots
                .Where(s => s.Number is 1 or 2 or 4 && s.Drive is null)
                .OrderBy(s => s.Number)
                .FirstOrDefault();

            lines.Add(freeSlot is not null
                ? $"Fix: move the M.2_3 drive to free M.2_{freeSlot.Number} to restore full x16."
                : "Fix: other M.2 slots are full — remove the M.2_3 drive to restore full x16.");
        }

        foreach (var s in slots.Where(s => s.Drive?.LinkGen is > 0))
        {
            var gen = s.Drive!.LinkGen!.Value;
            if (gen < s.ExpectedGen)
            {
                lines.Add($"Note: M.2_{s.Number} link is PCIe Gen{gen}×{s.Drive.LinkWidth ?? 4}; slot supports Gen{s.ExpectedGen} (drive or path limited).");
            }
        }

        return (ok, string.Join("\n", lines));
    }

    private void PopulateMemoryCards(List<MemoryModule> modules)
    {
        _memoryPanel.Controls.Clear();

        var assessment = SystemInfoReader.AssessMemory(modules);
        var bySlot = modules.ToDictionary(m => m.Slot, m => m, StringComparer.OrdinalIgnoreCase);

        var y = 0;
        foreach (var slotName in new[] { "A1", "A2", "B1", "B2" })
        {
            bySlot.TryGetValue(slotName, out var mod);
            // Empty slots stay neutral gray; occupied slots take the overall grade.
            var severity = mod is null ? (MemorySeverity?)null : assessment.Severity;
            var row = BuildDimmDetailRow(slotName, mod, severity);
            row.Location = new Point(0, y);
            _memoryPanel.Controls.Add(row);
            y += row.Height + CardStackGap;
        }
    }

    private Panel BuildSlotDetailRow(SlotStatus slot)
    {
        var populated = slot.Drive is not null;
        var warningCard = populated && slot.Number == 3;   // only M.2_3 can actually steal GPU lanes
        var panel = new Panel
        {
            Width = CardWidth,
            BackColor = populated ? Color.FromArgb(22, 53, 31) : Color.FromArgb(42, 42, 42),
            BorderStyle = BorderStyle.FixedSingle,
        };

        if (warningCard)
        {
            panel.Paint += (_, e) =>
            {
                using var hatchBrush = new HatchBrush(HatchStyle.WideDownwardDiagonal, Color.FromArgb(235, 60, 60), Color.White);
                using var hatchPen = new Pen(hatchBrush, 3f);
                e.Graphics.DrawRectangle(hatchPen, 1, 1, panel.Width - 3, panel.Height - 3);
            };
        }

        var header = new Label
        {
            Text = $"M.2_{slot.Number}",
            Font = new Font("Segoe UI", CardHeaderFontSize, FontStyle.Bold),
            ForeColor = populated ? Color.FromArgb(111, 227, 160) : Color.Gray,
            AutoSize = true,
            Location = new Point(CardPadX, CardPadTop),
        };
        panel.Controls.Add(header);

        var typeLabel = new Label
        {
            Text = slot.ConnectionType,
            ForeColor = Color.FromArgb(160, 160, 160),
            Font = new Font("Segoe UI", CardMetaFontSize),
            AutoSize = true,
            MaximumSize = new Size(RowContentWidth, 0),
            Location = new Point(CardPadX, header.Bottom + CardInnerGap),
        };
        panel.Controls.Add(typeLabel);

        string driveText;
        if (slot.Drive is not null)
        {
            var link = slot.Drive.LinkGen is > 0
                ? $"\nPCIe Gen{slot.Drive.LinkGen}×{slot.Drive.LinkWidth ?? 4} (slot Gen{slot.ExpectedGen})"
                : "";
            driveText = $"{slot.Drive.Model} ({FormatSize(slot.Drive.SizeGB)}){link}";
            if (slot.Ambiguous)
                driveText += " [3 vs 4 unconfirmed]";
        }
        else
        {
            driveText = "Empty";
        }

        var driveLabel = new Label
        {
            Text = driveText,
            ForeColor = populated ? Color.White : Color.FromArgb(120, 120, 120),
            Font = new Font("Segoe UI", CardBodyFontSize, populated ? FontStyle.Bold : FontStyle.Italic),
            AutoSize = true,
            MaximumSize = new Size(RowContentWidth, 0),
            Location = new Point(CardPadX, typeLabel.Bottom + CardBodyGap),
        };
        panel.Controls.Add(driveLabel);

        panel.Height = driveLabel.Bottom + CardPadBottom;
        return panel;
    }

    private Panel BuildDimmDetailRow(string slotName, MemoryModule? mod, MemorySeverity? severity)
    {
        var populated = mod is not null;
        var panel = new Panel
        {
            Width = CardWidth,
            BackColor = !populated ? Color.FromArgb(42, 42, 42) : SeverityCardBack(severity!.Value),
            BorderStyle = BorderStyle.FixedSingle,
        };

        var headerColor = !populated ? Color.Gray : SeverityForeColor(severity!.Value);

        var header = new Label
        {
            Text = $"DIMM_{slotName}",
            Font = new Font("Segoe UI", CardHeaderFontSize, FontStyle.Bold),
            ForeColor = headerColor,
            AutoSize = true,
            Location = new Point(CardPadX, CardPadTop),
        };
        panel.Controls.Add(header);

        var channelLabel = new Label
        {
            Text = populated
                ? $"Channel {mod!.Channel} • DDR5"
                  + (mod.Rank is not null ? $" • {mod.Rank}R" : "")
                  + (mod.IsEcc ? " • ECC" : " • non-ECC")
                : "Channel —",
            ForeColor = Color.FromArgb(160, 160, 160),
            Font = new Font("Segoe UI", CardMetaFontSize),
            AutoSize = true,
            MaximumSize = new Size(RowContentWidth, 0),
            Location = new Point(CardPadX, header.Bottom + CardInnerGap),
        };
        panel.Controls.Add(channelLabel);

        string bodyText;
        if (mod is null)
        {
            bodyText = "Empty";
        }
        else
        {
            var mfr = string.IsNullOrWhiteSpace(mod.Manufacturer) ? "" : mod.Manufacturer.Trim() + " ";
            var part = string.IsNullOrWhiteSpace(mod.PartNumber) ? "Unknown module" : mod.PartNumber.Trim();
            var speed = mod.ConfiguredSpeedMHz > 0
                ? $"{mod.ConfiguredSpeedMHz} MT/s"
                : mod.SpeedMHz > 0 ? $"{mod.SpeedMHz} MT/s" : "speed n/a";
            var cas = TryFormatCas(mod.PartNumber);
            var expo = mod.ExpoActive ? "  ·  EXPO" : "";
            var specs = cas is null
                ? $"{FormatSize(mod.SizeGB)}  ·  {speed}{expo}"
                : $"{FormatSize(mod.SizeGB)}  ·  {speed}  ·  {cas}{expo}";
            bodyText = $"{mfr}{part}\n{specs}";
        }

        var bodyLabel = new Label
        {
            Text = bodyText,
            ForeColor = populated ? Color.White : Color.FromArgb(120, 120, 120),
            Font = new Font("Segoe UI", CardBodyFontSize, populated ? FontStyle.Bold : FontStyle.Italic),
            AutoSize = true,
            MaximumSize = new Size(RowContentWidth, 0),
            Location = new Point(CardPadX, channelLabel.Bottom + CardBodyGap),
        };
        panel.Controls.Add(bodyLabel);

        panel.Height = bodyLabel.Bottom + CardPadBottom;
        return panel;
    }

    private static string? TryFormatCas(string? partNumber)
    {
        var match = System.Text.RegularExpressions.Regex.Match(partNumber ?? "", @"F\d+-\d+J(\d{2})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return match.Success ? $"CL{match.Groups[1].Value}" : null;
    }

    private static string FormatSize(double sizeGB) =>
        sizeGB >= 1000 ? $"{sizeGB / 1000:0.0} TB" : $"{sizeGB:0} GB";

    private Bitmap ComposeBoardImage(List<SlotStatus> slots)
    {
        var bmp = new Bitmap(_displaySize.Width, _displaySize.Height);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        g.DrawImage(_boardImage, 0, 0, bmp.Width, bmp.Height);

        foreach (var slot in slots)
        {
            var anchor = SlotAnchors[slot.Number];
            var center = new PointF(anchor.X * bmp.Width, anchor.Y * bmp.Height);
            var populated = slot.Drive is not null;
            // Only M.2_3 ever gets the hazard-stripe warning: it's the one that can
            // actually steal GPU lanes. M.2_4 never affects GPU bandwidth regardless
            // of the M.2_3/M.2_4 detection ambiguity, so it never gets flagged, even
            // when Ambiguous is true (we assume the worst case -- drive is in M.2_3 --
            // only for the M.2_3 marker itself).
            var warning = populated && slot.Ambiguous && slot.Number == 3;
            var (length, width) = SlotDriveSize[slot.Number];

            EmptyNumberOffsetX.TryGetValue(slot.Number, out var emptyOffsetX);
            DrawNvmeDrive(g, center, length: length * DisplayScale, width: width * DisplayScale,
                direction: SlotDirection[slot.Number], populated: populated, warning: warning,
                numberText: slot.Number.ToString(), emptyNumberOffsetX: emptyOffsetX);
        }

        DrawCpuBadge(g, bmp.Width, bmp.Height);
        DrawEmptyPcieSlots(g);
        DrawPciex16_1Overlay(g, bmp.Width, bmp.Height);
        DrawDimmTints(g, bmp.Width, bmp.Height);

        return bmp;
    }

    private static void DrawEmptyPcieSlots(Graphics g)
    {
        using var fillBrush = new SolidBrush(Color.FromArgb(28, 200, 200, 200));
        using var borderPen = new Pen(Color.FromArgb(150, 150, 150, 150), 1.5f) { DashStyle = DashStyle.Dash };
        using var labelFont = new Font("Segoe UI", 7f, FontStyle.Bold);
        using var labelBrush = new SolidBrush(Color.FromArgb(140, 140, 140));
        using var centerFormat = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
        };

        foreach (var (label, left, top, width, height) in EmptyPcieSlots)
        {
            var rect = new RectangleF(
                left * DisplayScale,
                top * DisplayScale,
                width * DisplayScale,
                height * DisplayScale);
            using var path = RoundedRect(rect, 5f);
            g.FillPath(fillBrush, path);
            g.DrawPath(borderPen, path);
            g.DrawString(label, labelFont, labelBrush, rect, centerFormat);
        }
    }

    private void DrawPciex16_1Overlay(Graphics g, int bmpWidth, int bmpHeight)
    {
        var left = Pciex16_1Left * DisplayScale;
        var top = Pciex16_1Top * bmpHeight;
        var h = Pciex16_1Height * DisplayScale;
        // Stretch to the right edge of DIMM_B2 so the card sits under the full DIMM bank.
        var b2 = DimmAnchors["B2"];
        var b2Width = DimmBarWidthOverride.TryGetValue("B2", out var wOverride) ? wOverride : DimmBarWidth;
        var right = b2.X * bmpWidth + (b2Width * DisplayScale) / 2f;
        var w = Math.Max(0f, right - left);
        var rect = new RectangleF(left, top, w, h);
        using var path = RoundedRect(rect, 8f);

        var populated = _gpuInfo is not null;
        using (var fillBrush = new SolidBrush(populated
                   ? Color.FromArgb(255, 80, 190, 130)
                   : Color.FromArgb(40, 200, 200, 200)))
            g.FillPath(fillBrush, path);

        // Mid-card gold-finger band — also the split between name (above) and specs (below).
        var fingerH = Math.Max(6f * DisplayScale, h * 0.09f);
        var fingerTop = rect.Y + (h - fingerH) / 2f;
        var fingerBottom = fingerTop + fingerH;
        var shroudLeft = rect.X + w * 0.38f;

        if (populated)
        {
            // I/O bracket on the left (monitor cable end).
            var bracketW = 18f * DisplayScale;
            var bracket = new RectangleF(rect.X, rect.Y, bracketW, rect.Height);
            using (var bracketBrush = new SolidBrush(Color.FromArgb(255, 72, 72, 78)))
                g.FillRectangle(bracketBrush, bracket);
            using (var bracketEdge = new Pen(Color.FromArgb(255, 40, 40, 44), 1.5f))
                g.DrawLine(bracketEdge, bracket.Right, bracket.Top, bracket.Right, bracket.Bottom);

            // Three display-port cutouts stacked on the bracket.
            var portW = bracketW * 0.55f;
            var portH = h * 0.12f;
            var portGap = h * 0.08f;
            var portsTop = rect.Y + (h - (3 * portH + 2 * portGap)) / 2f;
            using (var portBrush = new SolidBrush(Color.FromArgb(255, 25, 25, 28)))
            {
                for (var i = 0; i < 3; i++)
                {
                    var py = portsTop + i * (portH + portGap);
                    g.FillRectangle(portBrush, new RectangleF(
                        bracket.X + (bracketW - portW) / 2f, py, portW, portH));
                }
            }

            // Cooler shroud on the right; fans sit vertically centered on the card.
            var shroud = new RectangleF(shroudLeft, rect.Y + 3f, rect.Right - shroudLeft - 3f, h - 6f);
            using (var shroudPath = RoundedRect(shroud, 6f))
            using (var shroudBrush = new SolidBrush(Color.FromArgb(110, 25, 70, 50)))
                g.FillPath(shroudBrush, shroudPath);

            var fanR = Math.Min(h * 0.36f, shroud.Width * 0.14f);
            var fanY = rect.Y + h / 2f;
            var fanShift = 28f * DisplayScale; // nudge both fans left toward mid-card
            var fanXs = new[] { shroud.Right - fanR * 2.2f - fanShift, shroud.Right - fanR * 4.8f - fanShift };
            using (var fanFill = new SolidBrush(Color.FromArgb(230, 18, 18, 22)))
            using (var fanRing = new Pen(Color.FromArgb(240, 210, 215, 210), 2.8f))
            using (var bladePen = new Pen(Color.FromArgb(200, 170, 175, 170), 2f))
            using (var hubBrush = new SolidBrush(Color.FromArgb(255, 45, 48, 50)))
            {
                foreach (var fx in fanXs)
                {
                    var fanRect = new RectangleF(fx - fanR, fanY - fanR, fanR * 2, fanR * 2);
                    g.FillEllipse(fanFill, fanRect);
                    g.DrawEllipse(fanRing, fanRect);
                    for (var a = 0; a < 6; a++)
                    {
                        var rad = a * MathF.PI / 3f;
                        var ix = fx + MathF.Cos(rad) * fanR * 0.22f;
                        var iy = fanY + MathF.Sin(rad) * fanR * 0.22f;
                        var ox = fx + MathF.Cos(rad) * fanR * 0.88f;
                        var oy = fanY + MathF.Sin(rad) * fanR * 0.88f;
                        g.DrawLine(bladePen, ix, iy, ox, oy);
                    }
                    var hubR = fanR * 0.22f;
                    g.FillEllipse(hubBrush, new RectangleF(fx - hubR, fanY - hubR, hubR * 2, hubR * 2));
                }
            }

            // 12V-style power connector on the top-right of the shroud (cooler end).
            var pwrW = 26f * DisplayScale;
            var pwrH = 9f * DisplayScale;
            var pwr = new RectangleF(rect.Right - pwrW - 8f * DisplayScale, rect.Y + 4f * DisplayScale, pwrW, pwrH);
            using (var pwrBrush = new SolidBrush(Color.FromArgb(255, 35, 35, 38)))
                g.FillRectangle(pwrBrush, pwr);
            using (var pwrBorder = new Pen(Color.FromArgb(255, 20, 20, 22), 1.2f))
                g.DrawRectangle(pwrBorder, pwr.X, pwr.Y, pwr.Width, pwr.Height);
            using (var pinBrush = new SolidBrush(Color.FromArgb(255, 180, 155, 70)))
            {
                var pinW = 2.2f * DisplayScale;
                var pinH = 2.0f * DisplayScale;
                var pinPadX = 3f * DisplayScale;
                var usable = pwr.Width - pinPadX * 2;
                for (var row = 0; row < 2; row++)
                {
                    var py = pwr.Y + 1.8f * DisplayScale + row * (pinH + 1.6f * DisplayScale);
                    for (var col = 0; col < 6; col++)
                    {
                        var px = pwr.X + pinPadX + col * (usable / 6f) + (usable / 12f - pinW / 2f);
                        g.FillRectangle(pinBrush, px, py, pinW, pinH);
                    }
                }
            }

            // PCIe gold-finger edge connector across the mid-card slot line.
            var fingerLeft = bracket.Right + 4f * DisplayScale;
            var fingerRight = shroudLeft - 4f * DisplayScale;
            var fingerRect = new RectangleF(fingerLeft, fingerTop, Math.Max(0f, fingerRight - fingerLeft), fingerH);
            using (var fingerBrush = new SolidBrush(Color.FromArgb(255, 150, 130, 70)))
                g.FillRectangle(fingerBrush, fingerRect);
            using (var fingerLine = new Pen(Color.FromArgb(200, 100, 85, 40), 1f))
            {
                var step = 4.5f * DisplayScale;
                for (var x = fingerRect.X + step; x < fingerRect.Right - 2f; x += step)
                    g.DrawLine(fingerLine, x, fingerRect.Top + 1f, x, fingerRect.Bottom - 1f);
            }
        }

        using (var borderPen = new Pen(populated ? Color.Black : Color.FromArgb(150, 150, 150, 150), populated ? 2.5f : 1.5f)
               { DashStyle = populated ? DashStyle.Solid : DashStyle.Dash })
            g.DrawPath(borderPen, path);

        using var bodyFont = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        using var smallFont = new Font("Segoe UI", 8f, FontStyle.Bold);
        using var textBrush = new SolidBrush(populated ? Color.Black : Color.FromArgb(140, 140, 140));
        using var leftFormat = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center };
        var textPadL = populated ? 18f * DisplayScale + 10f : 12f;
        // Keep labels on the PCB side so they don't fight the fan shroud.
        var textRight = populated ? shroudLeft - 8f : rect.Right - 12f;
        var textW = Math.Max(40f, textRight - (rect.X + textPadL));

        if (_gpuInfo is null)
        {
            g.DrawString("PCIEX16_1 — Empty", bodyFont, textBrush, RectangleF.Inflate(rect, -12f, -6f), leftFormat);
            return;
        }

        var gpu = _gpuInfo;
        var mem = gpu.MemoryGB >= 1 ? $"{gpu.MemoryGB:0} GB" : $"{gpu.MemoryGB * 1024:0} MB";
        var bus = gpu.LinkGen is > 0
            ? $"PCIe {gpu.LinkGen}.0 ×{gpu.LinkWidth ?? 16}"
            : "PCIe link n/a";

        var line1 = $"{gpu.Vendor}  ·  {gpu.Name}";
        if (!string.Equals(gpu.Name, gpu.Model, StringComparison.OrdinalIgnoreCase)
            && !gpu.Model.Contains(gpu.Name, StringComparison.OrdinalIgnoreCase))
            line1 = $"{gpu.Vendor}  ·  {gpu.Name}  ·  {gpu.Model}";
        var line2 = $"{mem}   ·   {bus}";

        // Company/model above the gold finger band; memory/bus below it.
        var above = new RectangleF(rect.X + textPadL, rect.Y + 4f, textW, fingerTop - rect.Y - 6f);
        var below = new RectangleF(rect.X + textPadL, fingerBottom + 4f, textW, rect.Bottom - fingerBottom - 8f);

        g.DrawString(line1, bodyFont, textBrush, above, leftFormat);
        g.DrawString(line2, smallFont, textBrush, below, leftFormat);

        // Slot label back on the far right of the card (original placement).
        using var slotFont = new Font("Segoe UI", 7f, FontStyle.Bold);
        using var slotBrush = new SolidBrush(Color.FromArgb(50, 50, 50));
        using var rightFormat = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
        var slotLabelRect = RectangleF.Inflate(rect, -12f, -6f);
        g.DrawString("PCIEX16_1", slotFont, slotBrush, slotLabelRect, rightFormat);
    }

    private void DrawCpuBadge(Graphics g, int bmpWidth, int bmpHeight)
    {
        var cx = CpuAnchor.X * bmpWidth;
        var cy = CpuAnchor.Y * bmpHeight;
        var w = CpuBadgeWidth * DisplayScale;
        var h = CpuBadgeHeight * DisplayScale;
        var rect = new RectangleF(cx - w / 2, cy - h / 2, w, h);
        using var path = RoundedRect(rect, 10f);

        using (var fillBrush = new SolidBrush(Color.FromArgb(255, 80, 190, 130)))
            g.FillPath(fillBrush, path);
        using (var borderPen = new Pen(Color.Black, 2.5f))
            g.DrawPath(borderPen, path);

        using var nameFont = new Font("Segoe UI", 12f, FontStyle.Bold);
        using var coreFont = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        using var textBrush = new SolidBrush(Color.Black);
        using var centerFormat = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Near };
        var textRect = RectangleF.Inflate(rect, -10f, -10f);

        var (cleanName, coreText) = SplitCpuName(_cpuName);
        var nameSize = g.MeasureString(cleanName, nameFont, (int)textRect.Width);
        var coreSize = coreText is null ? SizeF.Empty : g.MeasureString(coreText, coreFont, (int)textRect.Width);
        var gap = coreText is null ? 0f : 4f;
        var totalHeight = nameSize.Height + gap + coreSize.Height;
        var startY = textRect.Y + (textRect.Height - totalHeight) / 2;

        var nameRect = new RectangleF(textRect.X, startY, textRect.Width, nameSize.Height);
        g.DrawString(cleanName, nameFont, textBrush, nameRect, centerFormat);

        if (coreText is not null)
        {
            var coreRect = new RectangleF(textRect.X, startY + nameSize.Height + gap, textRect.Width, coreSize.Height);
            g.DrawString(coreText, coreFont, textBrush, coreRect, centerFormat);
        }
    }

    // WMI's Win32_Processor.Name includes a "N-Core Processor" suffix (e.g. "AMD
    // Ryzen 9 7950X 16-Core Processor"). Pulled out and shown as its own smaller
    // line ("16 Cores") instead of left inline, so the model name itself reads
    // cleanly and the badge doesn't need to be wider to fit the full string.
    private static (string Name, string? CoreText) SplitCpuName(string name)
    {
        var match = System.Text.RegularExpressions.Regex.Match(name, @"\s+(\d+)-Core Processor\s*$");
        if (!match.Success) return (name.Trim(), null);
        var cleanName = name[..match.Index].Trim();
        return (cleanName, $"{match.Groups[1].Value} Cores");
    }

    private void DrawDimmTints(Graphics g, int bmpWidth, int bmpHeight)
    {
        var assessment = SystemInfoReader.AssessMemory(_memoryModules);
        var bySlot = _memoryModules.ToDictionary(m => m.Slot, m => m, StringComparer.OrdinalIgnoreCase);

        foreach (var (slotName, anchorFrac) in DimmAnchors)
        {
            var populated = bySlot.ContainsKey(slotName);

            var cx = anchorFrac.X * bmpWidth;
            var cy = anchorFrac.Y * bmpHeight;
            var w = (DimmBarWidthOverride.TryGetValue(slotName, out var wOverride) ? wOverride : DimmBarWidth) * DisplayScale;
            var h = DimmBarHeight * DisplayScale;
            var rect = new RectangleF(cx - w / 2, cy - h / 2, w, h);

            Color tint = !populated
                ? Color.FromArgb(20, 200, 200, 200)
                : SeverityTint(assessment.Severity);

            using var fillBrush = new SolidBrush(tint);
            g.FillRectangle(fillBrush, rect);

            if (populated)
            {
                using var borderPen = new Pen(SeverityBorder(assessment.Severity), 2f);
                g.DrawRectangle(borderPen, rect.X, rect.Y, rect.Width, rect.Height);
            }
        }
    }


    /// <summary>
    /// Draws an opaque M.2 SSD silhouette (PCB + connector edge + a couple of chips)
    /// extending from <paramref name="center"/> -- the slot's connector position --
    /// out toward its screw-hole row, per <paramref name="direction"/> (+1 right,
    /// -1 left). Being opaque, it paints over whatever board line art was underneath.
    /// The slot number is centered on top. Populated slots that share the ambiguous
    /// M.2_3/M.2_4 PCI address get a diagonal red/white hazard-stripe border instead
    /// of a plain black one, since that drive might be the one stealing GPU lanes.
    /// </summary>
    private static void DrawNvmeDrive(Graphics g, PointF center, float length, float width,
        int direction, bool populated, bool warning, string numberText, float emptyNumberOffsetX = 0f)
    {
        var savedState = g.Save();
        g.TranslateTransform(center.X, center.Y);

        var bodyRect = direction > 0
            ? new RectangleF(0, -width / 2, length, width)
            : new RectangleF(-length, -width / 2, length, width);
        using var path = RoundedRect(bodyRect, width * 0.08f);

        if (populated)
        {
            using (var fillBrush = new SolidBrush(Color.FromArgb(255, 80, 190, 130)))
                g.FillPath(fillBrush, path);

            // Gold-finger connector edge at the end that meets the slot (i.e. at x=0).
            var connectorRect = direction > 0
                ? new RectangleF(0, bodyRect.Y, width * 0.45f, bodyRect.Height)
                : new RectangleF(-width * 0.45f, bodyRect.Y, width * 0.45f, bodyRect.Height);
            using (var connectorBrush = new SolidBrush(Color.FromArgb(255, 150, 130, 70)))
                g.FillRectangle(connectorBrush, connectorRect);

            // Three evenly-spaced chip silhouettes filling the body past the connector.
            var chipH = width * 0.5f;
            var chipAreaStart = direction > 0 ? width * 0.45f : -length;
            var chipAreaEnd = direction > 0 ? length : -width * 0.45f;
            var chipAreaLength = chipAreaEnd - chipAreaStart;
            var chipW = chipAreaLength * 0.2f;
            using (var chipBrush = new SolidBrush(Color.FromArgb(255, 60, 60, 60)))
            {
                foreach (var frac in new[] { 0.25f, 0.5f, 0.75f })
                {
                    var chipCenterX = chipAreaStart + chipAreaLength * frac;
                    g.FillRectangle(chipBrush, new RectangleF(chipCenterX - chipW / 2, -chipH / 2, chipW, chipH));
                }
            }
        }
        else
        {
            // Empty slot: just a faint dashed outline -- no fill, no connector/chip
            // detail -- so it reads as "nothing plugged in here" at a glance, not
            // as a drive.
            using var emptyBrush = new SolidBrush(Color.FromArgb(30, 200, 200, 200));
            g.FillPath(emptyBrush, path);
        }

        if (warning)
        {
            using var hatchBrush = new HatchBrush(HatchStyle.WideDownwardDiagonal, Color.FromArgb(235, 60, 60), Color.White);
            using var hatchPen = new Pen(hatchBrush, width * 0.2f);
            g.DrawPath(hatchPen, path);
        }
        else
        {
            var borderColor = populated ? Color.Black : Color.FromArgb(150, 150, 150, 150);
            using var borderPen = new Pen(borderColor, populated ? 2.5f : 1.5f) { DashStyle = populated ? DashStyle.Solid : DashStyle.Dash };
            g.DrawPath(borderPen, path);
        }

        g.Restore(savedState);

        // Number stays upright regardless of drive direction. Populated slots get a
        // bold, halo-outlined number centered on the gold connector strip; empty
        // slots get a small muted one centered on the slot position, since there's
        // no connector strip to center it on.
        using var numFont = new Font("Segoe UI", populated ? 13f : 9f, FontStyle.Bold);
        var numSize = g.MeasureString(numberText, numFont);
        var numCenterX = populated ? center.X + direction * width * 0.225f : center.X + emptyNumberOffsetX;
        var textOrigin = new PointF(numCenterX - numSize.Width / 2, center.Y - numSize.Height / 2);

        if (!populated)
        {
            using var emptyNumBrush = new SolidBrush(Color.FromArgb(160, 140, 140, 140));
            g.DrawString(numberText, numFont, emptyNumBrush, textOrigin.X, textOrigin.Y);
            return;
        }

        using var haloBrush = new SolidBrush(Color.FromArgb(230, 255, 255, 255));
        foreach (var (dx, dy) in new[] { (-1, -1), (0, -1), (1, -1), (-1, 0), (1, 0), (-1, 1), (0, 1), (1, 1) })
            g.DrawString(numberText, numFont, haloBrush, textOrigin.X + dx, textOrigin.Y + dy);

        using var textBrush = new SolidBrush(Color.FromArgb(45, 45, 45));
        g.DrawString(numberText, numFont, textBrush, textOrigin.X, textOrigin.Y);
    }

    private static GraphicsPath RoundedRect(RectangleF rect, float radius)
    {
        var d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
