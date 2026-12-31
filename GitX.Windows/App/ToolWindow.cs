using GitX.Client;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;
using Windows.UI;

namespace GitX.Desktop;

internal sealed class GitXToolWindow : Window
{
    private readonly TextBlock titleText;
    private readonly FontIcon fullScreenIcon;
    private readonly Button fullScreenBtn;
    private readonly Border titleBarBorder;
    private readonly ColumnDefinition captionReserveCol;
    private readonly bool closeOnEscape;
    private readonly Func<string, string, string> localize;
    private bool isDark;

    public string? SessionKey { get; }
    public Grid RootElement { get; }

    public GitXToolWindow(
        string title,
        string glyph,
        Color tint,
        UIElement content,
        int desiredWidth,
        int desiredHeight,
        int minWidth,
        int minHeight,
        ElementTheme theme,
        bool isDark,
        Func<string, string, string> localize,
        int cascadeIndex = 0,
        string? sessionKey = null,
        bool closeOnEscape = true)
    {
        SessionKey = sessionKey;
        this.closeOnEscape = closeOnEscape;
        this.localize = localize;
        this.isDark = isDark;
        Title = title;

        try
        {
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "GitX.ico");
            if (File.Exists(iconPath)) AppWindow.SetIcon(iconPath);
        }
        catch { }

        try
        {
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) && MicaController.IsSupported())
                SystemBackdrop = new MicaBackdrop();
        }
        catch { }

        RootElement = new Grid
        {
            RequestedTheme = theme
        };
        RootElement.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36) });
        RootElement.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var titleGrid = new Grid();
        titleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        captionReserveCol = new ColumnDefinition { Width = new GridLength(142) };
        titleGrid.ColumnDefinitions.Add(captionReserveCol);

        var leftBadge = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            Padding = new Thickness(12, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        leftBadge.Children.Add(new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(5),
            Background = GitXPalette.MakeGradient(tint, Color.FromArgb(255,
                (byte)Math.Max(0, tint.R - 26), (byte)Math.Max(0, tint.G - 26), (byte)Math.Max(0, tint.B - 18))),
            Child = new FontIcon
            {
                Glyph = glyph,
                FontSize = 10,
                Foreground = GitXPalette.WhiteBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        });
        titleText = new TextBlock
        {
            Text = title,
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 420
        };
        leftBadge.Children.Add(titleText);

        var titleDragArea = new Border { Background = GitXPalette.TransparentBrush };
        Grid.SetColumn(titleDragArea, 1);

        fullScreenIcon = new FontIcon { Glyph = "\uE740", FontSize = 11.5 };
        fullScreenBtn = new Button
        {
            Content = fullScreenIcon,
            Width = 30,
            Height = 26,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 4, 0),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(0),
            Background = GitXPalette.TransparentBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        fullScreenBtn.Click += (_, _) => ToggleFullScreen();
        Grid.SetColumn(fullScreenBtn, 2);

        titleGrid.Children.Add(leftBadge);
        titleGrid.Children.Add(titleDragArea);
        titleGrid.Children.Add(fullScreenBtn);

        titleBarBorder = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = titleGrid
        };
        RootElement.Children.Add(titleBarBorder);

        var contentHost = new Border
        {
            Padding = new Thickness(14, 10, 14, 12),
            Child = content
        };
        Grid.SetRow(contentHost, 1);
        RootElement.Children.Add(contentHost);

        var f11 = new KeyboardAccelerator { Key = VirtualKey.F11 };
        f11.Invoked += (_, e) => { e.Handled = true; ToggleFullScreen(); };
        RootElement.KeyboardAccelerators.Add(f11);

        var esc = new KeyboardAccelerator { Key = VirtualKey.Escape };
        esc.Invoked += (_, e) =>
        {
            if (IsFullScreen)
            {
                e.Handled = true;
                ToggleFullScreen();
            }
            else if (this.closeOnEscape)
            {
                e.Handled = true;
                Close();
            }
        };
        RootElement.KeyboardAccelerators.Add(esc);

        Content = RootElement;

        try
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(titleDragArea);
        }
        catch { }

        ApplyBounds(desiredWidth, desiredHeight, minWidth, minHeight, cascadeIndex);
        ApplyTheme(theme, isDark);
        UpdateFullScreenChrome();

        try
        {
            AppWindow.Changed += (_, args) =>
            {
                if (args.DidPresenterChange) UpdateFullScreenChrome();
            };
        }
        catch { }
    }

    private bool IsFullScreen
    {
        get
        {
            try { return AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen; }
            catch { return false; }
        }
    }

    private void ToggleFullScreen()
    {
        try
        {
            AppWindow.SetPresenter(IsFullScreen ? AppWindowPresenterKind.Overlapped : AppWindowPresenterKind.FullScreen);
        }
        catch { }
        UpdateFullScreenChrome();
    }

    private void UpdateFullScreenChrome()
    {
        bool fs = IsFullScreen;
        fullScreenIcon.Glyph = fs ? "\uE73F" : "\uE740";
        ToolTipService.SetToolTip(fullScreenBtn, fs
            ? localize("退出全屏 (F11)", "Exit Full Screen (F11)")
            : localize("全屏 (F11)", "Full Screen (F11)"));
        captionReserveCol.Width = new GridLength(fs ? 8 : 142);
    }

    private void ApplyBounds(int desiredWidth, int desiredHeight, int minWidth, int minHeight, int cascadeIndex)
    {
        try
        {
            var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary)?.WorkArea
                ?? new RectInt32(0, 0, 1440, 900);
            var bounds = ToolWindowGeometry.ComputeInitialBounds(
                desiredWidth, desiredHeight, minWidth, minHeight,
                area.X, area.Y, area.Width, area.Height, cascadeIndex);

            AppWindow.MoveAndResize(new RectInt32(bounds.X, bounds.Y, bounds.Width, bounds.Height));

            if (AppWindow.Presenter is OverlappedPresenter op)
            {
                op.IsResizable = true;
                op.IsMaximizable = true;
                op.IsMinimizable = true;
                try
                {
                    op.PreferredMinimumWidth = bounds.MinWidth;
                    op.PreferredMinimumHeight = bounds.MinHeight;
                }
                catch { }
            }
        }
        catch
        {
            try { AppWindow.Resize(new SizeInt32(desiredWidth, desiredHeight)); } catch { }
        }
    }

    public void SetTitle(string title)
    {
        Title = title;
        titleText.Text = title;
    }

    public void ApplyTheme(ElementTheme theme, bool dark)
    {
        isDark = dark;
        RootElement.RequestedTheme = theme;
        bool hasBackdrop = SystemBackdrop != null;
        RootElement.Background = GitXPalette.GetBrush(
            dark
                ? Color.FromArgb(hasBackdrop ? (byte)204 : (byte)255, 0x11, 0x13, 0x18)
                : Color.FromArgb(hasBackdrop ? (byte)216 : (byte)255, 0xF5, 0xF6, 0xF8));
        titleBarBorder.Background = GitXPalette.SidebarGradientBrush(dark);
        titleBarBorder.BorderBrush = GitXPalette.BorderBrush(dark);
        titleText.Foreground = GitXPalette.TextPrimary(dark);
        fullScreenIcon.Foreground = GitXPalette.TextSecondary(dark);

        try
        {
            var tb = AppWindow.TitleBar;
            tb.BackgroundColor = Colors.Transparent;
            tb.InactiveBackgroundColor = Colors.Transparent;
            tb.ButtonBackgroundColor = Colors.Transparent;
            tb.ButtonInactiveBackgroundColor = Colors.Transparent;
            var fg = dark ? Color.FromArgb(255, 0xE5, 0xE7, 0xEB) : Color.FromArgb(255, 0x1F, 0x29, 0x37);
            var muted = dark ? Color.FromArgb(255, 0x6B, 0x72, 0x80) : Color.FromArgb(255, 0x9C, 0xA3, 0xAF);
            var hover = dark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(18, 0, 0, 0);
            tb.ButtonForegroundColor = fg;
            tb.ButtonInactiveForegroundColor = muted;
            tb.ButtonHoverForegroundColor = fg;
            tb.ButtonHoverBackgroundColor = hover;
        }
        catch { }
    }
}

