using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using SekiroModMerger.Core.Diff;

namespace SekiroModMerger.Gui;

public partial class ReportWindow : Window {
    private readonly MergeSessionResult _session;
    private readonly List<MergeChangeEntry> _allChanges;
    private readonly ManualOverrideSet _workingOverrides;
    private readonly bool _isXRayMode;
    private bool _overridesDirty;

    public bool RequestReMerge { get; private set; }
    public ManualOverrideSet UpdatedOverrides => _workingOverrides;

    public ReportWindow(MergeSessionResult session, ManualOverrideSet? existingOverrides = null, bool isXRayMode = false) {
        InitializeComponent();
        _session = session;
        _allChanges = session.AllChanges ?? new List<MergeChangeEntry>();
        _workingOverrides = existingOverrides?.Clone() ?? new ManualOverrideSet();
        _isXRayMode = isXRayMode;

        if (_isXRayMode) {
            string modLabel = session.ModNames.FirstOrDefault() ?? "Mod";
            Title = $"Mod X-Ray Inspector — {modLabel} vs Vanilla 1.06";
            TxtWindowTitle.Text = $"Mod X-Ray Inspector — {modLabel}";
            PnlOverrideBar.Visibility = Visibility.Collapsed;
            TabConflicts.Visibility = Visibility.Collapsed;
            TabManual.Visibility = Visibility.Collapsed;
        }

        if (session.HealedLegacyMods != null && session.HealedLegacyMods.Count > 0) {
            BadgeHealed.Visibility = Visibility.Visible;
            TxtHealedBadge.Text = $"1.06 HEALED ({session.HealedLegacyMods.Count})";
            BadgeHealed.ToolTip = "Auto-upgraded pre-1.06 mod(s) onto Sekiro 1.06 GOTY: " + string.Join(", ", session.HealedLegacyMods);
        }

        BuildDynamicModColumns();
        PopulateSummary();
        PopulateTableDropdown();
        TxtRawLogs.Text = string.Join(Environment.NewLine, session.Logs);
        UpdateOverrideActionButtons();
        ApplyFilters();
    }

    private void BuildDynamicModColumns() {
        var modNames = _session.ModNames;
        if (modNames == null || modNames.Count == 0) {
            modNames = new List<string> { "Mod A", "Mod B" };
        }

        foreach (var c in _allChanges) {
            if (c.PerModValues == null || c.PerModValues.Count == 0) {
                c.PerModValues = new List<string> { c.ModAValue, c.ModBValue };
            }
            while (c.PerModValues.Count < modNames.Count) {
                c.PerModValues.Add(c.VanillaValue);
            }
        }

        // Insert 1 column per mod right after VANILLA (index 8 after adding DOMAIN)
        int insertIdx = 8;
        var monoFont = new FontFamily("Cascadia Mono, Consolas");
        for (int i = 0; i < modNames.Count; i++) {
            string headerTitle = $"[{i + 1:D2}] {modNames[i].ToUpperInvariant()}";
            var col = new DataGridTextColumn {
                Header = headerTitle,
                Binding = new System.Windows.Data.Binding($"PerModValues[{i}]"),
                Width = new DataGridLength(110),
                FontFamily = monoFont
            };
            GridChanges.Columns.Insert(insertIdx + i, col);
        }
    }

    private void PopulateSummary() {
        int total = _allChanges.Count;
        int clean = _allChanges.Count(c => c.Kind == ChangeKind.CleanMerge || c.Kind == ChangeKind.SmartMerged);
        int conflicts = _allChanges.Count(c => c.Kind == ChangeKind.ConflictResolved);
        int added = _allChanges.Count(c => c.Kind == ChangeKind.AddedRow);
        int tables = _allChanges.Select(c => c.TableName).Distinct(StringComparer.OrdinalIgnoreCase).Count();

        TxtCardTotal.Text = total.ToString("N0");
        TxtCardClean.Text = clean.ToString("N0");
        TxtCardConflicts.Text = conflicts.ToString("N0");
        TxtCardAdded.Text = added.ToString("N0");
        TxtCardTables.Text = tables.ToString("N0");

        TxtSubHeader.Text = $"{_session.CompletedAt:yyyy-MM-dd HH:mm:ss}  •  {_session.Duration.TotalSeconds:F2}s";
    }

