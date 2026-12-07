using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using SekiroModMerger.Core.Diff;
using SekiroModMerger.Core.Integrity;
using SekiroModMerger.Core.Oodle;
using SekiroModMerger.Core.Vfs;

namespace SekiroModMerger.Gui;

public class ModItem : System.ComponentModel.INotifyPropertyChanged {
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    private void Notify(string prop) => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(prop));

    private int _index;
    public int Index {
        get => _index;
        set {
            if (_index != value) {
                _index = value;
                Notify(nameof(Index));
                Notify(nameof(IndexFormatted));
            }
        }
    }
    public string IndexFormatted => Index.ToString("D2");

    private bool _isEnabled = true;
    public bool IsEnabled {
        get => _isEnabled;
        set {
            if (_isEnabled != value) {
                _isEnabled = value;
                Notify(nameof(IsEnabled));
                Notify(nameof(CardOpacity));
            }
        }
    }
    public double CardOpacity => IsEnabled ? 1.0 : 0.42;
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";

    private List<string> _tags = new();
    public List<string> Tags {
        get => _tags;
        set {
            _tags = value;
            Notify(nameof(Tags));
        }
    }

    public void ScanContents(byte[]? vanillaGameParamBytes = null) {
        var tags = new List<string>();
        var overhaul = ModEngineInspector.DetectOverhaulByName(Path);
        if (overhaul.IsOverhaul) tags.Add("OVERHAUL");

        if (Directory.Exists(Path)) {
            var gpFiles = Directory.GetFiles(Path, "gameparam.parambnd.dcx", SearchOption.AllDirectories);
            if (gpFiles.Length > 0) {
                if (vanillaGameParamBytes != null && vanillaGameParamBytes.Length > 0) {
                    try {
                        var leg = ParamMerger.InspectLegacyGameParam(File.ReadAllBytes(gpFiles[0]), vanillaGameParamBytes);
                        if (leg.IsLegacyPre106) tags.Add("1.06 HEAL");
                    } catch { }
                }
                tags.Add("PARAM");
            }
            if (Directory.GetFiles(Path, "graphicsconfig.parambnd.dcx", SearchOption.AllDirectories).Length > 0) tags.Add("GFX");
            if (Directory.GetFiles(Path, "*.anibnd*", SearchOption.AllDirectories).Length > 0) tags.Add("ANIBND");
            if (Directory.GetFiles(Path, "*.emevd*", SearchOption.AllDirectories).Length > 0) tags.Add("EVENT");
            if (Directory.GetFiles(Path, "*.msgbnd*", SearchOption.AllDirectories).Length > 0) tags.Add("MSG");
            if (Directory.GetFiles(Path, "*.msb*", SearchOption.AllDirectories).Length > 0) tags.Add("MSB");
            if (Directory.GetFiles(Path, "*.talkesdbnd*", SearchOption.AllDirectories).Length > 0) tags.Add("ESD");
            if (Directory.GetFiles(Path, "*.tpf*", SearchOption.AllDirectories).Length > 0 ||
                Directory.GetFiles(Path, "*.partsbnd*", SearchOption.AllDirectories).Length > 0) tags.Add("TPF");
            if (Directory.GetFiles(Path, "*.hks", SearchOption.AllDirectories).Length > 0) tags.Add("HKS");
            if (Directory.GetFiles(Path, "*.dll", SearchOption.AllDirectories).Length > 0) tags.Add("DLL");
            if (tags.Count == 0) tags.Add("DIR");
        } else if (File.Exists(Path)) {
            string ext = System.IO.Path.GetExtension(Path).ToUpperInvariant().TrimStart('.');
            tags.Add(string.IsNullOrEmpty(ext) ? "ARCHIVE" : ext);
        }

        Tags = tags;
    }
}

public partial class MainWindow : Window {
    public ObservableCollection<ModItem> ModItems { get; set; } = new();
    private MergeSessionResult? _lastSessionResult;
    private string? _lastOutputDir;
    private bool _lastWasDryRun = true;
    private string? _lastExtraBaseModPath;

    private CategoryRuleSet _categoryRules = new();
    private ManualOverrideSet _manualOverrides = new();
    private ModEngineStatus _modEngineStatus = new();

    private List<MergerProfile> _profiles = new();
    private string _activeProfileName = "Default";
    private bool _suppressProfileSwitch;

    private Point _dragStartPoint;
    private bool _dragStartedOnHandle;
    private Storyboard? _spinnerStoryboard;

    private string? _cachedVanillaGameParamDir;
    private byte[]? _cachedVanillaGameParamBytes;

