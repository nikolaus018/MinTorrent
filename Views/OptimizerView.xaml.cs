using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using MinTorrent.Services;

namespace MinTorrent.Views;

public sealed partial class OptimizerView : UserControl
{
    private bool _busy;
    private EnvironmentSnapshot? _env;
    private CancellationTokenSource? _cts;

    public event EventHandler? CloseRequested;
    /// <summary>Raised after every check, with the number of fixable problems (for the toolbar badge).</summary>
    public event EventHandler<int>? IssueCountChanged;

    public OptimizerView()
    {
        InitializeComponent();
        var s = SettingsService.Instance.Current;
        if (s.MeasuredDownloadMbps is > 0) ManualDownBox.Value = s.MeasuredDownloadMbps.Value;
        if (s.MeasuredUploadMbps is > 0) ManualUpBox.Value = s.MeasuredUploadMbps.Value;
    }

    /// <summary>Re-reads the environment and redraws the checks.</summary>
    public async Task RefreshAsync()
    {
        _env = await SystemProbe.CaptureAsync(SettingsService.Instance.Current.DefaultDownloadPath);
        Render(OptimizerService.Evaluate(_env));
    }

    public void CancelWork() => _cts?.Cancel();

    private void Render(List<OptimizationCheck> checks)
    {
        var scored = checks.Where(c => c.Status != CheckStatus.Info).ToList();
        int good = scored.Count(c => c.Status == CheckStatus.Good);
        int fixable = checks.Count(c => c.Actionable);
        int manual = checks.Count(c => c.Status is CheckStatus.Warning or CheckStatus.Problem && !c.Actionable);
        int pct = scored.Count == 0 ? 0 : (int)Math.Round(100.0 * good / scored.Count);

        ScoreRing.Value = pct;
        ScoreRing.Foreground = (Brush)Application.Current.Resources[pct >= 80 ? "SystemFillColorSuccessBrush"
            : pct >= 50 ? "SystemFillColorCautionBrush" : "SystemFillColorCriticalBrush"];
        ScoreText.Text = $"{pct}";
        AutomationProperties.SetName(ScoreRing, $"Optimization score {pct} percent");

        SummaryTitle.Text = fixable == 0 && manual == 0
            ? "Optimized for this PC"
            : fixable > 0 ? $"{fixable} thing{(fixable == 1 ? "" : "s")} can be faster" : "MinTorrent's settings are optimal";
        SummaryDetail.Text = $"{good} of {scored.Count} checks are optimal." +
            (fixable > 0 ? " 'Optimize automatically' measures your line and fixes them all in one go." : "") +
            (manual > 0 ? $" {manual} need{(manual == 1 ? "s" : "")} a change outside MinTorrent (see below)." : "");

        ChecksPanel.Children.Clear();
        foreach (var group in checks.GroupBy(c => c.Category))
        {
            var section = new StackPanel { Spacing = 6 };
            section.Children.Add(new TextBlock
            {
                Text = group.Key,
                Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
                Margin = new Thickness(0, 0, 0, 2),
            });
            foreach (var check in group) section.Children.Add(BuildCard(check));
            ChecksPanel.Children.Add(section);
        }

        IssueCountChanged?.Invoke(this, fixable);
    }

