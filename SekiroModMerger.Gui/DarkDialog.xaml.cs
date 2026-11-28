using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SekiroModMerger.Gui;

public partial class DarkDialog : Window {
    public MessageBoxResult Result { get; private set; } = MessageBoxResult.Cancel;

    private DarkDialog(string message, string title, MessageBoxButton buttons, MessageBoxImage icon) {
        InitializeComponent();
        Title = title;
        TxtTitle.Text = title;
        TxtMessage.Text = message;

        ConfigureIcon(icon);
        ConfigureButtons(buttons);
    }

    public static MessageBoxResult Show(
        string message,
        string title = "Sekiro Param Merger",
        MessageBoxButton buttons = MessageBoxButton.OK,
        MessageBoxImage icon = MessageBoxImage.Information,
        Window? owner = null) {

        var dlg = new DarkDialog(message, title, buttons, icon);

        var resolvedOwner = owner ?? Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w.IsVisible)
                                  ?? Application.Current?.MainWindow;
        if (resolvedOwner != null && resolvedOwner.IsVisible && resolvedOwner != dlg) {
            dlg.Owner = resolvedOwner;
            dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        } else {
            dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        dlg.ShowDialog();
        return dlg.Result;
    }

    private void ConfigureIcon(MessageBoxImage icon) {
        string bg, border, fg, geom;
        switch (icon) {
            case MessageBoxImage.Error:
                bg = "#2A1618"; border = "#6A2A2E"; fg = "#F06A6E";
                geom = "M12,2C17.53,2 22,6.47 22,12C22,17.53 17.53,22 12,22C6.47,22 2,17.53 2,12C2,6.47 6.47,2 12,2M15.59,7L12,10.59L8.41,7L7,8.41L10.59,12L7,15.59L8.41,17L12,13.41L15.59,17L17,15.59L13.41,12L17,8.41L15.59,7Z";
                break;
            case MessageBoxImage.Warning:
                bg = "#2D2111"; border = "#63461D"; fg = "#F5A524";
                geom = "M13,14H11V10H13M13,18H11V16H13M1,21H23L12,2L1,21Z";
                break;
            case MessageBoxImage.Question:
                bg = "#142033"; border = "#274673"; fg = "#6EA8FE";
                geom = "M15.07,11.25L14.17,12.17C13.45,12.89 13,13.5 13,15H11V14.5C11,13.39 11.45,12.39 12.17,11.67L13.41,10.41C13.78,10.05 14,9.55 14,9C14,7.89 13.1,7 12,7A2,2 0 0,0 10,9H8A4,4 0 0,1 12,5A4,4 0 0,1 16,9C16,9.88 15.64,10.67 15.07,11.25M13,19H11V17H13M12,2A10,10 0 0,0 2,12A10,10 0 0,0 12,22A10,10 0 0,0 22,12C22,6.47 17.5,2 12,2Z";
                break;
            default:
                bg = "#12261D"; border = "#214D39"; fg = "#3DD68C";
                geom = "M12,2A10,10 0 0,1 22,12A10,10 0 0,1 12,22A10,10 0 0,1 2,12A10,10 0 0,1 12,2M11,16.5L18,9.5L16.59,8.09L11,13.67L7.91,10.59L6.5,12L11,16.5Z";
                break;
        }

        IconBadge.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(bg));
        IconBadge.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(border));
        IconPath.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(fg));
        IconPath.Data = Geometry.Parse(geom);
    }

    private void ConfigureButtons(MessageBoxButton buttons) {
        PnlButtons.Children.Clear();

        void AddBtn(string text, MessageBoxResult res, bool primary, bool isDefault = false, bool isCancel = false) {
            var btn = new Button {
                Content = text,
                Style = (Style)FindResource(primary ? "DlgPrimary" : "DlgGhost"),
                IsDefault = isDefault,
                IsCancel = isCancel,
                Margin = PnlButtons.Children.Count > 0 ? new Thickness(8, 0, 0, 0) : new Thickness(0)
            };
            btn.Click += (_, _) => {
                Result = res;
                Close();
            };
            PnlButtons.Children.Add(btn);
        }

        switch (buttons) {
            case MessageBoxButton.OKCancel:
                Result = MessageBoxResult.Cancel;
                AddBtn("Cancel", MessageBoxResult.Cancel, primary: false, isCancel: true);
                AddBtn("OK", MessageBoxResult.OK, primary: true, isDefault: true);
                break;
            case MessageBoxButton.YesNo:
                Result = MessageBoxResult.No;
                AddBtn("No", MessageBoxResult.No, primary: false, isCancel: true);
                AddBtn("Yes", MessageBoxResult.Yes, primary: true, isDefault: true);
                break;
            case MessageBoxButton.YesNoCancel:
                Result = MessageBoxResult.Cancel;
                AddBtn("Cancel", MessageBoxResult.Cancel, primary: false, isCancel: true);
                AddBtn("No", MessageBoxResult.No, primary: false);
                AddBtn("Yes", MessageBoxResult.Yes, primary: true, isDefault: true);
                break;
            default:
                Result = MessageBoxResult.OK;
                AddBtn("OK", MessageBoxResult.OK, primary: true, isDefault: true, isCancel: true);
                break;
        }
    }

    private void BtnCloseX_Click(object sender, RoutedEventArgs e) => Close();
}
