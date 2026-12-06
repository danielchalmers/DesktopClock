using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Navigation;
using DesktopClock.Properties;
using Microsoft.Win32;

namespace DesktopClock;

public partial class SettingsWindow : Window
{
    private bool _restoringScrollPosition = true;
    private DateTime _navClickTime = DateTime.MinValue;

    public SettingsWindow()
    {
        // The window opens centered but WPF doesn't keep it within the screen, so a size saved on a bigger display, or a minimum taller than a small screen, would put the title bar out of reach.
        var workArea = SystemParameters.WorkArea;
        Settings.Default.SettingsWindowWidth = Math.Min(Settings.Default.SettingsWindowWidth, workArea.Width);
        Settings.Default.SettingsWindowHeight = Math.Min(Settings.Default.SettingsWindowHeight, workArea.Height);

        InitializeComponent();
        MinWidth = Math.Min(MinWidth, workArea.Width);
        MinHeight = Math.Min(MinHeight, workArea.Height);
        DataContext = new SettingsWindowViewModel(Settings.Default);
        Closing += SettingsWindow_Closing;

        // A label with a description under it doesn't give a button a name, so screen readers would only say "button".
        foreach (var button in ToolsPanel.Children.OfType<Button>())
        {
            if (button.Content is Panel panel && panel.Children.OfType<AccessText>().FirstOrDefault() is { } label)
                AutomationProperties.SetName(button, label.Text.Replace("_", ""));
        }
    }

    private SettingsWindowViewModel ViewModel => (SettingsWindowViewModel)DataContext;

    private void Window_SourceInitialized(object sender, EventArgs e)
    {
        Utilities.ThemeManager.ApplyTitleBarTheme(this);
        Utilities.ThemeManager.ApplyThemedBackgroundErase(this);
    }

    private void BrowseBackgroundImagePath(object sender, RoutedEventArgs e)
    {
        var openFileDialog = new OpenFileDialog
        {
            Filter = $"{Loc.Get("ImageFilesFilter")} (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg|{Loc.Get("AllFilesFilter")} (*.*)|*.*"
        };

        if (openFileDialog.ShowDialog() != true)
        {
            return;
        }

        ViewModel.Settings.BackgroundImagePath = openFileDialog.FileName;

        // The image is drawn as the background, so it wouldn't show while the clock uses an outline instead, like after the Minimal preset.
        ViewModel.Settings.BackgroundEnabled = true;
    }

    private void BrowseWavFilePath(object sender, RoutedEventArgs e)
    {
        var openFileDialog = new OpenFileDialog
        {
            Filter = $"{Loc.Get("WavFilesFilter")} (*.wav)|*.wav|{Loc.Get("AllFilesFilter")} (*.*)|*.*"
        };

        if (openFileDialog.ShowDialog() != true)
        {
            return;
        }

        ViewModel.Settings.WavFilePath = openFileDialog.FileName;
    }

    private void PickTextColor(object sender, RoutedEventArgs e)
    {
        PickColor(color => ViewModel.Settings.TextColor = color, ViewModel.Settings.TextColor);
    }

    private void PickOuterColor(object sender, RoutedEventArgs e)
    {
        PickColor(color => ViewModel.Settings.OuterColor = color, ViewModel.Settings.OuterColor);
    }