public sealed partial class MainWindow
{
    private readonly List<GitXToolWindow> openToolWindows = [];
    private int toolWindowCascadeIndex;

    private GitXToolWindow? FindToolWindow(string sessionKey) =>
        openToolWindows.FirstOrDefault(w => string.Equals(w.SessionKey, sessionKey, StringComparison.OrdinalIgnoreCase));

    private GitXToolWindow CreateToolWindow(
        string title,
        string glyph,
        Color tint,
        UIElement content,
        int width,
        int height,
        int minWidth,
        int minHeight,
        string? sessionKey = null,
        bool closeOnEscape = true,
        Action? onClosed = null)
    {
        var window = new GitXToolWindow(
            title,
            glyph,
            tint,
            content,
            width,
            height,
            minWidth,
            minHeight,
            Shell.RequestedTheme,
            IsDark,
            T,
            cascadeIndex: toolWindowCascadeIndex++,
            sessionKey: sessionKey,
            closeOnEscape: closeOnEscape);

        openToolWindows.Add(window);
        window.Closed += (_, _) =>
        {
            openToolWindows.Remove(window);
            try { onClosed?.Invoke(); }
            finally { ScheduleMemoryTrim(); }
        };
        window.Activate();
        return window;
    }

    private void SyncToolWindowThemes()
    {
        foreach (var w in openToolWindows.ToArray())
            w.ApplyTheme(Shell.RequestedTheme, IsDark);
    }

    private void CloseOwnedToolWindows()
    {
        foreach (var w in openToolWindows.ToArray())
        {
            try { w.Close(); }
            catch { }
        }
        openToolWindows.Clear();
    }
}
