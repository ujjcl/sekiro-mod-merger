using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SekiroModMerger.Core.Diff;

namespace SekiroModMerger.Gui;

public partial class CategoryRulesWindow : Window {
    private const string DefaultOption = "Follow Load Order (Default)";
    private readonly ConflictScanResult _scan;
    private readonly CategoryRuleSet _workingRules;
    private readonly Dictionary<GameplayCategory, ComboBox> _combos = new();

    public CategoryRuleSet ResultingRules => _workingRules;

    public CategoryRulesWindow(ConflictScanResult scan, CategoryRuleSet existingRules) {
        InitializeComponent();
        _scan = scan;
        _workingRules = existingRules.Clone();

        TxtSummaryTitle.Text = _scan.TotalConflicts > 0
            ? $"Scanned {_scan.ModsScanned} mods  •  {_scan.TotalConflicts:N0} field conflict{(_scan.TotalConflicts == 1 ? "" : "s")} across {_scan.ConflictingCategoryCount} categor{(_scan.ConflictingCategoryCount == 1 ? "y" : "ies")}"
            : $"Scanned {_scan.ModsScanned} mods  •  No field conflicts detected ({_scan.Categories.Count} active categories)";

        if (_scan.ConflictingCategoryCount == 0) {
            ChkShowAll.IsChecked = true;
        }

        RenderCategoryCards();
    }

    private void ChkShowAll_Changed(object sender, RoutedEventArgs e) {
        if (!IsLoaded) return;
        RenderCategoryCards();
    }

    private void RenderCategoryCards() {
        PnlCategories.Children.Clear();
        _combos.Clear();

        bool showAll = ChkShowAll.IsChecked == true;
        var itemsToShow = showAll
            ? _scan.Categories
            : _scan.Categories.Where(c => c.HasConflict || _workingRules.GetWinner(c.Category) != null).ToList();

        if (itemsToShow.Count == 0) {
            PnlCategories.Children.Add(new TextBlock {
                Text = "No overlapping param categories found across your enabled mods. All edits will merge cleanly with default load order.",
                Foreground = (Brush)FindResource("TextMid"),
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 20, 4, 0)
            });
            return;
        }

        foreach (var cat in itemsToShow) {
            PnlCategories.Children.Add(BuildCategoryCard(cat));
        }
    }

    private Border BuildCategoryCard(CategoryScanSummary cat) {
        var card = new Border {
            Background = (Brush)FindResource("Surface"),
            BorderBrush = cat.HasConflict
                ? new SolidColorBrush((Color)ColorConverter.ConvertFromString("#4B2A2D"))
                : (Brush)FindResource("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16, 13, 16, 13),
            Margin = new Thickness(0, 0, 0, 10)
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });

        // Left side: Title + badge + subtitle + mod contributions
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };

        var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(new TextBlock {
            Text = cat.DisplayName,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextHi"),
            VerticalAlignment = VerticalAlignment.Center
        });

        var badge = new Border {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(cat.HasConflict ? "#331D15" : "#152B22")),
            BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(cat.HasConflict ? "#6A3B1F" : "#25533E")),
            BorderThickness = new Thickness(1),
            Child = new TextBlock {
                Text = cat.HasConflict ? $"{cat.ConflictCount:N0} conflict{(cat.ConflictCount == 1 ? "" : "s")}" : "Clean merge",
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(cat.HasConflict ? "#F5A524" : "#3DD68C"))
            }
        };
        titleRow.Children.Add(badge);
        left.Children.Add(titleRow);

        left.Children.Add(new TextBlock {
            Text = cat.Subtitle,
            FontSize = 11.5,
            Foreground = (Brush)FindResource("TextLow"),
            Margin = new Thickness(0, 3, 0, 0),
            TextWrapping = TextWrapping.Wrap
        });

        string contribText = string.Join("  •  ", cat.ModContributions.Select(m => $"{m.ModName} ({m.EditCount:N0})"));
        left.Children.Add(new TextBlock {
            Text = contribText,
            FontSize = 11,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            Foreground = (Brush)FindResource("TextMid"),
            Margin = new Thickness(0, 6, 0, 0),
            TextWrapping = TextWrapping.Wrap
        });

        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        // Right side: Winner dropdown
        var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(new TextBlock {
            Text = "CONFLICT WINNER",
            FontSize = 9.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextLow"),
            Margin = new Thickness(2, 0, 0, 5)
        });

        var options = new List<string> { DefaultOption };
        foreach (var contrib in cat.ModContributions) {
            if (!options.Contains(contrib.ModName, StringComparer.OrdinalIgnoreCase)) {
                options.Add(contrib.ModName);
            }
        }
        foreach (var modName in _scan.ModNames) {
            if (!options.Contains(modName, StringComparer.OrdinalIgnoreCase)) {
                options.Add(modName);
            }
        }

        var cmb = new ComboBox {
            Style = (Style)FindResource("DarkCombo"),
            ItemsSource = options
        };

        string? currentWinner = _workingRules.GetWinner(cat.Category);
        int selectedIdx = 0;
        if (!string.IsNullOrEmpty(currentWinner)) {
            int found = options.FindIndex(o => o.Equals(currentWinner, StringComparison.OrdinalIgnoreCase));
            if (found >= 0) selectedIdx = found;
        }
        cmb.SelectedIndex = selectedIdx;
        cmb.SelectionChanged += (_, _) => {
            if (cmb.SelectedItem is string val) {
                if (val == DefaultOption) _workingRules.WinnerByCategory.Remove(cat.Category);
                else _workingRules.WinnerByCategory[cat.Category] = val;
            }
        };

        _combos[cat.Category] = cmb;
        right.Children.Add(cmb);

        Grid.SetColumn(right, 1);
        grid.Children.Add(right);

        card.Child = grid;
        return card;
    }

    private void BtnReset_Click(object sender, RoutedEventArgs e) {
        _workingRules.WinnerByCategory.Clear();
        foreach (var cmb in _combos.Values) {
            cmb.SelectedIndex = 0;
        }
    }

    private void BtnApply_Click(object sender, RoutedEventArgs e) {
        DialogResult = true;
        Close();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e) {
        DialogResult = false;
        Close();
    }
}
