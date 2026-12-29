using System;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;

namespace Probe;

public sealed class KeyExtension : MarkupExtension
{
    #region Prop

    public string Key { get; set; } = string.Empty;

    #endregion


    #region Override MarkupExtension

    public override object ProvideValue(IServiceProvider serviceProvider) => Key;

    #endregion
}

internal static class Program
{
    #region 验证主题资源

    [STAThread]
    private static int Main(string[] args)
    {
        var window = new ProbeWindow();
        window.InitializeComponent();
        try
        {
            window.Resources[ThemeKeys.PanelBackground] = Brushes.LightBlue;
            window.Show();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var before = window.PanelText.Background;
            window.Resources[ThemeKeys.PanelBackground] = Brushes.Gold;
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var after = window.PanelText.Background;
            Console.WriteLine($"{window.Title} {window.PanelText.Text} {before} -> {after}");
            return
                window.IsVisible
                && window.Title == Shared.Keys.Caption
                && window.Title == (args.Length > 0 ? args[0] : "Panel.Caption")
                && window.PanelText.Text == ThemeKeys.PanelBackground
                && window.PanelText.Text == (args.Length > 1 ? args[1] : "Panel.Background")
                && before == Brushes.LightBlue
                && after == Brushes.Gold
                ? 0
                : 1;
        }
        finally
        {
            window.Close();
        }
    }

    #endregion
}