    private void PopulateTableDropdown() {
        var tables = new List<string> { "All Tables / Files" };
        tables.AddRange(_allChanges.Select(c => c.TableName)
                                   .Where(t => !string.IsNullOrEmpty(t))
                                   .Distinct(StringComparer.OrdinalIgnoreCase)
                                   .OrderBy(t => t));
        CmbTable.ItemsSource = tables;
        CmbTable.SelectedIndex = 0;
    }

    private void ChkFriendlyNames_Changed(object sender, RoutedEventArgs e) {
        if (!IsLoaded || ColField == null) return;
        bool friendly = ChkFriendlyNames.IsChecked == true;
        ColField.Binding = new System.Windows.Data.Binding(friendly ? "FriendlyFieldName" : "FieldName");
        ColField.FontFamily = friendly
            ? new FontFamily("Segoe UI Variable Text, Segoe UI")
            : new FontFamily("Cascadia Mono, Consolas");
        ColField.FontWeight = friendly ? FontWeights.SemiBold : FontWeights.Normal;
        GridChanges.Items.Refresh();
    }

    private void Filter_Changed(object sender, RoutedEventArgs e) {
        if (!IsLoaded) return;
        ApplyFilters();
    }

    private void CmbTable_SelectionChanged(object sender, SelectionChangedEventArgs e) {
        if (!IsLoaded) return;
        ApplyFilters();
    }

