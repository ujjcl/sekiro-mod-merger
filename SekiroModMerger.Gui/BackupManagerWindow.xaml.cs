using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SekiroModMerger.Core.Integrity;

namespace SekiroModMerger.Gui;

public partial class BackupManagerWindow : Window {
    private readonly string _sekiroPath;
    public string? LastRestoredFile { get; private set; }

    public BackupManagerWindow(string sekiroPath) {
        InitializeComponent();
        _sekiroPath = sekiroPath;
        RefreshList();
    }

    private void RefreshList() {
        PnlBackups.Children.Clear();
        var backups = BackupManager.ListBackups(_sekiroPath);
        long totalBytes = backups.Sum(b => b.SizeBytes);

        TxtHeader.Text = $"{backups.Count} backup{(backups.Count == 1 ? "" : "s")} in smm_backups";
        TxtTotalSize.Text = backups.Count > 0
            ? $"Total backup storage: {(totalBytes >= 1024 * 1024 ? $"{totalBytes / (1024.0 * 1024.0):F2} MB" : $"{totalBytes / 1024.0:F0} KB")}"
            : "No backup archives found.";

        if (backups.Count == 0) {
            PnlBackups.Children.Add(new TextBlock {
                Text = "No backups have been created yet. Backups are automatically created whenever you use Merge & Install.",
                Foreground = (Brush)FindResource("TextMid"),
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 18, 4, 0)
            });
            return;
        }

        foreach (var b in backups) {
            PnlBackups.Children.Add(BuildRow(b));
        }
    }

    private Border BuildRow(BackupEntry entry) {
        var card = new Border {
            Background = (Brush)FindResource("Surface"),
            BorderBrush = (Brush)FindResource("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(14, 11, 14, 11),
            Margin = new Thickness(0, 0, 0, 8)
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(new TextBlock {
            Text = entry.DateFormatted,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextHi")
        });
        info.Children.Add(new TextBlock {
            Text = $"{entry.FileName}  •  {entry.FileCount:N0} files  •  {entry.SizeFormatted}",
            FontSize = 11,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            Foreground = (Brush)FindResource("TextLow"),
            Margin = new Thickness(0, 3, 0, 0)
        });
        Grid.SetColumn(info, 0);
        grid.Children.Add(info);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        var btnRestore = new Button {
            Style = (Style)FindResource("Ghost"),
            Content = "Restore",
            Margin = new Thickness(0, 0, 8, 0)
        };
        btnRestore.Click += (_, _) => {
            string targetFolder = BackupManager.ResolveTargetModsDir(_sekiroPath);
            var confirm = DarkDialog.Show(
                $"Restore backup from {entry.DateFormatted}?\n\nThis will replace your active mod folder:\n{targetFolder}\n\nwith the contents of {entry.FileName}.",
                "Confirm Restore",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;

            try {
                if (BackupManager.RestoreBackup(entry.FilePath, _sekiroPath)) {
                    LastRestoredFile = entry.FilePath;
                    DarkDialog.Show($"Successfully restored:\n{entry.FileName}", "Backup Restored", MessageBoxButton.OK, MessageBoxImage.Information);
                } else {
                    DarkDialog.Show("Failed to restore the selected backup.", "Restore Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            } catch (Exception ex) {
                DarkDialog.Show($"Could not restore backup:\n{ex.Message}\n\nMake sure Sekiro is closed and no files in the mods folder are open.", "Restore Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        };

        var btnDelete = new Button {
            Style = (Style)FindResource("DangerGhost"),
            Content = "Delete"
        };
        btnDelete.Click += (_, _) => {
            var confirm = DarkDialog.Show(
                $"Permanently delete backup '{entry.FileName}'?",
                "Confirm Delete",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes) return;

            BackupManager.DeleteBackup(entry.FilePath);
            RefreshList();
        };

        actions.Children.Add(btnRestore);
        actions.Children.Add(btnDelete);
        Grid.SetColumn(actions, 1);
        grid.Children.Add(actions);

        card.Child = grid;
        return card;
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
}