    private static string LegacySessionFilePath => System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "session.json");

    private byte[]? GetVanillaGameParamBytes() {
        string dir = TxtGamePath.Text.Trim();
        if (string.Equals(_cachedVanillaGameParamDir, dir, StringComparison.OrdinalIgnoreCase) && _cachedVanillaGameParamBytes != null) {
            return _cachedVanillaGameParamBytes;
        }
        OodleCompressor.EnsureLoaded(dir);
        _cachedVanillaGameParamDir = dir;
        _cachedVanillaGameParamBytes = SekiroModMergerEngine.ResolveVanillaFileOptional(dir, "param/gameparam/gameparam.parambnd.dcx");
        return _cachedVanillaGameParamBytes;
    }

    public MainWindow() {
        InitializeComponent();
        ListMods.ItemsSource = ModItems;
        InitializeDefaults();
    }

    private void InitializeDefaults() {
        string? sekiroPath = SekiroLocator.DetectSekiroPath();
        if (!string.IsNullOrEmpty(sekiroPath)) {
            SetGamePath(sekiroPath);
            Log($"Detected Sekiro installation: {sekiroPath}");
        } else {
            SetGamePath(@"C:\Program Files (x86)\Steam\steamapps\common\Sekiro");
            Log("Sekiro path could not be auto-detected. Click 'Change…' to select your Sekiro folder.");
        }

        LoadProfilesAndApplyActive();
        UpdateModCount();
        UpdatePriorityExplanation();
        UpdateCategoryRulesBadge();
        UpdateManualOverridesBadge();
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e) {
        SaveActiveProfile();
    }

    // =========================================================================
    // PROFILE MANAGER (PERSISTENT ACROSS UPDATES)
    // =========================================================================

    private void LoadProfilesAndApplyActive() {
        (_profiles, _activeProfileName) = ProfileManager.LoadAll(LegacySessionFilePath);
        RefreshProfileCombo();
        var active = _profiles.FirstOrDefault(p => p.Name.Equals(_activeProfileName, StringComparison.OrdinalIgnoreCase)) ?? _profiles[0];
        ApplyProfileToUi(active);
    }

    private void RefreshProfileCombo() {
        _suppressProfileSwitch = true;
        try {
            CmbProfiles.ItemsSource = _profiles.Select(p => p.Name).ToList();
            CmbProfiles.SelectedItem = _activeProfileName;
        } finally {
            _suppressProfileSwitch = false;
        }
    }

    private MergerProfile CaptureCurrentUiAsProfile(string name) {
        return new MergerProfile {
            Name = name,
            GamePath = TxtGamePath.Text.Trim(),
            Policy = RbLower.IsChecked == true ? "Lower" : "Higher",
            IncludeNonParam = ChkIncludeNonParam.IsChecked == true,
            Mods = ModItems.Select(m => new SavedModEntry { Path = m.Path, IsEnabled = m.IsEnabled }).ToList(),
            CategoryRules = _categoryRules.WinnerByCategory
                .Where(kv => !string.IsNullOrWhiteSpace(kv.Value))
                .ToDictionary(kv => kv.Key.ToString(), kv => kv.Value, StringComparer.OrdinalIgnoreCase),
            ManualOverrides = _manualOverrides.Clone()
        };
    }

    private void SaveActiveProfile() {
        try {
            var captured = CaptureCurrentUiAsProfile(_activeProfileName);
            int idx = _profiles.FindIndex(p => p.Name.Equals(_activeProfileName, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) _profiles[idx] = captured;
            else _profiles.Add(captured);

            ProfileManager.SaveProfile(captured);
            ProfileManager.SaveIndex(_activeProfileName, _profiles.Select(p => p.Name));
        } catch { }
    }

    private void ApplyProfileToUi(MergerProfile profile) {
        _activeProfileName = profile.Name;

        if (!string.IsNullOrWhiteSpace(profile.GamePath) && Directory.Exists(profile.GamePath)) {
            SetGamePath(profile.GamePath);
        }

        RbLower.IsChecked = !string.Equals(profile.Policy, "Higher", StringComparison.OrdinalIgnoreCase);
        RbHigher.IsChecked = string.Equals(profile.Policy, "Higher", StringComparison.OrdinalIgnoreCase);
        ChkIncludeNonParam.IsChecked = profile.IncludeNonParam;

        ModItems.Clear();
        int restored = 0;
        foreach (var entry in profile.Mods ?? new List<SavedModEntry>()) {
            if (string.IsNullOrWhiteSpace(entry.Path)) continue;
            if (!Directory.Exists(entry.Path) && !File.Exists(entry.Path)) continue;
            if (ModItems.Any(m => m.Path.Equals(entry.Path, StringComparison.OrdinalIgnoreCase))) continue;

            string name = System.IO.Path.GetFileName(entry.Path);
            if (string.IsNullOrEmpty(name)) name = entry.Path;
            var item = new ModItem { Index = ModItems.Count + 1, Name = name, Path = entry.Path, IsEnabled = entry.IsEnabled };
            item.ScanContents(GetVanillaGameParamBytes());
            ModItems.Add(item);
            restored++;
        }

        _categoryRules = new CategoryRuleSet();
        if (profile.CategoryRules != null) {
            foreach (var kv in profile.CategoryRules) {
                if (Enum.TryParse<GameplayCategory>(kv.Key, true, out var cat) && !string.IsNullOrWhiteSpace(kv.Value)) {
                    _categoryRules.WinnerByCategory[cat] = kv.Value;
                }
            }
        }

        _manualOverrides = profile.ManualOverrides?.Clone() ?? new ManualOverrideSet();

        UpdateModCount();
        UpdatePriorityExplanation();
        UpdateCategoryRulesBadge();
        UpdateManualOverridesBadge();

        if (restored > 0 || _categoryRules.ActiveRuleCount > 0 || _manualOverrides.TotalCount > 0) {
            Log($"Loaded profile '{profile.Name}': {restored} mod(s), {_categoryRules.ActiveRuleCount} category rule(s), {_manualOverrides.TotalCount} manual override(s).");
        }
    }

    private void CmbProfiles_SelectionChanged(object sender, SelectionChangedEventArgs e) {
        if (_suppressProfileSwitch) return;
        if (CmbProfiles.SelectedItem is not string selectedName) return;
        if (selectedName.Equals(_activeProfileName, StringComparison.OrdinalIgnoreCase)) return;

        SaveActiveProfile();
        var target = _profiles.FirstOrDefault(p => p.Name.Equals(selectedName, StringComparison.OrdinalIgnoreCase));
        if (target != null) {
            ApplyProfileToUi(target);
            ProfileManager.SaveIndex(_activeProfileName, _profiles.Select(p => p.Name));
        }
    }

    private void BtnProfileNew_Click(object sender, RoutedEventArgs e) {
        string? name = DarkInputDialog.Show(this, "New Profile", "Create a new blank mod profile (e.g. 'Resurrection Run' or 'Malevolence + QoL'):", "");
        if (string.IsNullOrWhiteSpace(name)) return;

        SaveActiveProfile();
        string unique = ProfileManager.MakeUniqueName(name, _profiles.Select(p => p.Name));
        var fresh = new MergerProfile {
            Name = unique,
            GamePath = TxtGamePath.Text.Trim(),
            Policy = "Lower",
            IncludeNonParam = true
        };
        _profiles.Add(fresh);
        ProfileManager.SaveProfile(fresh);
        _activeProfileName = unique;
        RefreshProfileCombo();
        ApplyProfileToUi(fresh);
        ProfileManager.SaveIndex(_activeProfileName, _profiles.Select(p => p.Name));
        Log($"Created new profile: {unique}");
    }

    private void BtnProfileDuplicate_Click(object sender, RoutedEventArgs e) {
        SaveActiveProfile();
        var current = _profiles.FirstOrDefault(p => p.Name.Equals(_activeProfileName, StringComparison.OrdinalIgnoreCase));
        if (current == null) return;

        string suggested = ProfileManager.MakeUniqueName(current.Name + " Copy", _profiles.Select(p => p.Name));
        string? name = DarkInputDialog.Show(this, "Duplicate Profile", $"Name for the duplicate of '{current.Name}':", suggested);
        if (string.IsNullOrWhiteSpace(name)) return;

        string unique = ProfileManager.MakeUniqueName(name, _profiles.Select(p => p.Name));
        var copy = current.CloneAs(unique);
        _profiles.Add(copy);
        ProfileManager.SaveProfile(copy);
        _activeProfileName = unique;
        RefreshProfileCombo();
        ApplyProfileToUi(copy);
        ProfileManager.SaveIndex(_activeProfileName, _profiles.Select(p => p.Name));
        Log($"Duplicated profile '{current.Name}' -> '{unique}'");
    }

    private void BtnProfileRename_Click(object sender, RoutedEventArgs e) {
        SaveActiveProfile();
        string oldName = _activeProfileName;
        string? newName = DarkInputDialog.Show(this, "Rename Profile", $"Enter a new name for profile '{oldName}':", oldName);
        if (string.IsNullOrWhiteSpace(newName) || newName.Equals(oldName, StringComparison.OrdinalIgnoreCase)) return;

        string unique = ProfileManager.MakeUniqueName(newName, _profiles.Where(p => !p.Name.Equals(oldName, StringComparison.OrdinalIgnoreCase)).Select(p => p.Name));
        var prof = _profiles.FirstOrDefault(p => p.Name.Equals(oldName, StringComparison.OrdinalIgnoreCase));
        if (prof == null) return;

        ProfileManager.DeleteProfileFile(oldName);
        prof.Name = unique;
        _activeProfileName = unique;
        ProfileManager.SaveProfile(prof);
        ProfileManager.SaveIndex(_activeProfileName, _profiles.Select(p => p.Name));
        RefreshProfileCombo();
        Log($"Renamed profile '{oldName}' -> '{unique}'");
    }

    private void BtnProfileDelete_Click(object sender, RoutedEventArgs e) {
        if (_profiles.Count <= 1) {
            DarkDialog.Show("You must keep at least one profile.", "Cannot Delete Profile", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var confirm = DarkDialog.Show(
            $"Delete profile '{_activeProfileName}'?\n\nYour original mod files on disk will NOT be affected.",
            "Delete Profile", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        string deleting = _activeProfileName;
        _profiles.RemoveAll(p => p.Name.Equals(deleting, StringComparison.OrdinalIgnoreCase));
        ProfileManager.DeleteProfileFile(deleting);

        var next = _profiles[0];
        _activeProfileName = next.Name;
        RefreshProfileCombo();
        ApplyProfileToUi(next);
        ProfileManager.SaveIndex(_activeProfileName, _profiles.Select(p => p.Name));
        Log($"Deleted profile: {deleting}");
    }

    private void UpdateCategoryRulesBadge() {
        if (TxtCatRulesCount == null || BadgeCatRules == null) return;
        int count = _categoryRules.ActiveRuleCount;
        if (count > 0) {
            TxtCatRulesCount.Text = $"{count} active";
            TxtCatRulesCount.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F58A8D"));
            BadgeCatRules.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#2A1618"));
            BadgeCatRules.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#5A2629"));
        } else {
            TxtCatRulesCount.Text = "Auto";
            TxtCatRulesCount.Foreground = (Brush)FindResource("TextMid");
            BadgeCatRules.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#20232C"));
            BadgeCatRules.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#30343F"));
        }
    }

    private void UpdateManualOverridesBadge() {
        if (PnlManualOverrides == null || TxtManualOverridesCount == null) return;
        int count = _manualOverrides.TotalCount;
        PnlManualOverrides.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TxtManualOverridesCount.Text = $"{count} surgical override{(count == 1 ? "" : "s")}";
    }

    private void BtnClearManualOverrides_Click(object sender, RoutedEventArgs e) {
        _manualOverrides.Clear();
        UpdateManualOverridesBadge();
        SaveActiveProfile();
        Log("Cleared all surgical manual overrides for current profile.");
    }

    // === Window Chrome Controls ===
    private void BtnMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void BtnMaximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_StateChanged(object sender, EventArgs e) {
        bool max = WindowState == WindowState.Maximized;
        if (RootBorder != null) {
            RootBorder.BorderThickness = max ? new Thickness(0) : new Thickness(1);
            RootBorder.Margin = max ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
        }
        if (MaximizeIcon != null && RestoreIcon != null && BtnMaximize != null) {
            MaximizeIcon.Visibility = max ? Visibility.Collapsed : Visibility.Visible;
            RestoreIcon.Visibility = max ? Visibility.Visible : Visibility.Collapsed;
            BtnMaximize.ToolTip = max ? "Restore" : "Maximize";
        }
    }

    private void SetGamePath(string path) {
        TxtGamePath.Text = path;
        bool exists = Directory.Exists(path);
        _cachedVanillaGameParamDir = null;
        _cachedVanillaGameParamBytes = null;
        if (exists) {
            OodleCompressor.EnsureLoaded(path);
        }
        PathDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(exists ? "#3DD68C" : "#E5484D"));
        TxtGameStatus.Text = exists ? "Sekiro found" : "Folder not found";

        _modEngineStatus = ModEngineInspector.Inspect(path);
        bool hasBdt = exists && BdtVanillaProvider.HasArchives(path);
        if (BadgeBdtReady != null) {
            BadgeBdtReady.Visibility = hasBdt ? Visibility.Visible : Visibility.Collapsed;
        }

        if (!exists) {
            TxtModEngineStatus.Text = "Select game folder";
            ModEngineIcon.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E5484D"));
        } else if (_modEngineStatus.HasDinput8Dll || _modEngineStatus.HasModEngineIni) {
            if (_modEngineStatus.IsCustomOverrideFolder) {
                TxtModEngineStatus.Text = $"Target: {_modEngineStatus.RawOverrideDirectory}";
                TxtModEngineStatus.ToolTip = $"Auto-detected from modengine.ini -> {_modEngineStatus.ResolvedModsFolder}";
            } else {
                TxtModEngineStatus.Text = "Mod Engine (\\mods)";
                TxtModEngineStatus.ToolTip = "Standard Mod Engine 1 setup detected";
            }
            ModEngineIcon.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#3DD68C"));
        } else {
            TxtModEngineStatus.Text = "Mod Engine 1 not found (me3 ok)";
            ModEngineIcon.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F5A524"));
        }
    }

    private void Log(string message) {
        Dispatcher.Invoke(() => {
            string line = $"[{DateTime.Now:HH:mm:ss}] {message}";
            TxtLogs.AppendText(line + "\n");
            TxtLogs.ScrollToEnd();
            TxtLastLog.Text = message;
        });
    }

    public void UpdateModCount() {
        int total = ModItems.Count;
        int enabled = ModItems.Count(m => m.IsEnabled);
        TxtModCount.Text = enabled == total
            ? $"{total} mod{(total == 1 ? "" : "s")}"
            : $"{enabled}/{total} active";
        PnlEmpty.Visibility = total == 0 ? Visibility.Visible : Visibility.Collapsed;
        BtnClear.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;

        for (int i = 0; i < ModItems.Count; i++) {
            ModItems[i].Index = i + 1;
        }
    }

    private void RowEnabled_Click(object sender, RoutedEventArgs e) {
        UpdateModCount();
        SaveActiveProfile();
    }

    private ConflictPolicy GetPolicy() => RbLower.IsChecked == true ? ConflictPolicy.PreferModB : ConflictPolicy.PreferModA;

    private void PolicyRadio_Changed(object sender, RoutedEventArgs e) => UpdatePriorityExplanation();

    private void UpdatePriorityExplanation() {
        if (TxtPriorityExplanation == null || TxtOrderHint == null) return;
        bool bottomWins = RbLower?.IsChecked == true;
        TxtPriorityExplanation.Text = bottomWins
            ? "If two mods edit the same value, the lower one in the list is kept."
            : "If two mods edit the same value, the higher one in the list is kept.";
        TxtOrderHint.Text = bottomWins
            ? "Drag rows to reorder. Lower mods override mods above them."
            : "Drag rows to reorder. Higher mods override mods below them.";
    }

    // === Drag-and-Drop Reorder inside ListMods (Grip Handle Only) ===
    private static bool IsInsideDragHandle(DependencyObject? dep) {
        while (dep != null) {
            if (dep is FrameworkElement fe && fe.Tag as string == "DragHandle") return true;
            dep = VisualTreeHelper.GetParent(dep);
        }
        return false;
    }

    private void ListMods_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e) {
        _dragStartPoint = e.GetPosition(null);
        _dragStartedOnHandle = IsInsideDragHandle(e.OriginalSource as DependencyObject);
    }

    private void ListMods_PreviewMouseMove(object sender, MouseEventArgs e) {
        if (e.LeftButton != MouseButtonState.Pressed || !_dragStartedOnHandle) return;
        Point pos = e.GetPosition(null);
        Vector diff = _dragStartPoint - pos;
        if (Math.Abs(diff.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(diff.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        if (e.OriginalSource is DependencyObject dep) {
            var itemContainer = FindAncestor<ListBoxItem>(dep);
            if (itemContainer != null && itemContainer.DataContext is ModItem mod) {
                _dragStartedOnHandle = false;
                DragDrop.DoDragDrop(itemContainer, new DataObject(typeof(ModItem), mod), DragDropEffects.Move);
            }
        }
    }

    private void ListMods_DragOver(object sender, DragEventArgs e) {
        if (e.Data.GetDataPresent(typeof(ModItem))) {
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
        }
    }

    private void ListMods_Drop(object sender, DragEventArgs e) {
        if (e.Data.GetDataPresent(typeof(ModItem)) && e.Data.GetData(typeof(ModItem)) is ModItem dropped) {
            int oldIdx = ModItems.IndexOf(dropped);
            int newIdx = ModItems.Count - 1;
            if (e.OriginalSource is DependencyObject dep) {
                var targetContainer = FindAncestor<ListBoxItem>(dep);
                if (targetContainer != null && targetContainer.DataContext is ModItem targetMod) {
                    newIdx = ModItems.IndexOf(targetMod);
                }
            }
            if (oldIdx >= 0 && newIdx >= 0 && oldIdx != newIdx) {
                ModItems.Move(oldIdx, newIdx);
                UpdateModCount();
                ListMods.SelectedIndex = newIdx;
                SaveActiveProfile();
            }
            e.Handled = true;
        }
    }

    private static T? FindAncestor<T>(DependencyObject current) where T : DependencyObject {
        while (current != null) {
            if (current is T match) return match;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    // === Row Hover Actions (X-Ray, Move Up/Down, Remove) ===
    private async void RowXRay_Click(object sender, RoutedEventArgs e) {
        if (sender is not Button btn || btn.DataContext is not ModItem item) return;

        string? paramDefs = SekiroLocator.DetectParamDefsPath();
        if (string.IsNullOrEmpty(paramDefs)) {
            DarkDialog.Show("Could not find Sekiro Paramdex definitions directory.", "Missing Definitions", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        string vanillaDir = TxtGamePath.Text.Trim();
        SetBusy(true, $"X-Ray inspecting {item.Name}…", "Comparing every param, event, and animation against Vanilla 1.06");
        MergeSessionResult? xrayResult = null;
        try {
            xrayResult = await Task.Run(() => {
                var multi = new MultiModMerger(paramDefs);
                return multi.InspectSingleModXRay(vanillaDir, item.Path, msg => Log(msg));
            });
        } catch (Exception ex) {
            Log($"[ERROR] X-Ray inspection failed: {ex.Message}");
            DarkDialog.Show($"Could not inspect mod:\n{ex.Message}", "X-Ray Error", MessageBoxButton.OK, MessageBoxImage.Error);
        } finally {
            SetBusy(false, "Ready", "Add mods, then analyze or merge.");
        }

        if (xrayResult != null) {
            var win = new ReportWindow(xrayResult, null, isXRayMode: true) { Owner = this };
            win.ShowDialog();
        }
    }

    private void RowMoveUp_Click(object sender, RoutedEventArgs e) {
        if (sender is Button btn && btn.DataContext is ModItem item) {
            int idx = ModItems.IndexOf(item);
            if (idx > 0) { ModItems.Move(idx, idx - 1); UpdateModCount(); ListMods.SelectedIndex = idx - 1; SaveActiveProfile(); }
        }
    }

    private void RowMoveDown_Click(object sender, RoutedEventArgs e) {
        if (sender is Button btn && btn.DataContext is ModItem item) {
            int idx = ModItems.IndexOf(item);
            if (idx >= 0 && idx < ModItems.Count - 1) { ModItems.Move(idx, idx + 1); UpdateModCount(); ListMods.SelectedIndex = idx + 1; SaveActiveProfile(); }
        }
    }

    private void RowRemove_Click(object sender, RoutedEventArgs e) {
        if (sender is Button btn && btn.DataContext is ModItem item) {
            string removedCleanName = MultiModMerger.GetCleanModDisplayName(item.Path);
            ModItems.Remove(item);
            PruneStaleRulesAndOverrides(removedCleanName);
            UpdateModCount();
            SaveActiveProfile();
            Log($"Removed mod: {item.Name}");
        }
    }

    private void PruneStaleRulesAndOverrides(string removedModName) {
        var stale = _categoryRules.WinnerByCategory
            .Where(kv => kv.Value.Equals(removedModName, StringComparison.OrdinalIgnoreCase))
            .Select(kv => kv.Key)
            .ToList();
        if (stale.Count > 0) {
            foreach (var k in stale) _categoryRules.WinnerByCategory.Remove(k);
            UpdateCategoryRulesBadge();
        }

        var remainingNames = ModItems.Select(m => MultiModMerger.GetCleanModDisplayName(m.Path));
        if (_manualOverrides.PruneMissingMods(remainingNames) > 0) {
            UpdateManualOverridesBadge();
        }
    }

    // === External File Drag & Drop ===
    private void Window_DragEnter(object sender, DragEventArgs e) {
        if (e.Data.GetDataPresent(DataFormats.FileDrop)) PnlDragOverlay.Visibility = Visibility.Visible;
    }

    private void Window_DragLeave(object sender, DragEventArgs e) {
        PnlDragOverlay.Visibility = Visibility.Collapsed;
    }

    private void Window_Drop(object sender, DragEventArgs e) {
        PnlDragOverlay.Visibility = Visibility.Collapsed;
        if (e.Data.GetDataPresent(DataFormats.FileDrop)) {
            string[] files = (string[])e.Data.GetData(DataFormats.FileDrop);
            foreach (var f in files) AddModSource(f);
        }
    }

    public void AddModSource(string path) {
        if (ModItems.Any(m => m.Path.Equals(path, StringComparison.OrdinalIgnoreCase))) return;
        string name = System.IO.Path.GetFileName(path);
        if (string.IsNullOrEmpty(name)) name = path;

        var item = new ModItem { Index = ModItems.Count + 1, Name = name, Path = path, IsEnabled = true };
        item.ScanContents(GetVanillaGameParamBytes());
        ModItems.Add(item);
        UpdateModCount();
        SaveActiveProfile();
        Log($"Added mod: {name} [{string.Join(", ", item.Tags)}]");
    }

    // === Toolbar & Game Folder Buttons ===
    private void BtnOpenGameFolder_Click(object sender, RoutedEventArgs e) {
        string p = TxtGamePath.Text.Trim();
        if (Directory.Exists(p)) Process.Start("explorer.exe", p);
    }

    private void BtnLaunchSekiro_Click(object sender, RoutedEventArgs e) {
        string p = TxtGamePath.Text.Trim();
        string exe = System.IO.Path.Combine(p, "sekiro.exe");
        if (!File.Exists(exe)) {
            DarkDialog.Show($"sekiro.exe was not found in:\n{p}", "Launch Sekiro", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try {
            Process.Start(new ProcessStartInfo {
                FileName = exe,
                WorkingDirectory = p,
                UseShellExecute = true
            });
            Log("Launched Sekiro: Shadows Die Twice.");
        } catch (Exception ex) {
            DarkDialog.Show($"Could not launch Sekiro:\n{ex.Message}", "Launch Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnBrowseGamePath_Click(object sender, RoutedEventArgs e) {
        var dlg = new OpenFolderDialog { Title = "Select Sekiro Installation Directory (where sekiro.exe is located)" };
        if (dlg.ShowDialog() == true) {
            SetGamePath(dlg.FolderName);
            SaveActiveProfile();
        }
    }

    private async void BtnHealthCheck_Click(object sender, RoutedEventArgs e) {
        string sekiroPath = TxtGamePath.Text.Trim();
        var enabledPaths = ModItems.Where(m => m.IsEnabled).Select(m => m.Path).ToList();
        var policy = GetPolicy();

        SetBusy(true, "Running Pre-Flight Health Check…", "Scanning DLLs, c0000.hks, legacy 1.06 params, ANIBND/TAE, and Mod Engine config");
        PreFlightReport? report = null;
        try {
            report = await Task.Run(() => PreFlightHealthScanner.Scan(sekiroPath, enabledPaths, policy));
        } catch (Exception ex) {
            Log($"[ERROR] Health check failed: {ex.Message}");
            DarkDialog.Show($"Health check failed:\n{ex.Message}", "Health Check Error", MessageBoxButton.OK, MessageBoxImage.Error);
        } finally {
            SetBusy(false, "Ready", "Add mods, then analyze or merge.");
        }

        if (report == null) return;

        // Refresh mod badges from deep Pre-Flight scan (covers archives too!)
        for (int i = 0; i < report.ModSummaries.Count; i++) {
            var s = report.ModSummaries[i];
            var match = ModItems.FirstOrDefault(m => m.Path.Equals(s.SourcePath, StringComparison.OrdinalIgnoreCase));
            if (match != null && s.Badges.Count > 0) {
                match.Tags = s.Badges;
            }
        }

        if (HealthDot != null) {
            string dotHex = report.CriticalCount > 0 ? "#E5484D" : (report.WarningCount > 0 ? "#F5A524" : "#3DD68C");
            HealthDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dotHex));
        }

        Log($"Pre-Flight Health Check: {report.CriticalCount} critical, {report.WarningCount} warning(s), {report.WholeFileCollisions.Count} file collision(s).");

        var win = new HealthCheckWindow(report) { Owner = this };
        win.ShowDialog();
        if (win.RequestAnalyze) {
            BtnAnalyze_Click(sender, e);
        }
    }

    private void BtnClear_Click(object sender, RoutedEventArgs e) {
        if (ModItems.Count == 0) return;
        ModItems.Clear();
        if (_categoryRules.HasActiveRules) {
            _categoryRules.WinnerByCategory.Clear();
            UpdateCategoryRulesBadge();
        }
        if (_manualOverrides.HasAnyOverrides) {
            _manualOverrides.Clear();
            UpdateManualOverridesBadge();
        }
        UpdateModCount();
        SaveActiveProfile();
        Log("Cleared all mods from load order.");
    }

    private void ListMods_KeyDown(object sender, KeyEventArgs e) {
        if (e.Key == Key.Delete && ListMods.SelectedItem is ModItem item) {
            string removedCleanName = MultiModMerger.GetCleanModDisplayName(item.Path);
            ModItems.Remove(item);
            PruneStaleRulesAndOverrides(removedCleanName);
            UpdateModCount();
            SaveActiveProfile();
            Log($"Removed mod: {item.Name}");
        }
    }

    private void BtnClearLog_Click(object sender, RoutedEventArgs e) {
        TxtLogs.Clear();
        TxtLastLog.Text = "";
    }

    private void BtnAddFolder_Click(object sender, RoutedEventArgs e) {
        var dlg = new OpenFolderDialog { Title = "Select Mod Folder (e.g. containing param/gameparam/gameparam.parambnd.dcx)" };
        if (dlg.ShowDialog() == true) AddModSource(dlg.FolderName);
    }

    private void BtnAddArchive_Click(object sender, RoutedEventArgs e) {
        var dlg = new OpenFileDialog {
            Title = "Select Mod Archive (.zip, .rar, .7z)",
            Filter = "Mod Archives (*.zip;*.rar;*.7z)|*.zip;*.rar;*.7z|All Files (*.*)|*.*",
            Multiselect = true
        };
        if (dlg.ShowDialog() == true) {
            foreach (var f in dlg.FileNames) AddModSource(f);
        }
    }

    private async void BtnCategoryRules_Click(object sender, RoutedEventArgs e) {
        var enabledMods = ModItems.Where(m => m.IsEnabled).ToList();
        if (enabledMods.Count < 2) {
            DarkDialog.Show("Add and enable at least 2 mods to configure per-category conflict priority rules.", "Category Priority Rules", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string? paramDefs = SekiroLocator.DetectParamDefsPath();
        if (string.IsNullOrEmpty(paramDefs)) {
            DarkDialog.Show("Could not find Sekiro Paramdex definitions directory.", "Missing Definitions", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        string vanillaDir = TxtGamePath.Text.Trim();
        var paths = enabledMods.Select(m => m.Path).ToList();
        var names = paths.Select(MultiModMerger.GetCleanModDisplayName).ToList();

        SetBusy(true, "Scanning categories…", $"Checking {enabledMods.Count} mods for overlapping gameplay systems");
        ConflictScanResult? scan = null;
        try {
            scan = await Task.Run(() => ConflictScanner.ScanMods(vanillaDir, paramDefs, paths, names));
        } catch (Exception ex) {
            Log($"[ERROR] Category scan failed: {ex.Message}");
            DarkDialog.Show($"Could not scan mods:\n{ex.Message}", "Scan Error", MessageBoxButton.OK, MessageBoxImage.Error);
        } finally {
            SetBusy(false, "Ready", "Add mods, then analyze or merge.");
        }

        if (scan == null) return;

        Log($"Category scan finished in {scan.Duration.TotalSeconds:F2}s — {scan.TotalConflicts} conflicts across {scan.ConflictingCategoryCount} categories.");
        var win = new CategoryRulesWindow(scan, _categoryRules) { Owner = this };
        if (win.ShowDialog() == true) {
            _categoryRules = win.ResultingRules;
            UpdateCategoryRulesBadge();
            SaveActiveProfile();
            Log($"Updated Category Priority Rules ({_categoryRules.ActiveRuleCount} active).");
        }
    }

    private static bool PathMatchesFolder(string pathA, string pathB) {
        try {
            string a = System.IO.Path.GetFullPath(pathA).TrimEnd('\\', '/');
            string b = System.IO.Path.GetFullPath(pathB).TrimEnd('\\', '/');
            return a.Equals(b, StringComparison.OrdinalIgnoreCase);
        } catch {
            return false;
        }
    }

    private static bool IsPathSameOrInside(string candidatePath, string parentFolder) {
        try {
            string cand = System.IO.Path.GetFullPath(candidatePath).TrimEnd('\\', '/');
            string parent = System.IO.Path.GetFullPath(parentFolder).TrimEnd('\\', '/');
            return cand.Equals(parent, StringComparison.OrdinalIgnoreCase)
                || cand.StartsWith(parent + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        } catch {
            return false;
        }
    }

    private void SafeClearDirectoryPreservingSources(string targetDir, IReadOnlyList<string> protectedSourcePaths) {
        var normalizedProtected = new List<string>();
        foreach (var p in protectedSourcePaths) {
            if (string.IsNullOrWhiteSpace(p)) continue;
            try {
                string full = System.IO.Path.GetFullPath(p).TrimEnd('\\', '/');
                if (IsPathSameOrInside(full, targetDir) && !PathMatchesFolder(full, targetDir)) {
                    normalizedProtected.Add(full);
                }
            } catch { }
        }

        if (normalizedProtected.Count == 0) {
            Directory.Delete(targetDir, true);
            Directory.CreateDirectory(targetDir);
            return;
        }

        ClearRecursivePreserving(targetDir, normalizedProtected);
    }

    private void ClearRecursivePreserving(string currentDir, List<string> protectedFullPaths) {
        foreach (var file in Directory.GetFiles(currentDir)) {
            string fullFile = System.IO.Path.GetFullPath(file);
            bool isProtected = protectedFullPaths.Any(p =>
                fullFile.Equals(p, StringComparison.OrdinalIgnoreCase) ||
                IsPathSameOrInside(fullFile, p));
            if (isProtected) continue;
            try { File.Delete(fullFile); } catch { }
        }

        foreach (var subDir in Directory.GetDirectories(currentDir)) {
            string fullSub = System.IO.Path.GetFullPath(subDir).TrimEnd('\\', '/');
            bool isExactOrInsideProtected = protectedFullPaths.Any(p => IsPathSameOrInside(fullSub, p));
            if (isExactOrInsideProtected) continue;
            bool containsProtected = protectedFullPaths.Any(p => IsPathSameOrInside(p, fullSub));
            if (containsProtected) {
                ClearRecursivePreserving(fullSub, protectedFullPaths);
            } else {
                try { Directory.Delete(fullSub, true); } catch { }
            }
        }
    }

    private async void BtnMergeDeploy_Click(object sender, RoutedEventArgs e) {
        string sekiroPath = TxtGamePath.Text.Trim();
        if (!Directory.Exists(sekiroPath)) {
            DarkDialog.Show("Please select a valid Sekiro game installation directory.", "Invalid Path", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        var enabledMods = ModItems.Where(m => m.IsEnabled).ToList();
        if (enabledMods.Count == 0) {
            DarkDialog.Show("Please add and enable at least one mod to merge.", "No Active Mods", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // Auto-Sense Mod Engine 1 target directory (e.g. Sekiro\Malevolence if configured in modengine.ini, else Sekiro\mods)
        _modEngineStatus = ModEngineInspector.Inspect(sekiroPath);
        string targetModsDir = BackupManager.ResolveTargetModsDir(sekiroPath);
        string targetLabel = _modEngineStatus.IsCustomOverrideFolder
            ? $"Sekiro{_modEngineStatus.RawOverrideDirectory}"
            : "Sekiro\\mods";

        string? extraBaseModPath = null;
        bool clearTargetBeforeDeploy = false;

        bool alreadyIncludesModsDir = enabledMods.Any(m => PathMatchesFolder(m.Path, targetModsDir));
        if (!alreadyIncludesModsDir && Directory.Exists(targetModsDir) && Directory.GetFiles(targetModsDir, "*.*", SearchOption.AllDirectories).Length > 0) {
            var ans = DarkDialog.Show(
                $"Your active Mod Engine folder ({targetLabel}) already contains existing mod files.\n\n" +
                "Would you like to INCLUDE your existing mods as the base layer so they are merged cleanly instead of overwritten?\n\n" +
                $"• Yes — Merge your existing {targetLabel} + your listed mods together\n" +
                $"• No — Replace {targetLabel} with only the listed mods (a backup will be created first)",
                "Existing Mods Detected",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question);

            if (ans == MessageBoxResult.Cancel) return;
            if (ans == MessageBoxResult.Yes) {
                extraBaseModPath = targetModsDir;
                Log($"Including existing {targetLabel} folder as base layer (Safe In-Place Merge).");
            } else if (ans == MessageBoxResult.No) {
                clearTargetBeforeDeploy = true;
            }
        }

        var policy = GetPolicy();

        try {
            Log($"Creating timestamped backup of {targetLabel}...");
            string backupFile = BackupManager.CreateBackup(sekiroPath, targetModsDir);
            Log($"Backup status: {backupFile}");
        } catch (Exception ex) {
            Log($"[WARNING] Backup skipped ({ex.Message})");
        }

        if (clearTargetBeforeDeploy && Directory.Exists(targetModsDir)) {
            try {
                var allListedPaths = ModItems.Select(m => m.Path).ToList();
                SafeClearDirectoryPreservingSources(targetModsDir, allListedPaths);
            } catch (Exception ex) {
                Log($"[WARNING] Could not fully clear old folder ({ex.Message})");
            }
        }

        try {
            bool success = await ExecuteMergeAsync(sekiroPath, targetModsDir, policy, isDryRun: false, extraBaseModPath: extraBaseModPath);
            if (success) {
                string healNote = (_lastSessionResult?.HealedLegacyMods.Count > 0)
                    ? $"\n\nAuto-Healed {_lastSessionResult.HealedLegacyMods.Count} legacy pre-1.06 mod(s) onto 1.06 GOTY."
                    : "";
                DarkDialog.Show($"Merge completed successfully.\nFiles deployed to: {targetModsDir}{healNote}", "Merge Complete", MessageBoxButton.OK, MessageBoxImage.Information);
            } else {
                DarkDialog.Show("Merge encountered an issue. Please review the Activity drawer for details.", "Merge Alert", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        } catch (Exception ex) {
            Log($"[ERROR] {ex.Message}");
            DarkDialog.Show($"Merge failed:\n{ex.Message}", "Merge Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void BtnMergeToCustom_Click(object sender, RoutedEventArgs e) {
        string sekiroPath = TxtGamePath.Text.Trim();
        if (!ModItems.Any(m => m.IsEnabled)) {
            DarkDialog.Show("Please add and enable at least one mod to merge.", "No Active Mods", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var modeChoice = DarkDialog.Show(
            "Choose your export format:\n\n" +
            "• Yes — Export as a Mod Engine 3 (me3) ready package (includes sekiro_merged.me3 profile)\n" +
            "• No — Export plain merged files into a custom folder",
            "Export / Mod Engine 3 (me3)",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Question);

        if (modeChoice == MessageBoxResult.Cancel) return;
        bool exportAsMe3 = modeChoice == MessageBoxResult.Yes;

        var dlg = new OpenFolderDialog {
            Title = exportAsMe3 ? "Select Folder for Mod Engine 3 (me3) Merged Package" : "Select Destination Directory for Merged Output"
        };
        if (dlg.ShowDialog() != true) return;

        string targetOut = exportAsMe3 ? System.IO.Path.Combine(dlg.FolderName, "merged_mod") : dlg.FolderName;
        var policy = GetPolicy();
        bool success = await ExecuteMergeAsync(sekiroPath, targetOut, policy);
        if (success) {
            if (exportAsMe3) {
                try {
                    string me3ProfilePath = System.IO.Path.Combine(dlg.FolderName, "sekiro_merged.me3");
                    string toml =
                        "profileVersion = \"v1\"\n\n" +
                        "[[supports]]\n" +
                        "game = \"sekiro\"\n\n" +
                        "[[packages]]\n" +
                        $"id = \"{_activeProfileName.Replace("\"", "")}_merged\"\n" +
                        "source = \"merged_mod\"\n";
                    File.WriteAllText(me3ProfilePath, toml);
                    Log($"Generated Mod Engine 3 profile: {me3ProfilePath}");
                } catch (Exception ex) {
                    Log($"[WARNING] Could not write sekiro_merged.me3 ({ex.Message})");
                }
                DarkDialog.Show(
                    $"Mod Engine 3 (me3) package exported successfully!\n\nOutput: {dlg.FolderName}\nProfile: sekiro_merged.me3\n\nLaunch with: me3 launch --game sekiro -p \"{System.IO.Path.Combine(dlg.FolderName, "sekiro_merged.me3")}\"",
                    "me3 Export Complete", MessageBoxButton.OK, MessageBoxImage.Information);
            } else {
                DarkDialog.Show($"Merge completed successfully.\nOutput saved to:\n{dlg.FolderName}", "Export Complete", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        } else {
            DarkDialog.Show("Merge encountered an issue. Please review the Activity drawer for details.", "Merge Alert", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void BtnAnalyze_Click(object sender, RoutedEventArgs e) {
        string sekiroPath = TxtGamePath.Text.Trim();
        if (!ModItems.Any(m => m.IsEnabled)) {
            DarkDialog.Show("Please add and enable at least one mod to analyze.", "No Active Mods", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string tempOut = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "SMM_Analyze_" + Guid.NewGuid().ToString()[..8]);
        var policy = GetPolicy();
        try {
            bool success = await ExecuteMergeAsync(sekiroPath, tempOut, policy, isDryRun: true);
            if (success && _lastSessionResult != null) await OpenConflictStudioAsync(_lastSessionResult);
        } finally {
            try { if (Directory.Exists(tempOut)) Directory.Delete(tempOut, true); } catch { }
        }
    }

    private async void BtnViewReport_Click(object sender, RoutedEventArgs e) {
        if (_lastSessionResult != null) await OpenConflictStudioAsync(_lastSessionResult);
    }

    private async Task OpenConflictStudioAsync(MergeSessionResult session) {
        var win = new ReportWindow(session, _manualOverrides, isXRayMode: false) { Owner = this };
        win.ShowDialog();

        if (win.RequestReMerge) {
            _manualOverrides = win.UpdatedOverrides.Clone();
            UpdateManualOverridesBadge();
            SaveActiveProfile();
            Log($"Saved {_manualOverrides.TotalCount} surgical manual override(s). Re-running merge…");

            string sekiroPath = TxtGamePath.Text.Trim();
            var policy = GetPolicy();
            if (_lastWasDryRun || string.IsNullOrWhiteSpace(_lastOutputDir)) {
                string tempOut = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "SMM_Analyze_" + Guid.NewGuid().ToString()[..8]);
                try {
                    bool ok = await ExecuteMergeAsync(sekiroPath, tempOut, policy, isDryRun: true, extraBaseModPath: _lastExtraBaseModPath);
                    if (ok && _lastSessionResult != null) {
                        await OpenConflictStudioAsync(_lastSessionResult);
                    }
                } finally {
                    try { if (Directory.Exists(tempOut)) Directory.Delete(tempOut, true); } catch { }
                }
            } else {
                bool ok = await ExecuteMergeAsync(sekiroPath, _lastOutputDir, policy, isDryRun: false, extraBaseModPath: _lastExtraBaseModPath);
                if (ok && _lastSessionResult != null) {
                    DarkDialog.Show($"Surgical overrides applied and re-merged to:\n{_lastOutputDir}", "Re-Merge Complete", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
        }
    }

    private void SetBusy(bool busy, string statusText, string subText) {
        BtnAnalyze.IsEnabled = !busy;
        BtnMergeDeploy.IsEnabled = !busy;
        BtnMergeToCustom.IsEnabled = !busy;
        if (BtnCategoryRules != null) BtnCategoryRules.IsEnabled = !busy;
        if (BtnHealthCheck != null) BtnHealthCheck.IsEnabled = !busy;
        StatusDot.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        Spinner.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        TxtStatus.Text = statusText;
        TxtStatusSub.Text = subText;

        if (busy) {
            var anim = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = RepeatBehavior.Forever };
            _spinnerStoryboard = new Storyboard();
            Storyboard.SetTarget(anim, Spinner);
            Storyboard.SetTargetProperty(anim, new PropertyPath("(UIElement.RenderTransform).(RotateTransform.Angle)"));
            _spinnerStoryboard.Children.Add(anim);
            _spinnerStoryboard.Begin();
        } else {
            _spinnerStoryboard?.Stop();
        }
    }

    private async Task<bool> ExecuteMergeAsync(string vanillaDir, string outputDir, ConflictPolicy policy, bool isDryRun = false, string? extraBaseModPath = null) {
        string? paramDefs = SekiroLocator.DetectParamDefsPath();
        if (string.IsNullOrEmpty(paramDefs)) {
            DarkDialog.Show("Could not find Sekiro Paramdex definitions directory.", "Missing Definitions", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }

        _lastWasDryRun = isDryRun;
        _lastOutputDir = isDryRun ? null : outputDir;
        _lastExtraBaseModPath = extraBaseModPath;

        var modPaths = new List<string>();
        if (!string.IsNullOrEmpty(extraBaseModPath)) {
            modPaths.Add(extraBaseModPath);
        }
        modPaths.AddRange(ModItems.Where(m => m.IsEnabled).Select(m => m.Path));

        bool paramOnly = ChkIncludeNonParam.IsChecked != true;
        var activeRules = _categoryRules.HasActiveRules ? _categoryRules.Clone() : null;
        var activeOverrides = _manualOverrides.HasAnyOverrides ? _manualOverrides.Clone() : null;

        Log($"{(isDryRun ? "Analyzing" : "Merging")} {modPaths.Count} active mod(s) [{(paramOnly ? "Param-Only" : "Param + Non-Param")}]...");
        SetBusy(true, isDryRun ? "Analyzing conflicts…" : "Merging mods…", $"Processing {modPaths.Count} active mod(s) against Vanilla 1.06");

        try {
            return await Task.Run(() => {
                try {
                    var multiMerger = new MultiModMerger(paramDefs);
                    var result = multiMerger.MergeModChain(vanillaDir, modPaths, outputDir, policy, msg => Log(msg), paramOnly, activeRules, activeOverrides);
                    _lastSessionResult = result;
                    int changeCount = result.AllChanges.Count;
                    int conflictCount = result.AllChanges.Count(c => c.Kind == ChangeKind.ConflictResolved);
                    Log($"Done in {result.Duration.TotalSeconds:F2}s — {changeCount} changes, {conflictCount} conflicts resolved.");
                    Dispatcher.Invoke(() => {
                        BtnViewReport.IsEnabled = true;
                        TxtStatChanges.Text = changeCount.ToString("N0");
                        TxtStatConflicts.Text = conflictCount.ToString("N0");
                        TxtStatConflicts.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(conflictCount > 0 ? "#F5A524" : "#3DD68C"));
                        string modeTag = isDryRun ? "Analyzed" : "Merged";
                        string healSuffix = result.HealedLegacyMods.Count > 0 ? " • 1.06 Healed" : "";
                        TxtLastRunMeta.Text = $"{modeTag} {result.ModNames.Count} mod{(result.ModNames.Count == 1 ? "" : "s")} • {result.Duration.TotalSeconds:F1}s{healSuffix}";
                        StatusDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#3DD68C"));
                        SetBusy(false, isDryRun ? "Analysis complete" : "Merge complete", $"{changeCount} changes • {conflictCount} conflicts resolved in {result.Duration.TotalSeconds:F1}s");
                    });
                    return true;
                } catch (Exception ex) {
                    Log($"[ERROR] {ex.Message}");
                    Dispatcher.Invoke(() => {
                        StatusDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E5484D"));
                        SetBusy(false, "Operation failed", ex.Message);
                    });
                    return false;
                }
            });
        } catch {
            SetBusy(false, "Ready", "Add mods, then analyze or merge.");
            return false;
        }
    }

    private void BtnRestoreBackup_Click(object sender, RoutedEventArgs e) {
        string sekiroPath = TxtGamePath.Text.Trim();
        if (!Directory.Exists(sekiroPath)) {
            DarkDialog.Show("Please select a valid Sekiro game installation directory.", "Invalid Path", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var win = new BackupManagerWindow(sekiroPath) { Owner = this };
        win.ShowDialog();
        if (!string.IsNullOrEmpty(win.LastRestoredFile)) {
            Log($"Restored backup: {win.LastRestoredFile}");
        }
    }
}
