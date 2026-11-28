using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using SekiroModMerger.Core.Diff;

namespace SekiroModMerger.Gui;

public class HealthFindingVm {
    public string SeverityLabel { get; set; } = "";
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
    public Brush BadgeBg { get; set; } = Brushes.Transparent;
    public Brush BadgeFg { get; set; } = Brushes.White;
    public Brush BorderBrush { get; set; } = Brushes.Gray;
}

public partial class HealthCheckWindow : Window {
    public bool RequestAnalyze { get; private set; }

    public HealthCheckWindow(PreFlightReport report) {
        InitializeComponent();

        int crit = report.CriticalCount;
        int warn = report.Findings.Count(f => f.Severity == HealthSeverity.Warning);
        int good = report.Findings.Count(f => f.Severity == HealthSeverity.Good || f.Severity == HealthSeverity.Info);

        TxtTargetFolder.Text = $"Target: {report.ModEngine.RawOverrideDirectory}";
        if (crit > 0) {
            TxtHealthHeadline.Text = $"{crit} Critical issue{(crit == 1 ? "" : "s")} • {warn} warning{(warn == 1 ? "" : "s")}";
            TxtHealthHeadline.Foreground = BrushFromHex("#F58A8D");
        } else if (warn > 0) {
            TxtHealthHeadline.Text = $"{warn} Warning{(warn == 1 ? "" : "s")} detected • Ready to merge with review";
            TxtHealthHeadline.Foreground = BrushFromHex("#F5A524");
        } else {
            TxtHealthHeadline.Text = "All clear — No blocking issues detected";
            TxtHealthHeadline.Foreground = BrushFromHex("#3DD68C");
        }

        TxtHealthSub.Text = $"Checked {report.ModSummaries.Count} active mod(s)  •  {good} optimization / info note(s)  •  {report.WholeFileCollisions.Count} non-param file collision(s)";

        var ordered = report.Findings
            .OrderByDescending(f => (int)f.Severity)
            .Select(f => {
                var (label, bg, fg, bd) = f.Severity switch {
                    HealthSeverity.Critical => ("CRITICAL", "#2E1518", "#FF7B80", "#6B262B"),
                    HealthSeverity.Warning => ("WARNING", "#2A2112", "#F5A524", "#5A441A"),
                    HealthSeverity.Good => ("READY", "#12291E", "#3DD68C", "#24573D"),
                    _ => ("INFO", "#162231", "#6EA8FE", "#2A4A6F")
                };
                return new HealthFindingVm {
                    SeverityLabel = label,
                    Title = f.Title,
                    Detail = f.Detail,
                    BadgeBg = BrushFromHex(bg),
                    BadgeFg = BrushFromHex(fg),
                    BorderBrush = BrushFromHex(bd)
                };
            }).ToList();

        if (ordered.Count == 0) {
            ordered.Add(new HealthFindingVm {
                SeverityLabel = "READY",
                Title = "Clean mod setup",
                Detail = "No competing DLLs, script collisions, or legacy issues were found across your active mods.",
                BadgeBg = BrushFromHex("#12291E"),
                BadgeFg = BrushFromHex("#3DD68C"),
                BorderBrush = BrushFromHex("#24573D")
            });
        }

        ListFindings.ItemsSource = ordered;
        BtnOpenAnalyze.Visibility = report.ModSummaries.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static Brush BrushFromHex(string hex) =>
        new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));

    private void BtnOpenAnalyze_Click(object sender, RoutedEventArgs e) {
        RequestAnalyze = true;
        Close();
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
}
