using System.Windows;
using System.Windows.Input;

namespace SekiroModMerger.Gui;

public partial class DarkInputDialog : Window {
    public string InputText => TxtInput.Text.Trim();

    public DarkInputDialog(string title, string prompt, string initialValue = "") {
        InitializeComponent();
        Title = title;
        TxtTitle.Text = title;
        TxtPrompt.Text = prompt;
        TxtInput.Text = initialValue;
        Loaded += (_, _) => {
            TxtInput.Focus();
            TxtInput.SelectAll();
        };
    }

    public static string? Show(Window? owner, string title, string prompt, string initialValue = "") {
        var dlg = new DarkInputDialog(title, prompt, initialValue);
        if (owner != null && owner.IsLoaded) dlg.Owner = owner;
        else dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        return dlg.ShowDialog() == true ? dlg.InputText : null;
    }

    private void BtnOk_Click(object sender, RoutedEventArgs e) {
        if (string.IsNullOrWhiteSpace(TxtInput.Text)) return;
        DialogResult = true;
        Close();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e) {
        DialogResult = false;
        Close();
    }

    private void TxtInput_KeyDown(object sender, KeyEventArgs e) {
        if (e.Key == Key.Enter) {
            BtnOk_Click(sender, e);
        } else if (e.Key == Key.Escape) {
            BtnCancel_Click(sender, e);
        }
    }
}
