using DiagnosticoWin.Core.Localization;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DiagnosticoWin.Core.Monitoring;

namespace DiagnosticoWin.App;

/// <summary>Gráfico simples de média (linha forte) e pico (linha clara) por bloco de 5 minutos.</summary>
public sealed class PerfChart : FrameworkElement
{
    public static readonly DependencyProperty BucketsProperty = DependencyProperty.Register(nameof(Buckets),
        typeof(IReadOnlyList<PerfBucket>), typeof(PerfChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty MetricProperty = DependencyProperty.Register(nameof(Metric),
        typeof(string), typeof(PerfChart), new FrameworkPropertyMetadata("CPU", FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<PerfBucket>? Buckets { get => (IReadOnlyList<PerfBucket>?)GetValue(BucketsProperty); set => SetValue(BucketsProperty, value); }
    public string Metric { get => (string)GetValue(MetricProperty); set => SetValue(MetricProperty, value); }

    const double Left = 44, Bottom = 24, Top = 8, Right = 8;
    static readonly Typeface Font = new("Segoe UI");
    readonly ToolTip tip = new() { Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse };

    public PerfChart() { ToolTip = tip; ToolTipService.SetInitialShowDelay(this, 0); }

    public static (Func<PerfBucket, double> avg, Func<PerfBucket, double> peak, string unit, bool percent) Selector(string metric) => metric switch
    {
        "RAM" => (b => b.RamAvg, b => b.RamMax, "%", true),
        "GPU" => (b => b.GpuAvg, b => b.GpuMax, "%", true),
        "Memória de vídeo" => (b => b.VramMaxGb, b => b.VramMaxGb, " GB", false),
        "Disco" => (b => b.DiskAvg, b => b.DiskMax, "%", true),
        "Rede (download)" => (b => b.NetDownMax, b => b.NetDownMax, " MB/s", false),
        "Rede (upload)" => (b => b.NetUpMax, b => b.NetUpMax, " MB/s", false),
        _ => (b => b.CpuAvg, b => b.CpuMax, "%", true)
    };

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));
        var data = Buckets;
        var (avg, peak, unit, percent) = Selector(Metric);
        double plotW = w - Left - Right, plotH = h - Top - Bottom;
        if (plotW < 20 || plotH < 20) return;

        double max = percent ? 100 : Math.Max(1, (data?.Count > 0 ? data.Max(peak) : 1) * 1.15);
        var grid = new Pen(new SolidColorBrush(Color.FromRgb(0xE5, 0xE7, 0xEB)), 1);
        var label = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80));
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        for (int i = 0; i <= 4; i++)
        {
            double y = Top + plotH - plotH * i / 4;
            dc.DrawLine(grid, new Point(Left, y), new Point(w - Right, y));
            var txt = new FormattedText((max * i / 4).ToString(percent ? "0" : "0.#") + (percent ? "%" : ""), CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, Font, 11, label, dpi);
            dc.DrawText(txt, new Point(Left - txt.Width - 6, y - txt.Height / 2));
        }

        if (data == null || data.Count == 0)
        {
            var t = new FormattedText(L.T("Ainda não há registros neste período. O app grava enquanto estiver aberto (ou na bandeja)."),
                CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Font, 13, label, dpi);
            dc.DrawText(t, new Point(Left + 12, Top + plotH / 2 - 10));
            return;
        }

        DateTime t0 = data[0].Start, t1 = data[^1].Start.AddMinutes(5);
        double span = Math.Max(1, (t1 - t0).TotalSeconds);
        double X(DateTime t) => Left + plotW * (t - t0).TotalSeconds / span;
        double Y(double v) => Top + plotH - plotH * Math.Min(v, max) / max;

        // Eixo de tempo: ~6 marcas.
        for (int i = 0; i <= 5; i++)
        {
            var t = t0.AddSeconds(span * i / 5);
            var txt = new FormattedText(span > 36 * 3600 ? t.ToString(L.ShortDateTimeFormat) : t.ToString("HH:mm"), CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, Font, 11, label, dpi);
            double x = Math.Min(Math.Max(X(t) - txt.Width / 2, Left), w - Right - txt.Width);
            dc.DrawText(txt, new Point(x, h - Bottom + 5));
        }

        // Linhas quebram onde o app estava fechado (intervalo maior que 15 min).
        DrawSeries(dc, data, peak, X, Y, new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0xF9, 0x73, 0x16)), 1.2));
        DrawSeries(dc, data, avg, X, Y, new Pen(new SolidColorBrush(Color.FromRgb(0x1E, 0x40, 0xAF)), 1.8));

        var legend = new FormattedText(L.T("— média   "), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Font, 11,
            new SolidColorBrush(Color.FromRgb(0x1E, 0x40, 0xAF)), dpi);
        var legend2 = new FormattedText(L.T("— pico"), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Font, 11,
            new SolidColorBrush(Color.FromRgb(0xF9, 0x73, 0x16)), dpi);
        dc.DrawText(legend, new Point(w - Right - legend.Width - legend2.Width - 4, Top));
        dc.DrawText(legend2, new Point(w - Right - legend2.Width - 4, Top));
    }

    static void DrawSeries(DrawingContext dc, IReadOnlyList<PerfBucket> data, Func<PerfBucket, double> f,
        Func<DateTime, double> X, Func<double, double> Y, Pen pen)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            for (int i = 0; i < data.Count; i++)
            {
                var p = new Point(X(data[i].Start.AddMinutes(2.5)), Y(f(data[i])));
                bool gap = i == 0 || (data[i].Start - data[i - 1].Start).TotalMinutes > 15;
                if (gap) ctx.BeginFigure(p, false, false); else ctx.LineTo(p, true, true);
            }
        }
        geo.Freeze();
        dc.DrawGeometry(null, pen, geo);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var data = Buckets;
        if (data == null || data.Count == 0) { tip.IsOpen = false; return; }
        double x = e.GetPosition(this).X;
        DateTime t0 = data[0].Start, t1 = data[^1].Start.AddMinutes(5);
        double plotW = ActualWidth - Left - Right;
        var t = t0.AddSeconds((t1 - t0).TotalSeconds * Math.Clamp((x - Left) / plotW, 0, 1));
        var b = data.OrderBy(d => Math.Abs((d.Start.AddMinutes(2.5) - t).TotalSeconds)).First();
        var (avg, peak, unit, _) = Selector(Metric);
        string extra = Metric switch
        {
            "CPU" when b.CpuPeakProcess != "" => "\n" + L.T("Programa no pico: {0} ({1:0}%)", b.CpuPeakProcess, b.CpuPeakProcessPct),
            "RAM" when b.RamPeakProcess != "" => "\n" + L.T("Usando {0:0.0} GB · maior programa: {1} ({2:0.0} GB)", b.RamMaxGb, b.RamPeakProcess, b.RamPeakProcessGb),
            _ => ""
        };
        tip.Content = $"{b.Start.ToString(L.ShortDateTimeFormat)}–{b.Start.AddMinutes(5):HH:mm}\n" + L.T("{0}: média {1}{2} · pico {3}{2}", L.T(Metric), avg(b).ToString("0.#"), unit, peak(b).ToString("0.#")) + extra;
        tip.IsOpen = true;
    }

    protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); tip.IsOpen = false; }
}