    private UIElement BuildCard(OptimizationCheck check)
    {
        var (glyph, brushKey, label) = check.Status switch
        {
            CheckStatus.Good => ("", "SystemFillColorSuccessBrush", "Optimal"),
            CheckStatus.Warning => ("", "SystemFillColorCautionBrush", "Can be faster"),
            CheckStatus.Problem => ("", "SystemFillColorCriticalBrush", "Slowing you down"),
            _ => ("", "TextFillColorSecondaryBrush", "Information"),
        };

        var grid = new Grid { ColumnSpacing = 14 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = 18,
            Foreground = (Brush)Application.Current.Resources[brushKey],
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 0, 0),
        };
        AutomationProperties.SetName(icon, label);
        grid.Children.Add(icon);

        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(new TextBlock { Text = check.Title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        text.Children.Add(new TextBlock
        {
            Text = check.Finding,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        });
        if (!string.IsNullOrEmpty(check.Advice))
            text.Children.Add(new TextBlock { Text = check.Advice, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 4, 0, 0) });
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        if (check.Actionable)
        {
            var button = new Button
            {
                Content = check.RunsSpeedTest ? "Run test" : check.NeedsAdmin ? "Fix (admin)" : "Fix",
                VerticalAlignment = VerticalAlignment.Center,
                MinWidth = 72,
            };
            if (check.NeedsAdmin) ToolTipService.SetToolTip(button, "Windows will ask for administrator permission");
            AutomationProperties.SetName(button, check.RunsSpeedTest ? "Run speed test" : $"Fix {check.Title}");
            button.Click += async (_, _) =>
            {
                if (check.RunsSpeedTest) await RunSpeedTestAsync();
                else await RunFixAsync(check);
            };
            Grid.SetColumn(button, 2);
            grid.Children.Add(button);
        }

        return new Border
        {
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(16, 12, 16, 12),
            Child = grid,
        };
    }

    private async Task RunFixAsync(OptimizationCheck check)
    {
        if (_busy) return;
        await RunBusyAsync($"Applying: {check.Title}…", async _ =>
        {
            var msg = await check.Fix!();
            ShowResult(InfoBarSeverity.Success, "Done", msg ?? "Applied");
        });
    }

    private async void OptimizeButton_Click(object sender, RoutedEventArgs e)
    {
        await RunBusyAsync("Checking this PC…", async ct =>
        {
            var notes = new List<string>();
            _env = await SystemProbe.CaptureAsync(SettingsService.Instance.Current.DefaultDownloadPath);

            var speed = await MeasureAsync(ct);
            notes.Add(speed != null
                ? $"Measured {speed.DownloadMbps:F0} Mbps down / {speed.UploadMbps:F0} Mbps up"
                : "Speed test failed, so connection settings assume 100/20 Mbps. Enter your speeds below to refine them.");

            ProgressText.Text = "Applying the fastest settings…";
            ProgressBarControl.IsIndeterminate = true;
            notes.AddRange(await OptimizerService.FixAllAsync(_env, includeAdminFixes: true));

            ShowResult(speed != null ? InfoBarSeverity.Success : InfoBarSeverity.Warning,
                "Optimized", string.Join("\n", notes.Select(n => "• " + n)));
        });
    }

    private async void SpeedTestButton_Click(object sender, RoutedEventArgs e) => await RunSpeedTestAsync();

    private async Task RunSpeedTestAsync()
    {
        await RunBusyAsync("Preparing speed test…", async ct =>
        {
            var r = await MeasureAsync(ct);
            if (r != null)
                ShowResult(InfoBarSeverity.Informational, "Speed test",
                    $"{r.DownloadMbps:F0} Mbps down / {r.UploadMbps:F0} Mbps up. Recommendations below now use these numbers.");
        });
    }

    private async void RescanButton_Click(object sender, RoutedEventArgs e) =>
        await RunBusyAsync("Checking this PC…", _ => Task.CompletedTask);

    private async void ManualApply_Click(object sender, RoutedEventArgs e)
    {
        if (double.IsNaN(ManualDownBox.Value) || double.IsNaN(ManualUpBox.Value) || ManualDownBox.Value <= 0 || ManualUpBox.Value <= 0)
        {
            ShowResult(InfoBarSeverity.Warning, "Enter both speeds", "Type your download and upload speed in Mbps.");
            return;
        }
        var s = SettingsService.Instance.Current;
        s.MeasuredDownloadMbps = ManualDownBox.Value;
        s.MeasuredUploadMbps = ManualUpBox.Value;
        SettingsService.Instance.Save();
        await RunBusyAsync("Updating recommendations…", _ => Task.CompletedTask);
        ShowResult(InfoBarSeverity.Informational, "Speeds saved", "Recommendations below now use your plan's speeds. Press 'Optimize automatically' or fix items one by one.");
    }

