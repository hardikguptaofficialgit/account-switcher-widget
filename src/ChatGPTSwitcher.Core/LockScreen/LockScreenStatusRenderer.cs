using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;

namespace ChatGPTSwitcher.Core.LockScreen;

/// <summary>
/// Headless pure-black #000000 matte claymorphism PNG renderer for the Windows lock screen.
/// Uses System.Drawing so rendering works without a WPF STA thread.
/// </summary>
public sealed class LockScreenStatusRenderer : ILockScreenStatusRenderer
{
    private static readonly Color BackgroundColor = Color.FromArgb(0, 0, 0);
    private static readonly Color CardFillColor = Color.FromArgb(14, 14, 18);       // #0E0E12
    private static readonly Color CardBorderColor = Color.FromArgb(30, 30, 38);     // #1E1E26
    private static readonly Color CardBottomBevelColor = Color.FromArgb(10, 10, 13);// #0A0A0D
    private static readonly Color TrackFillColor = Color.FromArgb(24, 24, 30);      // #18181E

    private static readonly Color TextPrimaryColor = Color.FromArgb(244, 244, 245); // #F4F4F5
    private static readonly Color TextSecondaryColor = Color.FromArgb(161, 161, 170);// #A1A1AA
    private static readonly Color TextMutedColor = Color.FromArgb(122, 122, 134);   // #7A7A86

    private static readonly Color GreenColor = Color.FromArgb(34, 197, 94);         // #22C55E
    private static readonly Color MutedDotColor = Color.FromArgb(75, 85, 99);       // #4B5563
    private static readonly Color AmberColor = Color.FromArgb(245, 158, 11);        // #F59E0B
    private static readonly Color AmberPillBgColor = Color.FromArgb(26, 20, 8);     // #1A1408
    private static readonly Color AmberPillBorderColor = Color.FromArgb(61, 46, 20);// #3D2E14
    private static readonly Color RedColor = Color.FromArgb(239, 68, 68);           // #EF4444