    private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e) {
        TxtSearchPlaceholder.Visibility = string.IsNullOrEmpty(TxtSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
        ApplyFilters();
    }

    private void ApplyFilters() {
        if (TabLogs?.IsChecked == true) {
            PnlGrid.Visibility = Visibility.Collapsed;
            PnlRawLogs.Visibility = Visibility.Visible;
            TxtShowingCount.Text = $"{_session.Logs.Count} log lines";
            return;
        }

        PnlGrid.Visibility = Visibility.Visible;
        PnlRawLogs.Visibility = Visibility.Collapsed;

        IEnumerable<MergeChangeEntry> query = _allChanges;

        if (TabClean?.IsChecked == true) {
            query = query.Where(c => c.Kind == ChangeKind.CleanMerge || c.Kind == ChangeKind.SmartMerged);
        } else if (TabConflicts?.IsChecked == true) {
            query = query.Where(c => c.Kind == ChangeKind.ConflictResolved);
        } else if (TabManual?.IsChecked == true) {
            query = query.Where(c => c.ResolvedByManualOverride || HasActiveOverride(c));
        } else if (TabEventsAnims?.IsChecked == true) {
            query = query.Where(c => c.Domain == ChangeDomain.Event || c.Domain == ChangeDomain.Animation);
        } else if (TabFiles?.IsChecked == true) {
            query = query.Where(c => c.Domain == ChangeDomain.WholeFile);
        } else if (TabAdded?.IsChecked == true) {
            query = query.Where(c => c.Kind == ChangeKind.AddedRow);
        }

        if (CmbTable?.SelectedItem is string selectedTable && selectedTable != "All Tables / Files") {
            query = query.Where(c => c.TableName.Equals(selectedTable, StringComparison.OrdinalIgnoreCase));
        }

        string search = TxtSearch?.Text?.Trim() ?? "";
        if (!string.IsNullOrEmpty(search)) {
            query = query.Where(c =>
                c.RowID.ToString().Contains(search, StringComparison.OrdinalIgnoreCase) ||
                c.RowName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                c.TableName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                c.FieldName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                c.FriendlyFieldName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                c.CategoryDisplayName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                c.DomainBadge.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                c.SourceMod.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                c.Reason.Contains(search, StringComparison.OrdinalIgnoreCase));
        }

        var filtered = query.ToList();
        GridChanges.ItemsSource = filtered;
        TxtShowingCount.Text = $"Showing {filtered.Count:N0} of {_allChanges.Count:N0}";
    }

    // =========================================================================
    // INTERACTIVE CONFLICT STUDIO — SURGICAL OVERRIDE PICKER
    // =========================================================================

    private Dictionary<string, string>? GetOverrideDict(ChangeDomain domain) => domain switch {
        ChangeDomain.Param => _workingOverrides.ParamFieldOverrides,
        ChangeDomain.Event => _workingOverrides.EventOverrides,
        ChangeDomain.Animation => _workingOverrides.AnimationOverrides,
        ChangeDomain.WholeFile => _workingOverrides.FileOverrides,
        _ => null
    };

    private string? GetActiveOverrideValue(MergeChangeEntry entry) {
        if (string.IsNullOrWhiteSpace(entry.OverrideKey)) return null;
        var dict = GetOverrideDict(entry.Domain);
        if (dict != null && dict.TryGetValue(entry.OverrideKey, out var val)) return val;
        return null;
    }

    private bool HasActiveOverride(MergeChangeEntry entry) => GetActiveOverrideValue(entry) != null;

    private void GridChanges_SelectionChanged(object sender, SelectionChangedEventArgs e) {
        if (_isXRayMode) return;
        if (GridChanges.SelectedItem is not MergeChangeEntry entry || string.IsNullOrWhiteSpace(entry.OverrideKey)) {
            TxtSelectedEntryTitle.Text = "Click any row above to override its winner (Param Field, EMEVD Event, ANIBND/TAE Animation, or Whole File)";
            PnlOverrideChoices.Children.Clear();
            PnlOverrideChoices.Visibility = Visibility.Collapsed;
            return;
        }

        RebuildOverrideButtonsFor(entry);
    }

    private void RebuildOverrideButtonsFor(MergeChangeEntry entry) {
        string fieldLabel = ChkFriendlyNames.IsChecked == true ? entry.FriendlyFieldName : entry.FieldName;
        TxtSelectedEntryTitle.Text = entry.Domain == ChangeDomain.WholeFile
            ? $"File: {entry.FieldName}"
            : $"{entry.DomainBadge} • {entry.TableName} #{entry.RowID} ({entry.RowName}) — {fieldLabel}";

        PnlOverrideChoices.Children.Clear();
        PnlOverrideChoices.Visibility = Visibility.Visible;

        string? currentOverride = GetActiveOverrideValue(entry);

        // 1. Auto (Reset override)
        PnlOverrideChoices.Children.Add(MakeChoicePill(
            "Auto (Rule / Order)",
            isActive: currentOverride == null,
            accentHex: "#30343F",
            onClick: () => SetEntryOverride(entry, null, "(Auto)")));

        // 2. Vanilla revert (for Param, Event, Animation)
        if (entry.Domain != ChangeDomain.WholeFile) {
            PnlOverrideChoices.Children.Add(MakeChoicePill(
                $"Vanilla ({TrimPreview(entry.VanillaValue)})",
                isActive: string.Equals(currentOverride, ManualOverrideSet.VanillaToken, StringComparison.OrdinalIgnoreCase),
                accentHex: "#2A4A6F",
                onClick: () => SetEntryOverride(entry, ManualOverrideSet.VanillaToken, entry.VanillaValue)));
        }

        // 3. One pill per active mod
        var modNames = _session.ModNames ?? new List<string>();
        for (int i = 0; i < modNames.Count; i++) {
            string modName = modNames[i];
            string modVal = (entry.PerModValues != null && i < entry.PerModValues.Count) ? entry.PerModValues[i] : "";
            bool active = string.Equals(currentOverride, modName, StringComparison.OrdinalIgnoreCase);

            string pillText = string.IsNullOrWhiteSpace(modVal)
                ? $"[{i + 1:D2}] {modName}"
                : $"[{i + 1:D2}] {modName}: {TrimPreview(modVal)}";

            PnlOverrideChoices.Children.Add(MakeChoicePill(
                pillText,
                isActive: active,
                accentHex: "#E5484D",
                onClick: () => SetEntryOverride(entry, modName, modVal)));
        }
    }

    private Button MakeChoicePill(string label, bool isActive, string accentHex, Action onClick) {
        var btn = new Button {
            Style = (Style)FindResource("OverridePill"),
            Content = label,
            FontWeight = isActive ? FontWeights.Bold : FontWeights.SemiBold,
            Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(isActive ? "#FFFFFF" : "#D4D8E2")),
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(isActive ? accentHex : "#1D2029")),
            BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(isActive ? "#F06A6E" : "#30343F"))
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private void SetEntryOverride(MergeChangeEntry entry, string? targetModOrVanilla, string previewVal) {
        var dict = GetOverrideDict(entry.Domain);
        if (dict == null || string.IsNullOrWhiteSpace(entry.OverrideKey)) return;

        if (targetModOrVanilla == null) {
            dict.Remove(entry.OverrideKey);
            entry.ResolvedByManualOverride = false;
            entry.Reason = "Reset to automatic resolution (apply to re-merge)";
        } else {
            dict[entry.OverrideKey] = targetModOrVanilla;
            entry.ResolvedByManualOverride = true;
            entry.Kind = ChangeKind.ConflictResolved;
            string winnerLabel = targetModOrVanilla == ManualOverrideSet.VanillaToken ? "Vanilla" : targetModOrVanilla;
            entry.SourceMod = winnerLabel;
            if (!string.IsNullOrWhiteSpace(previewVal)) entry.FinalValue = previewVal;
            entry.Reason = $"Pending Manual Override: {winnerLabel} (click Apply & Re-Merge)";
        }

        _overridesDirty = true;
        UpdateOverrideActionButtons();
        RebuildOverrideButtonsFor(entry);
        GridChanges.Items.Refresh();
    }

    private void UpdateOverrideActionButtons() {
        int total = _workingOverrides.TotalCount;
        BtnClearOverrides.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;
        BtnApplyOverrides.IsEnabled = _overridesDirty;
        BtnApplyOverrides.Content = total > 0
            ? $"Apply & Re-Merge ({total})"
            : "Apply & Re-Merge";
    }

    private void BtnClearOverrides_Click(object sender, RoutedEventArgs e) {
        _workingOverrides.Clear();
        _overridesDirty = true;
        foreach (var c in _allChanges) {
            if (c.ResolvedByManualOverride) {
                c.ResolvedByManualOverride = false;
                c.Reason = "Manual override cleared (click Apply & Re-Merge)";
            }
        }
        UpdateOverrideActionButtons();
        if (GridChanges.SelectedItem is MergeChangeEntry entry && !string.IsNullOrWhiteSpace(entry.OverrideKey)) {
            RebuildOverrideButtonsFor(entry);
        }
        GridChanges.Items.Refresh();
    }

    private void BtnApplyOverrides_Click(object sender, RoutedEventArgs e) {
        RequestReMerge = true;
        Close();
    }

    private static string TrimPreview(string val) {
        if (string.IsNullOrEmpty(val)) return "—";
        return val.Length > 18 ? val[..17] + "…" : val;
    }

    private void BtnExportCsv_Click(object sender, RoutedEventArgs e) {
        var dlg = new SaveFileDialog {
            Title = "Export Merge Report",
            Filter = "CSV Report (*.csv)|*.csv|Text Report (*.txt)|*.txt",
            FileName = $"Sekiro_Merge_Report_{DateTime.Now:yyyyMMdd_HHmmss}.csv"
        };

        if (dlg.ShowDialog() != true) return;

        var modNames = (_session.ModNames != null && _session.ModNames.Count > 0)
            ? _session.ModNames
            : new List<string> { "ModA", "ModB" };

        var sb = new StringBuilder();
        string modHeaders = string.Join(",", modNames.Select((m, idx) => $"\"[{idx + 1:D2}] {EscapeCsv(m)}\""));
        sb.AppendLine($"Type,Domain,Category,Table,RowID,RowName,FriendlyField,RawField,Vanilla,{modHeaders},FinalResult,SourceMod,Reason,Timestamp");
        foreach (var c in _allChanges) {
            string modVals = string.Join(",", Enumerable.Range(0, modNames.Count).Select(idx => {
                string v = (c.PerModValues != null && idx < c.PerModValues.Count) ? c.PerModValues[idx] : "";
                return $"\"{EscapeCsv(v)}\"";
            }));
            sb.AppendLine($"\"{c.KindBadge}\",\"{c.DomainBadge}\",\"{EscapeCsv(c.CategoryDisplayName)}\",\"{EscapeCsv(c.TableName)}\",{c.RowID},\"{EscapeCsv(c.RowName)}\",\"{EscapeCsv(c.FriendlyFieldName)}\",\"{EscapeCsv(c.FieldName)}\",\"{EscapeCsv(c.VanillaValue)}\",{modVals},\"{EscapeCsv(c.FinalValue)}\",\"{EscapeCsv(c.SourceMod)}\",\"{EscapeCsv(c.Reason)}\",\"{c.Timestamp}\"");
        }
        try {
            File.WriteAllText(dlg.FileName, sb.ToString(), Encoding.UTF8);
            DarkDialog.Show($"Report exported successfully to:\n{dlg.FileName}", "Report Exported", MessageBoxButton.OK, MessageBoxImage.Information);
        } catch (Exception ex) {
            DarkDialog.Show($"Could not export report:\n{ex.Message}\n\nMake sure the file is not open in another program.", "Export Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static string EscapeCsv(string val) => (val ?? "").Replace("\"", "\"\"");

    private void BtnMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void BtnMaximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_StateChanged(object sender, EventArgs e) {
        if (RootBorder != null) {
            bool max = WindowState == WindowState.Maximized;
            RootBorder.BorderThickness = max ? new Thickness(0) : new Thickness(1);
            RootBorder.Margin = max ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
        }
    }
}