    private void NavigateToSection(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: FrameworkElement section } button)
        {
            return;
        }

        var sectionOffset = section.TransformToAncestor(SettingsContent).Transform(new Point(0, 0)).Y;
        var targetOffset = sectionOffset;

        if (section.ActualHeight < SettingsScrollViewer.ViewportHeight)
        {
            targetOffset -= (SettingsScrollViewer.ViewportHeight - section.ActualHeight) / 2;
        }

        // Highlight the clicked button directly; scroll positions near the ends can map to
        // several sections, so geometry alone can't always tell which one was chosen.
        _navClickTime = DateTime.UtcNow;
        SetActiveNavButton(button);

        SettingsScrollViewer.ScrollToVerticalOffset(targetOffset);
        section.Focus();
    }

    private void PickColor(Action<Color> applyColor, Color currentColor)
    {
        using var colorDialog = new System.Windows.Forms.ColorDialog
        {
            AllowFullOpen = true,
            FullOpen = true,
            Color = System.Drawing.Color.FromArgb(currentColor.A, currentColor.R, currentColor.G, currentColor.B)
        };

        if (colorDialog.ShowDialog() != System.Windows.Forms.DialogResult.OK)
        {
            return;
        }

        applyColor(Color.FromArgb(
            colorDialog.Color.A,
            colorDialog.Color.R,
            colorDialog.Color.G,
            colorDialog.Color.B));
    }

    private void Hyperlink_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        OpenUrl(e.Uri.AbsoluteUri);
        e.Handled = true;
    }

    private void OpenSettingsFile(object sender, RoutedEventArgs e)
    {
        // Save first so it's up-to-date. The button is only enabled when settings can be saved.
        Settings.Default.Save();

        // A save can still fail later, like on an unplugged drive, which leaves no file to open.
        if (!Settings.Exists)
        {
            MessageBox.Show(this,
                Loc.Get("SettingsFileMissing"),
                Title, MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        // Open settings file in notepad.
        try
        {
            Process.Start("notepad", Settings.FilePath);
        }
        catch (Exception ex)
        {
            // Lazy scammers on the Microsoft Store may reupload without realizing it gets sandboxed, making it unable to start the Notepad process (#1, #12).
            MessageBox.Show(this,
                Loc.Format("OpenSettingsFileFailed", ex.Message),
                Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OpenSettingsFolder(object sender, RoutedEventArgs e)
    {
        var folderPath = Path.GetDirectoryName(Settings.FilePath);

        // Open the folder through the shell rather than passing it to explorer.exe, which splits its arguments on commas. The trailing separator makes it open as a folder, because the shell otherwise runs a program or shortcut next to it with the same name, like DesktopClock.exe next to an unzipped DesktopClock folder.
        OpenUrl(folderPath.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar);
    }

    private void CreateNewClock(object sender, RoutedEventArgs e)
    {
        var result = MessageBox.Show(this,
            Loc.Get("NewClockConfirm"),
            Title, MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.OK);

        if (result != MessageBoxResult.OK)
            return;

        var newExePath = App.MainFileInfo.GetFileAtNextIndex().FullName;

        // Copy and start the new clock.
        try
        {
            File.Copy(App.MainFileInfo.FullName, newExePath);
            Process.Start(newExePath);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this,
                Loc.Format("NewClockFailed", ex.Message),
                Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void CheckForUpdates(object sender, RoutedEventArgs e)
    {
        OpenUrl("https://github.com/danielchalmers/DesktopClock/releases");
    }

    private void SettingsScrollViewer_Loaded(object sender, RoutedEventArgs e)
    {
        if (!_restoringScrollPosition)
        {
            return;
        }

        // Apply the offset within the same layout pass so the first frame is already at the saved position instead of visibly jumping there after it renders.
        SettingsScrollViewer.ScrollToVerticalOffset(ViewModel.Settings.SettingsScrollPosition);
        SettingsScrollViewer.UpdateLayout();
        ViewModel.Settings.SettingsScrollPosition = SettingsScrollViewer.VerticalOffset;
        _restoringScrollPosition = false;
    }

    private void SettingsScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        UpdateActiveNavButton();

        if (_restoringScrollPosition)
        {
            return;
        }

        ViewModel.Settings.SettingsScrollPosition = e.VerticalOffset;
    }

    /// <summary>
    /// Marks the sidebar button whose section is currently in view.
    /// </summary>
    private void UpdateActiveNavButton()
    {
        if (!SettingsContent.IsLoaded)
        {
            return;
        }

        // A click already set the highlight; the scroll it caused shouldn't recompute it.
        if ((DateTime.UtcNow - _navClickTime).TotalMilliseconds < 500)
        {
            return;
        }

        var buttons = NavPanel.Children.OfType<Button>().Where(b => b.Tag is FrameworkElement).ToList();

        if (buttons.Count == 0)
        {
            return;
        }

        Button activeButton;

        if (SettingsScrollViewer.VerticalOffset <= 1)
        {
            // Pinned to the top: always the first section.
            activeButton = buttons[0];
        }
        else if (SettingsScrollViewer.VerticalOffset >= SettingsScrollViewer.ScrollableHeight - 1)
        {
            // Pinned to the bottom: always the last section, which can never scroll past the probe.
            activeButton = buttons[buttons.Count - 1];
        }
        else
        {
            // Otherwise the active section is the one containing the middle of the viewport.
            var probe = SettingsScrollViewer.VerticalOffset + (SettingsScrollViewer.ViewportHeight / 2);
            activeButton = buttons[0];

            foreach (var button in buttons)
            {
                var section = (FrameworkElement)button.Tag;
                var sectionOffset = section.TransformToAncestor(SettingsContent).Transform(new Point(0, 0)).Y;

                if (sectionOffset <= probe)
                {
                    activeButton = button;
                }
            }
        }

        SetActiveNavButton(activeButton);
    }

    private void SetActiveNavButton(Button activeButton)
    {
        foreach (var button in NavPanel.Children.OfType<Button>())
        {
            NavButton.SetIsActive(button, button == activeButton);
        }
    }

    private void SettingsWindow_Closing(object sender, CancelEventArgs e)
    {
        ViewModel.Settings.SettingsScrollPosition = SettingsScrollViewer.VerticalOffset;
    }

    private void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            MessageBox.Show(this,
                Loc.Format("OpenUrlFailed", url),
                Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}

/// <summary>
/// Attached property that marks the sidebar navigation button for the section currently in view.
/// </summary>
public static class NavButton
{
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.RegisterAttached(
        "IsActive", typeof(bool), typeof(NavButton), new PropertyMetadata(false));

    public static bool GetIsActive(DependencyObject obj) => (bool)obj.GetValue(IsActiveProperty);

    public static void SetIsActive(DependencyObject obj, bool value) => obj.SetValue(IsActiveProperty, value);
}

public sealed class SettingsWindowViewModel : INotifyPropertyChanged
{
    // Nothing here changes after it's created, but bindings to an object without this event fall back to PropertyDescriptor change tracking, which is slower and can keep the object alive after the window closes.
#pragma warning disable CS0067 // The event 'SettingsWindowViewModel.PropertyChanged' is never used.
    public event PropertyChangedEventHandler PropertyChanged;
#pragma warning restore CS0067

    // Enumerating fonts and time zones costs ~100 ms and the results don't change within a session, so they're fetched once on a background thread that the app kicks off while idle after startup.
    private static readonly Lazy<Task<(IList<string> Fonts, IList<TimeZoneInfo> TimeZones)>> _systemLists =
        new(() => Task.Run(() => (
            (IList<string>)GetAllSystemFonts().Distinct().OrderBy(f => f).ToList(),
            (IList<TimeZoneInfo>)TimeZoneInfo.GetSystemTimeZones())));

    public Settings Settings { get; }

    /// <summary>
    /// The file version of the running app.
    /// </summary>
    public string AppVersion { get; }

    public ICommand ResetWavFilePathCommand { get; }
    public ICommand ResetWavFileIntervalCommand { get; }
    public ICommand ResetBackgroundImagePathCommand { get; }

    public SettingsWindowViewModel(Settings settings)
    {
        Settings = settings;
        ResetWavFilePathCommand = new RelayCommand(ResetWavFilePath);
        ResetWavFileIntervalCommand = new RelayCommand(ResetWavFileInterval);
        ResetBackgroundImagePathCommand = new RelayCommand(ResetBackgroundImagePath);
        AppVersion = FileVersionInfo.GetVersionInfo(App.MainFileInfo.FullName).FileVersion;
        FontStyles =
        [
            new("Normal", Loc.Get("FontStyleNormal")),
            new("Italic", Loc.Get("FontStyleItalic")),
            new("Oblique", Loc.Get("FontStyleOblique")),
        ];
        FontWeights =
        [
            new("Thin", Loc.Get("FontWeightThin")),
            new("ExtraLight", Loc.Get("FontWeightExtraLight")),
            new("Light", Loc.Get("FontWeightLight")),
            new("Normal", Loc.Get("FontWeightNormal")),
            new("Medium", Loc.Get("FontWeightMedium")),
            new("SemiBold", Loc.Get("FontWeightSemiBold")),
            new("Bold", Loc.Get("FontWeightBold")),
            new("ExtraBold", Loc.Get("FontWeightExtraBold")),
            new("Black", Loc.Get("FontWeightBlack")),
            new("ExtraBlack", Loc.Get("FontWeightExtraBlack")),
        ];
        TextAlignments =
        [
            new(TextAlignment.Left, Loc.Get("TextAlignmentLeft")),
            new(TextAlignment.Center, Loc.Get("TextAlignmentCenter")),
            new(TextAlignment.Right, Loc.Get("TextAlignmentRight")),
        ];
        ImageStretches =
        [
            new(Stretch.None, Loc.Get("ImageFitNone")),
            new(Stretch.Fill, Loc.Get("ImageFitFill")),
            new(Stretch.Uniform, Loc.Get("ImageFitUniform")),
            new(Stretch.UniformToFill, Loc.Get("ImageFitUniformToFill")),
        ];

        // Each language is listed under its own name so anyone can find theirs.
        Languages =
        [
            new(string.Empty, Loc.Get("LanguageWindows")),
            .. Loc.Languages.Select(l => new SettingOption(l.Culture, l.Name)),
        ];
        Layers =
        [
            new(ClockLayer.AlwaysOnTop, Loc.Get("AlwaysOnTop")),
            new(ClockLayer.Normal, Loc.Get("LayerNormal")),
            new(ClockLayer.PinToDesktop, Loc.Get("PinToDesktop")),
        ];
    }

    /// <summary>
    /// Starts fetching the system lists in the background so they're ready by the time the settings window binds to them.
    /// </summary>
    public static void PrefetchSystemLists() => _ = _systemLists.Value;

    /// <summary>
    /// All available font families reported by the system.
    /// </summary>
    public IList<string> FontFamilies
    {
        get
        {
            var fonts = _systemLists.Value.Result.Fonts;

            // Older versions also listed East Asian fonts under their localized names, so a saved name like 微软雅黑 may not be in the list anymore; switch it to the same font's English name so the dropdown still shows it.
            if (!fonts.Contains(Settings.FontFamily) && GetEnglishFontName(Settings.FontFamily) is { } englishName && fonts.Contains(englishName))
                Settings.FontFamily = englishName;

            return fonts;
        }
    }

    /// <summary>
    /// All available font styles.
    /// </summary>
    public IList<SettingOption> FontStyles { get; }

    /// <summary>
    /// All available font weights.
    /// </summary>
    public IList<SettingOption> FontWeights { get; }

    /// <summary>
    /// The ways to line up the lines of multiline clock text.
    /// </summary>
    public IList<SettingOption> TextAlignments { get; }

    /// <summary>
    /// All available stretch options for background images.
    /// </summary>
    public IList<SettingOption> ImageStretches { get; }

    /// <summary>
    /// The Windows display language followed by every language the app is translated into.
    /// </summary>
    public IList<SettingOption> Languages { get; }

    /// <summary>
    /// Whether the clock stays above other windows, among them, or behind them on the desktop.
    /// </summary>
    public IList<SettingOption> Layers { get; }

    /// <summary>
    /// All available time zones reported by the system.
    /// </summary>
    public IList<TimeZoneInfo> TimeZones => _systemLists.Value.Result.TimeZones;

    /// <summary>
    /// Clears the chime sound file path.
    /// </summary>
    public void ResetWavFilePath()
    {
        Settings.WavFilePath = string.Empty;
    }

    /// <summary>
    /// Resets the chime interval to the default value.
    /// </summary>
    public void ResetWavFileInterval()
    {
        Settings.WavFileInterval = default;
    }

    /// <summary>
    /// Clears the background image path.
    /// </summary>
    public void ResetBackgroundImagePath()
    {
        Settings.BackgroundImagePath = string.Empty;
    }

    private static string GetEnglishFontName(string name)
    {
        try
        {
            using var family = new System.Drawing.FontFamily(name);
            return family.GetName(1033);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static IEnumerable<string> GetAllSystemFonts()
    {
        // Get fonts from WPF.
        foreach (var fontFamily in Fonts.SystemFontFamilies)
        {
            yield return fontFamily.Source;
        }

        // Get fonts from System.Drawing, which also finds fonts installed for the current user. Use the English name like WPF does, otherwise East Asian fonts show up twice on Chinese, Japanese, and Korean Windows (Microsoft YaHei and 微软雅黑).
        using var installedFontCollection = new InstalledFontCollection();
        foreach (var fontFamily in installedFontCollection.Families)
        {
            yield return fontFamily.GetName(1033);
        }
    }
}

/// <summary>
/// A choice in a settings dropdown: the value saved in settings, and the name shown in the UI language.
/// </summary>
public sealed class SettingOption(object value, string name)
{
    public object Value { get; } = value;

    public string Name { get; } = name;

    // Screen readers name dropdown items by their text, which would otherwise be the type name for every option.
    public override string ToString() => Name;
}