    public static string GetDefaultStatusImagePath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ChatGPTSwitcher",
            "lockscreen-status.png");

    public static string GetDefaultBackupImagePath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ChatGPTSwitcher",
            "lockscreen-previous.jpg");

    public void RenderToFile(
        LockScreenStatusSnapshot snapshot,
        string outputPath,
        int width = 1920,
        int height = 1200)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        if (width < 640)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Width must be at least 640px.");
        }

        if (height < 480)
        {
            throw new ArgumentOutOfRangeException(nameof(height), "Height must be at least 480px.");
        }

        var fullOutputPath = Path.GetFullPath(outputPath);
        var dir = Path.GetDirectoryName(fullOutputPath)
            ?? throw new InvalidOperationException("Output path must include a directory.");
        Directory.CreateDirectory(dir);

        var tempPath = Path.Combine(dir, $"{Path.GetFileName(fullOutputPath)}.tmp.{Guid.NewGuid():N}");

        try
        {
            using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bitmap);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(BackgroundColor);

            var scale = Math.Min(width / 1920f, height / 1200f);
            float S(float px) => px * scale;

            // Band positioned cleanly below the Windows lock screen clock (44% - 68% height).
            var bandTop = height * 0.44f;
            var bandHeight = height * 0.24f;
            var cardGap = S(28f);
            var maxRowWidth = Math.Min(width * 0.80f, S(1320f));
            var apps = snapshot.Apps.Take(3).ToList();
            var cardCount = Math.Max(1, apps.Count);
            var cardWidth = (maxRowWidth - cardGap * (cardCount - 1)) / cardCount;
            var rowLeft = (width - (cardWidth * cardCount + cardGap * (cardCount - 1))) / 2f;

            var headerHeight = S(34f);
            var footerHeight = S(28f);
            var cardsTop = bandTop + headerHeight;
            var cardHeight = Math.Max(S(190f), bandHeight - headerHeight - footerHeight);

            using var headerFont = new Font("Segoe UI", S(13f), FontStyle.Bold, GraphicsUnit.Pixel);
            using var updatedFont = new Font("Segoe UI", S(13f), FontStyle.Regular, GraphicsUnit.Pixel);
            using var appTitleFont = new Font("Segoe UI", S(15f), FontStyle.Bold, GraphicsUnit.Pixel);
            using var accountLabelFont = new Font("Segoe UI", S(22f), FontStyle.Bold, GraphicsUnit.Pixel);
            using var metricFont = new Font("Segoe UI", S(13f), FontStyle.Bold, GraphicsUnit.Pixel);
            using var subtleFont = new Font("Segoe UI", S(12.5f), FontStyle.Regular, GraphicsUnit.Pixel);
            using var pillFont = new Font("Segoe UI", S(13f), FontStyle.Bold, GraphicsUnit.Pixel);
            using var footerFont = new Font("Segoe UI", S(12f), FontStyle.Regular, GraphicsUnit.Pixel);

            using var mutedBrush = new SolidBrush(TextMutedColor);
            using var secondaryBrush = new SolidBrush(TextSecondaryColor);
            using var primaryBrush = new SolidBrush(TextPrimaryColor);

            // Header row above cards
            var updatedLocal = snapshot.UpdatedAtLocal.ToLocalTime();
            var leftHeader = "ACCOUNT SWITCHER";
            var rightHeader = $"Updated {updatedLocal.ToString("HH:mm", CultureInfo.InvariantCulture)}";

            g.DrawString(leftHeader, headerFont, mutedBrush, rowLeft + S(4f), bandTop + S(4f));
            var rightSize = g.MeasureString(rightHeader, updatedFont);
            g.DrawString(
                rightHeader,
                updatedFont,
                mutedBrush,
                rowLeft + (cardWidth * cardCount + cardGap * (cardCount - 1)) - rightSize.Width - S(4f),
                bandTop + S(4f));

            using var cardBrush = new SolidBrush(CardFillColor);
            using var borderPen = new Pen(CardBorderColor, Math.Max(1f, S(1f)));
            using var bevelPen = new Pen(CardBottomBevelColor, Math.Max(1.5f, S(2f)));
            using var trackBrush = new SolidBrush(TrackFillColor);
            using var greenBrush = new SolidBrush(GreenColor);
            using var mutedDotBrush = new SolidBrush(MutedDotColor);
            using var amberBrush = new SolidBrush(AmberColor);
            using var amberBgBrush = new SolidBrush(AmberPillBgColor);
            using var amberBorderPen = new Pen(AmberPillBorderColor, Math.Max(1f, S(1f)));

            for (var i = 0; i < apps.Count; i++)
            {
                var app = apps[i];
                var x = rowLeft + i * (cardWidth + cardGap);
                var y = cardsTop;
                var cardRect = new RectangleF(x, y, cardWidth, cardHeight);
                var cornerRadius = S(20f);

                // Subtle 2px bottom bevel below the matte card (no shadow, no blur, no gradient).
                var bevelRect = new RectangleF(x + S(2f), y + S(2f), cardWidth - S(4f), cardHeight);
                using (var bevelPath = CreateRoundedRect(bevelRect, cornerRadius))
                {
                    g.DrawPath(bevelPen, bevelPath);
                }

                using (var cardPath = CreateRoundedRect(cardRect, cornerRadius))
                {
                    g.FillPath(cardBrush, cardPath);
                    g.DrawPath(borderPen, cardPath);
                }

                var padX = S(22f);
                var padY = S(20f);
                var innerLeft = x + padX;
                var innerWidth = cardWidth - padX * 2f;

                // Top row: status dot + app name
                var dotSize = S(9f);
                var dotY = y + padY + S(5f);
                g.FillEllipse(app.IsActive ? greenBrush : mutedDotBrush, innerLeft, dotY, dotSize, dotSize);

                g.DrawString(
                    app.AppDisplayName,
                    appTitleFont,
                    secondaryBrush,
                    new RectangleF(innerLeft + dotSize + S(9f), y + padY, innerWidth - dotSize - S(9f), S(22f)),
                    CreateTrimmedFormat());

                // Sanitized display label (defense-in-depth sanitize)
                var safeDisplayLabel = LockScreenPrivacy.SanitizeDisplayLabel(app.DisplayLabel);
                var labelY = y + padY + S(30f);
                g.DrawString(
                    safeDisplayLabel,
                    accountLabelFont,
                    primaryBrush,
                    new RectangleF(innerLeft, labelY, innerWidth, S(34f)),
                    CreateTrimmedFormat());

                var contentY = labelY + S(44f);

                if (!string.IsNullOrWhiteSpace(app.CooldownSummary))
                {
                    var pillText = $"Cooldown · {app.CooldownSummary}";
                    var pillSize = g.MeasureString(pillText, pillFont);
                    var pillW = Math.Min(innerWidth, pillSize.Width + S(22f));
                    var pillH = S(28f);
                    var pillRect = new RectangleF(innerLeft, contentY, pillW, pillH);
                    using (var pillPath = CreateRoundedRect(pillRect, S(14f)))
                    {
                        g.FillPath(amberBgBrush, pillPath);
                        g.DrawPath(amberBorderPen, pillPath);
                    }

                    g.DrawString(
                        pillText,
                        pillFont,
                        amberBrush,
                        new RectangleF(innerLeft + S(11f), contentY + S(5f), pillW - S(22f), pillH - S(6f)),
                        CreateTrimmedFormat());

                    contentY += pillH + S(10f);
                }
                else if (app.Usage5hRemainingPercent.HasValue || app.Usage7dRemainingPercent.HasValue)
                {
                    if (app.Usage5hRemainingPercent is { } fh)
                    {
                        DrawUsageBarRow(
                            g,
                            "5h",
                            fh,
                            innerLeft,
                            contentY,
                            innerWidth,
                            S(18f),
                            S(6f),
                            S(32f),
                            S(46f),
                            metricFont,
                            secondaryBrush,
                            trackBrush);
                        contentY += S(26f);
                    }

                    if (app.Usage7dRemainingPercent is { } wk)
                    {
                        DrawUsageBarRow(
                            g,
                            "7d",
                            wk,
                            innerLeft,
                            contentY,
                            innerWidth,
                            S(18f),
                            S(6f),
                            S(32f),
                            S(46f),
                            metricFont,
                            secondaryBrush,
                            trackBrush);
                        contentY += S(26f);
                    }
                }
                else
                {
                    var statusLine = app.IsActive ? "Active local profile" : "Ready";
                    g.DrawString(
                        statusLine,
                        subtleFont,
                        mutedBrush,
                        new RectangleF(innerLeft, contentY, innerWidth, S(20f)),
                        CreateTrimmedFormat());
                }

                if (!string.IsNullOrWhiteSpace(app.ResetTimeLabel))
                {
                    var resetY = y + cardHeight - padY - S(18f);
                    g.DrawString(
                        app.ResetTimeLabel,
                        subtleFont,
                        mutedBrush,
                        new RectangleF(innerLeft, resetY, innerWidth, S(20f)),
                        CreateTrimmedFormat());
                }
            }

            // Subtle footer
            const string footerText = "Local status · Display names only";
            var footerSize = g.MeasureString(footerText, footerFont);
            var footerY = cardsTop + cardHeight + S(12f);
            g.DrawString(footerText, footerFont, mutedBrush, (width - footerSize.Width) / 2f, footerY);

            using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                bitmap.Save(fs, ImageFormat.Png);
            }

            File.Move(tempPath, fullOutputPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // Best-effort temp cleanup.
                }
            }
        }
    }

    private static void DrawUsageBarRow(
        Graphics g,
        string label,
        int remainingPercent,
        float x,
        float y,
        float width,
        float rowHeight,
        float barHeight,
        float labelWidth,
        float percentWidth,
        Font font,
        Brush labelBrush,
        Brush trackBrush)
    {
        var clamped = Math.Clamp(remainingPercent, 0, 100);
        g.DrawString(label, font, labelBrush, x, y);

        var barX = x + labelWidth;
        var barW = Math.Max(40f, width - labelWidth - percentWidth);
        var barY = y + (rowHeight - barHeight) / 2f;
        var barRadius = barHeight / 2f;

        var trackRect = new RectangleF(barX, barY, barW, barHeight);
        using (var trackPath = CreateRoundedRect(trackRect, barRadius))
        {
            g.FillPath(trackBrush, trackPath);
        }

        if (clamped > 0)
        {
            var fillW = Math.Max(barHeight, barW * (clamped / 100f));
            var fillRect = new RectangleF(barX, barY, Math.Min(barW, fillW), barHeight);
            var fillColor = clamped > 30 ? GreenColor : (clamped >= 10 ? AmberColor : RedColor);
            using var fillBrush = new SolidBrush(fillColor);
            using var fillPath = CreateRoundedRect(fillRect, barRadius);
            g.FillPath(fillBrush, fillPath);
        }

        var pctText = $"{clamped}%";
        var pctSize = g.MeasureString(pctText, font);
        g.DrawString(pctText, font, labelBrush, x + width - pctSize.Width, y);
    }

    private static StringFormat CreateTrimmedFormat() =>
        new()
        {
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap
        };

    private static GraphicsPath CreateRoundedRect(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        var diameter = Math.Min(radius * 2f, Math.Min(bounds.Width, bounds.Height));
        if (diameter <= 0.5f)
        {
            path.AddRectangle(bounds);
            return path;
        }

        var arc = new RectangleF(bounds.Location, new SizeF(diameter, diameter));
        path.AddArc(arc, 180, 90);
        arc.X = bounds.Right - diameter;
        path.AddArc(arc, 270, 90);
        arc.Y = bounds.Bottom - diameter;
        path.AddArc(arc, 0, 90);
        arc.X = bounds.Left;
        path.AddArc(arc, 90, 90);
        path.CloseFigure();
        return path;
    }
}
