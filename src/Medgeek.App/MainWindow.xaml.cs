using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Medgeek.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ApplyGlass();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is System.ComponentModel.INotifyPropertyChanged old) old.PropertyChanged -= OnVmChanged;
            if (e.NewValue is System.ComponentModel.INotifyPropertyChanged vm) vm.PropertyChanged += OnVmChanged;
        };
    }

    /// <summary>Transition douce à chaque changement de page : fondu + léger glissement vers le haut.</summary>
    private void OnVmChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != "CurrentPage") return;
        var ease = new System.Windows.Media.Animation.QuinticEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
        PageHost.BeginAnimation(OpacityProperty,
            new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)));
        PageShift.BeginAnimation(TranslateTransform.YProperty,
            new System.Windows.Media.Animation.DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(420)) { EasingFunction = ease });
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins { public int Left, Right, Top, Bottom; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    private const int DWMSBT_TRANSIENTWINDOW = 3; // « Acrylic » : flou du bureau derrière la fenêtre

    /// <summary>
    /// Effet « verre » : Windows 11 (22H2+) floute ce qu'il y a derrière la fenêtre (Acrylic) et
    /// Medgeek pose par-dessus un voile sombre et des halos colorés. Windows 10 : même rendu,
    /// mais sur un fond opaque (le flou du bureau n'y est pas disponible).
    /// </summary>
    private void ApplyGlass()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        try
        {
            int on = 1;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int));
            int round = 2;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
        }
        catch { /* purement esthétique */ }

        var acrylic = false;
        if (Environment.OSVersion.Version.Build >= 22621)
        {
            try
            {
                if (HwndSource.FromHwnd(hwnd) is { CompositionTarget: not null } source)
                    source.CompositionTarget.BackgroundColor = Colors.Transparent;
                var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                DwmExtendFrameIntoClientArea(hwnd, ref margins);
                int backdrop = DWMSBT_TRANSIENTWINDOW;
                acrylic = DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int)) == 0;
            }
            catch { acrylic = false; }
        }

        // Sans flou du bureau : voile opaque, pour garder un texte lisible quel que soit le fond d'écran
        if (!acrylic && FindName("Tint") is Rectangle tint)
            tint.Fill = new SolidColorBrush(Color.FromRgb(0x0A, 0x0D, 0x14));
    }
}