    /// <summary>Runs the speed test with torrent traffic held back. Returns null (and reports why) if it fails.</summary>
    private async Task<SpeedTestResult?> MeasureAsync(CancellationToken ct)
    {
        ProgressText.Text = "Pausing torrent traffic for the test…";
        ProgressBarControl.IsIndeterminate = true;
        var progress = new Progress<(string phase, double mbps, double done)>(p =>
        {
            ProgressText.Text = p.mbps > 0 ? $"Testing {p.phase.ToLowerInvariant()} speed: {p.mbps:F1} Mbps" : $"Testing {p.phase.ToLowerInvariant()} speed…";
            ProgressBarControl.IsIndeterminate = false;
            ProgressBarControl.Value = Math.Clamp(p.done * 100, 0, 100);
        });

        try
        {
            using var http = SpeedTestService.CreateClient();
            await using (await TorrentEngineService.Instance.ThrottleForSpeedTestAsync())
            {
                var r = await SpeedTestService.RunAsync(http, progress, ct);
                var s = SettingsService.Instance.Current;
                s.MeasuredDownloadMbps = r.DownloadMbps;
                s.MeasuredUploadMbps = r.UploadMbps;
                s.LastOptimizedUtc ??= DateTime.UtcNow;
                SettingsService.Instance.Save();
                ManualDownBox.Value = r.DownloadMbps;
                ManualUpBox.Value = r.UploadMbps;
                return r;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ShowResult(InfoBarSeverity.Error, "Speed test failed", ex.Message);
            return null;
        }
    }

    private async Task RunBusyAsync(string status, Func<CancellationToken, Task> work)
    {
        if (_busy) return;
        _busy = true;
        _cts = new CancellationTokenSource();
        SetControlsEnabled(false);
        ResultInfoBar.IsOpen = false;
        ProgressPanel.Visibility = Visibility.Visible;
        ProgressText.Text = status;
        ProgressBarControl.IsIndeterminate = true;
        try
        {
            await work(_cts.Token);
        }
        catch (OperationCanceledException)
        {
            ShowResult(InfoBarSeverity.Informational, "Stopped", "Nothing more was changed.");
        }
        catch (Exception ex)
        {
            ShowResult(InfoBarSeverity.Error, "Something went wrong", ex.Message);
        }
        finally
        {
            try { await RefreshAsync(); } catch { }
            ProgressPanel.Visibility = Visibility.Collapsed;
            SetControlsEnabled(true);
            _cts.Dispose();
            _cts = null;
            _busy = false;
        }
    }

    // While something runs, nothing else on the page can start (a Fix click would otherwise be silently ignored).
    private void SetControlsEnabled(bool enabled)
    {
        OptimizeButton.IsEnabled = SpeedTestButton.IsEnabled = RescanButton.IsEnabled = enabled;
        ChecksPanel.IsHitTestVisible = enabled;
        ChecksPanel.Opacity = enabled ? 1 : 0.6;
        foreach (var button in FindButtons(ChecksPanel)) button.IsEnabled = enabled;
        ManualExpander.IsEnabled = enabled;
        CancelButton.IsEnabled = true;
    }

    private static IEnumerable<Button> FindButtons(DependencyObject root)
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Button b) yield return b;
            else foreach (var inner in FindButtons(child)) yield return inner;
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        CancelButton.IsEnabled = false;
        ProgressText.Text = "Stopping…";
        _cts?.Cancel();
    }

    private void ShowResult(InfoBarSeverity severity, string title, string message)
    {
        ResultInfoBar.Severity = severity;
        ResultInfoBar.Title = title;
        ResultInfoBar.Message = message;
        ResultInfoBar.IsOpen = true;
    }

    private void BackButton_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);
}
