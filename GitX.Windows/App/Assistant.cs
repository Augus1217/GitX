using GitX.Client;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace GitX.Desktop;

public sealed partial class MainWindow
{
    private static readonly HttpClient AssistantHttp = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(40), MaxResponseContentBufferSize = 1024 * 1024 };

    private Task GenerateMessage() => GenerateMessage(forcePreview: false);

    private async Task GenerateMessage(bool forcePreview)
    {
        if (repo == null) return;
        var currentRepo = repo;
        var project = ActiveProject;
        bool zh = Assistant.IsChineseLanguage(State.Language);
        var commitLanguage = State.CommitLanguage;
        string[] lists = ["", .. project.Lists];
        string? selectedList = null; // null = staged only
        int defaultScopeIndex = 0;
        var currentStatus = await currentRepo.Status(lifetime.Token);
        if (!currentStatus.Changes.Any(c => !c.Conflict && c.Staged))
        {
            for (int i = 0; i < lists.Length; i++)
            {
                var candidateList = lists[i];
                if (currentStatus.Changes.Any(c => !c.Conflict && !project.IsProtected(c) && project.GroupOf(c) == candidateList))
                {
                    selectedList = candidateList;
                    defaultScopeIndex = i + 1;
                    break;
                }
            }
        }
        var tempExcluded = new HashSet<string>(StringComparer.Ordinal);

        var initialService = State.ResolveAssistant(project);
        var preview = await currentRepo.PrepareAssistantPayloadAsync(
            State, project, selectedList, tempExcluded, lifetime.Token, 12000, zh);

        bool mustPreview = forcePreview
            || State.ConfirmAISendPreview
            || initialService.IsMissingProfile
            || preview.Warnings.Length > 0
            || preview.ActiveIncluded.Length == 0;

        if (!mustPreview && initialService.Assistant != null && !string.IsNullOrWhiteSpace(preview.Diff))
        {
            await SendAndApplyAssistantMessageAsync(project, initialService.Assistant, preview, selectedList, commitLanguage, zh);
            return;
        }

        // Single unified review dialog (P0-A-04 / G02 + P2-A-03 / S24)
        var dialog = new ContentDialog
        {
            PrimaryButtonText = T("确认并发送", "Confirm & Send"),
            CloseButtonText = T("取消", "Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        ConfigureSheetDialog(dialog, 650);

        bool showPayloadTab = false;
        bool refreshing = false;
        bool closed = false;
        string? refreshError = null;
        var activePreview = preview;
        var activeService = initialService;

        var dark = IsDark;
        var rootPanel = new StackPanel { Spacing = 10 };
        var headerHost = new StackPanel { Spacing = 3 };
        var serviceHost = new Border();
        var warningHost = new Border();
        var tabBarHost = new Border { HorizontalAlignment = HorizontalAlignment.Stretch };
        var bodyHost = new Border { MinHeight = 160, MaxHeight = Math.Clamp(Shell.ActualHeight - 400, 160, 320) };
        var privacyNotice = new TextBlock
        {
            Text = T(
                "路径过滤仅按文件名/路径排除，无法自动识别普通源码中的密钥或敏感内容，发送前请核对实际内容。",
                "Path filtering only excludes matching paths and cannot detect secrets inside regular source code. Review the payload before sending."),
            FontSize = 10.5,
            Foreground = GitXPalette.TextSecondary(dark),
            TextWrapping = TextWrapping.Wrap
        };

        var scopeLabels = new[] { T("仅已暂存", "Staged only") }
            .Concat(lists.Select(ListName))
            .ToArray();
        var scopeCombo = Choices(T("发送范围", "Scope"), scopeLabels, defaultScopeIndex);

        rootPanel.Children.Add(headerHost);
        rootPanel.Children.Add(serviceHost);
        rootPanel.Children.Add(scopeCombo);
        rootPanel.Children.Add(warningHost);
        rootPanel.Children.Add(tabBarHost);
        rootPanel.Children.Add(bodyHost);
        rootPanel.Children.Add(privacyNotice);
        dialog.Content = rootPanel;

        void UpdatePrimaryEnabled()
        {
            dialog.IsPrimaryButtonEnabled = !refreshing
                && refreshError == null
                && activeService.Assistant != null
                && !string.IsNullOrWhiteSpace(activeService.Assistant.Model)
                && activePreview.ActiveIncluded.Length > 0
                && !string.IsNullOrWhiteSpace(activePreview.Diff);
        }

        async Task ReloadPreviewAsync(bool resetTempExcluded)
        {
            if (closed) return;
            if (resetTempExcluded) tempExcluded.Clear();
            refreshing = true;
            refreshError = null;
            UpdatePrimaryEnabled();
            Render();
            try
            {
                activePreview = await currentRepo.PrepareAssistantPayloadAsync(
                    State, project, selectedList, tempExcluded, lifetime.Token, 12000, zh);
            }
            catch (Exception ex)
            {
                refreshError = ex.Message;
            }
            finally
            {
                refreshing = false;
                if (!closed)
                {
                    UpdatePrimaryEnabled();
                    Render();
                }
            }
        }

        scopeCombo.SelectionChanged += async (_, _) =>
        {
            if (closed || scopeCombo.SelectedIndex < 0) return;
            selectedList = scopeCombo.SelectedIndex == 0 ? null : lists[scopeCombo.SelectedIndex - 1];
            await ReloadPreviewAsync(resetTempExcluded: true);
        };

        void Render()
        {
            if (closed) return;
            activeService = State.ResolveAssistant(project);

            // Header
            headerHost.Children.Clear();
            headerHost.Children.Add(new TextBlock
            {
                Text = T("确认 AI 发送范围与内容", "Review AI Send Scope & Content"),
                FontSize = 16,
                FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                Foreground = GitXPalette.TextPrimary(dark)
            });
            int excludedTotal = activePreview.ExcludedFiles.Length + (activePreview.IncludedCandidates.Length - activePreview.ActiveIncluded.Length);
            headerHost.Children.Add(new TextBlock
            {
                Text = T(
                    $"范围：{activePreview.ScopeLabel} · 共 {activePreview.AllCandidates.Length} 个候选文件 · 将发送 {activePreview.ActiveIncluded.Length} 个 · 已排除 {excludedTotal} 个",
                    $"Scope: {activePreview.ScopeLabel} · {activePreview.AllCandidates.Length} candidates · {activePreview.ActiveIncluded.Length} to send · {excludedTotal} excluded"),
                FontSize = 11.5,
                Foreground = GitXPalette.TextSecondary(dark),
                TextWrapping = TextWrapping.Wrap
            });

            // Target service bar (P2-A-03)
            var isMissing = activeService.IsMissingProfile;
            var isRepo = activeService.Status == ResolvedAssistantStatus.RepositoryProfile;
            var badgeColor = isMissing
                ? Color.FromArgb(255, 0xDC, 0x26, 0x26)
                : isRepo ? Color.FromArgb(255, 0x8A, 0x63, 0xF2) : GitXPalette.TextSecondary(dark).Color;
            var servicePanel = new StackPanel { Spacing = 6 };
            var serviceTop = new Grid { ColumnSpacing = 8 };
            serviceTop.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            serviceTop.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            serviceTop.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            serviceTop.Children.Add(GitXPalette.CreatePillBadge(
                activeService.SourceBadge(zh),
                badgeColor,
                Color.FromArgb(dark ? (byte)46 : (byte)28, badgeColor.R, badgeColor.G, badgeColor.B),
                10.5));

            var titleTb = new TextBlock
            {
                Text = activeService.DisplayTitle(zh),
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = GitXPalette.TextPrimary(dark),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(titleTb, 1);
            serviceTop.Children.Add(titleTb);

            var switchCombo = new ComboBox
            {
                FontSize = 11,
                MinWidth = 148,
                CornerRadius = new CornerRadius(8)
            };
            switchCombo.Items.Add(T("跟随全局配置", "Follow Global"));
            foreach (var p in State.AIProfiles)
                switchCombo.Items.Add($"{p.Name} ({p.Model})");
            if (string.IsNullOrWhiteSpace(project.AIProfileName))
            {
                switchCombo.SelectedIndex = 0;
            }
            else
            {
                int foundIdx = State.AIProfiles.FindIndex(p => string.Equals(p.Name, project.AIProfileName, StringComparison.OrdinalIgnoreCase));
                if (foundIdx >= 0) switchCombo.SelectedIndex = foundIdx + 1;
                else switchCombo.PlaceholderText = T($"已失效：{project.AIProfileName}", $"Missing: {project.AIProfileName}");
            }
            switchCombo.SelectionChanged += (_, _) =>
            {
                if (closed || switchCombo.SelectedIndex < 0) return;
                var nextName = switchCombo.SelectedIndex == 0 ? "" : State.AIProfiles[switchCombo.SelectedIndex - 1].Name;
                if (string.Equals(project.AIProfileName, nextName, StringComparison.Ordinal)) return;
                project.AIProfileName = nextName;
                Save();
                Render();
                UpdatePrimaryEnabled();
            };
            Grid.SetColumn(switchCombo, 2);
            serviceTop.Children.Add(switchCombo);
            servicePanel.Children.Add(serviceTop);

            if (activeService.Assistant != null)
            {
                servicePanel.Children.Add(new TextBlock
                {
                    Text = $"{activeService.Assistant.Endpoint} · {activeService.Assistant.Model}",
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 10.5,
                    Foreground = GitXPalette.TextSecondary(dark),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }
            else if (isMissing)
            {
                var errRow = new Grid { ColumnSpacing = 8 };
                errRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                errRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                errRow.Children.Add(new TextBlock
                {
                    Text = T(
                        $"仓库绑定的配置「{activeService.MissingProfileName}」已被删除，已阻止回退至全局服务。",
                        $"Bound profile \"{activeService.MissingProfileName}\" was deleted. Fallback to global service is blocked."),
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Color.FromArgb(255, 0xDC, 0x26, 0x26)),
                    TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center
                });
                var resetBtn = new Button
                {
                    Content = T("恢复跟随全局", "Use Global"),
                    FontSize = 11,
                    Padding = new Thickness(9, 4, 9, 4),
                    CornerRadius = new CornerRadius(7)
                };
                resetBtn.Click += (_, _) =>
                {
                    project.AIProfileName = "";
                    Save();
                    Render();
                    UpdatePrimaryEnabled();
                };
                Grid.SetColumn(resetBtn, 1);
                errRow.Children.Add(resetBtn);
                servicePanel.Children.Add(errRow);
            }

            serviceHost.Background = GitXPalette.CardBrush(dark);
            serviceHost.BorderBrush = GitXPalette.BorderBrush(dark);
            serviceHost.BorderThickness = new Thickness(1);
            serviceHost.CornerRadius = new CornerRadius(10);
            serviceHost.Padding = new Thickness(11, 9, 11, 9);
            serviceHost.Child = servicePanel;

            // Warnings
            var warnLines = new List<string>(activePreview.Warnings);
            if (!string.IsNullOrEmpty(refreshError)) warnLines.Add(refreshError);
            if (activePreview.ActiveIncluded.Length == 0)
                warnLines.Add(T("当前没有可发送的文件改动（所有候选文件均已被排除或取消勾选）。", "No eligible file changes remain to send."));
            else if (!refreshing && string.IsNullOrWhiteSpace(activePreview.Diff))
                warnLines.Add(T("保留的文件没有可发送的文本差异。", "Included files contain no sendable text diff."));

            if (warnLines.Count > 0)
            {
                var amber = Color.FromArgb(255, 0xD9, 0x77, 0x06);
                warningHost.Background = new SolidColorBrush(Color.FromArgb(28, 0xF5, 0x9E, 0x0B));
                warningHost.BorderBrush = new SolidColorBrush(Color.FromArgb(84, 0xF5, 0x9E, 0x0B));
                warningHost.BorderThickness = new Thickness(1);
                warningHost.CornerRadius = new CornerRadius(8);
                warningHost.Padding = new Thickness(10, 6, 10, 6);
                warningHost.Child = new TextBlock
                {
                    Text = string.Join("\n", warnLines),
                    FontSize = 11,
                    Foreground = new SolidColorBrush(amber),
                    TextWrapping = TextWrapping.Wrap
                };
                warningHost.Visibility = Visibility.Visible;
            }
            else
            {
                warningHost.Visibility = Visibility.Collapsed;
            }

            // Tab bar
            var tabPanel = new Grid { ColumnSpacing = 4 };
            tabPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            tabPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Button TabBtn(string label, bool active, Action click)
            {
                var b = new Button
                {
                    Content = label,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    FontSize = 11.5,
                    Padding = new Thickness(10, 5, 10, 5),
                    CornerRadius = new CornerRadius(8),
                    BorderThickness = new Thickness(0),
                    FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                    Background = active ? GitXPalette.CardBrush(dark) : GitXPalette.TransparentBrush,
                    Foreground = active ? GitXPalette.TextPrimary(dark) : GitXPalette.TextSecondary(dark)
                };
                b.Click += (_, _) => click();
                return b;
            }
            var filesTab = TabBtn(T("文件范围", "File Scope"), !showPayloadTab, () => { showPayloadTab = false; Render(); });
            var payloadTab = TabBtn(T("实际发送内容", "Payload Preview"), showPayloadTab, () => { showPayloadTab = true; Render(); });
            Grid.SetColumn(payloadTab, 1);
            tabPanel.Children.Add(filesTab);
            tabPanel.Children.Add(payloadTab);
            tabBarHost.Background = GitXPalette.PillBrush(dark);
            tabBarHost.BorderBrush = GitXPalette.BorderBrush(dark);
            tabBarHost.BorderThickness = new Thickness(1);
            tabBarHost.CornerRadius = new CornerRadius(10);
            tabBarHost.Padding = new Thickness(3);
            tabBarHost.Child = tabPanel;

            // Body
            if (!showPayloadTab)
            {
                var listStack = new StackPanel { Spacing = 8 };
                listStack.Children.Add(new TextBlock
                {
                    Text = T($"将发送的文件 ({activePreview.ActiveIncluded.Length})", $"Files to Send ({activePreview.ActiveIncluded.Length})"),
                    FontSize = 11,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromArgb(255, 0x10, 0xB9, 0x81))
                });
                if (activePreview.IncludedCandidates.Length == 0)
                {
                    listStack.Children.Add(new TextBlock
                    {
                        Text = T("没有通过隐私规则的文件。", "No files passed the privacy rules."),
                        FontSize = 11,
                        Foreground = GitXPalette.TextSecondary(dark)
                    });
                }
                else
                {
                    foreach (var file in activePreview.IncludedCandidates)
                    {
                        var path = file.Path;
                        var cb = new CheckBox
                        {
                            IsChecked = !tempExcluded.Contains(path),
                            Content = new TextBlock
                            {
                                Text = path,
                                FontFamily = new FontFamily("Consolas"),
                                FontSize = 11.5,
                                Foreground = GitXPalette.TextPrimary(dark),
                                TextTrimming = TextTrimming.CharacterEllipsis
                            },
                            MinWidth = 0
                        };
                        cb.Checked += async (_, _) =>
                        {
                            if (tempExcluded.Remove(path)) await ReloadPreviewAsync(resetTempExcluded: false);
                        };
                        cb.Unchecked += async (_, _) =>
                        {
                            if (tempExcluded.Add(path)) await ReloadPreviewAsync(resetTempExcluded: false);
                        };
                        listStack.Children.Add(cb);
                    }
                }

                listStack.Children.Add(new Border { Height = 1, Background = GitXPalette.BorderBrush(dark) });
                listStack.Children.Add(new TextBlock
                {
                    Text = T($"已被规则排除的文件 ({activePreview.ExcludedFiles.Length})", $"Excluded by Privacy Rules ({activePreview.ExcludedFiles.Length})"),
                    FontSize = 11,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromArgb(255, 0xDC, 0x26, 0x26))
                });
                if (activePreview.ExcludedFiles.Length == 0)
                {
                    listStack.Children.Add(new TextBlock
                    {
                        Text = T("未命中排除规则（已自动检查 .aiignore、.cursorignore 与 .aiexclude）。",
                                 "No files matched exclusion rules (.aiignore, .cursorignore, and .aiexclude are checked automatically)."),
                        FontSize = 11,
                        Foreground = GitXPalette.TextSecondary(dark),
                        TextWrapping = TextWrapping.Wrap
                    });
                }
                else
                {
                    foreach (var item in activePreview.ExcludedFiles)
                    {
                        var row = new Grid { ColumnSpacing = 8 };
                        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                        var pathCol = new StackPanel { Spacing = 1 };
                        pathCol.Children.Add(new TextBlock
                        {
                            Text = item.Path,
                            FontFamily = new FontFamily("Consolas"),
                            FontSize = 11.5,
                            Foreground = GitXPalette.TextSecondary(dark),
                            TextTrimming = TextTrimming.CharacterEllipsis
                        });
                        if (item.MatchedOriginalPath && !string.IsNullOrEmpty(item.OriginalPath))
                        {
                            pathCol.Children.Add(new TextBlock
                            {
                                Text = T($"命中重命名原路径：{item.OriginalPath}", $"Matched old path: {item.OriginalPath}"),
                                FontSize = 10,
                                Foreground = GitXPalette.TextSecondary(dark)
                            });
                        }
                        row.Children.Add(pathCol);
                        var badge = GitXPalette.CreatePillBadge(
                            item.Match.BadgeText(),
                            Color.FromArgb(255, 0xDC, 0x26, 0x26),
                            Color.FromArgb(28, 0xEF, 0x44, 0x44),
                            10);
                        Grid.SetColumn(badge, 1);
                        row.Children.Add(badge);
                        listStack.Children.Add(row);
                    }
                }

                if (activePreview.LoadedSources.Length > 0)
                {
                    listStack.Children.Add(new Border { Height = 1, Background = GitXPalette.BorderBrush(dark) });
                    listStack.Children.Add(new TextBlock
                    {
                        Text = T("已加载规则来源：", "Loaded rule sources: ")
                            + string.Join(" · ", activePreview.LoadedSources.Select(s => $"{s.SourceLabel} ({s.RuleCount})")),
                        FontSize = 10.5,
                        FontFamily = new FontFamily("Consolas"),
                        Foreground = GitXPalette.TextSecondary(dark),
                        TextWrapping = TextWrapping.Wrap
                    });
                }

                bodyHost.Child = new ScrollViewer
                {
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Content = listStack
                };
            }
            else
            {
                var sysPrompt = activeService.Assistant?.Prompt ?? State.Assistant.Prompt;
                var userPrompt = string.IsNullOrWhiteSpace(activePreview.Diff)
                    ? T("（当前没有可发送的差异内容）", "(No sendable diff content)")
                    : Assistant.CommitUserPrompt(activePreview.Diff, commitLanguage);
                var payloadStack = new StackPanel { Spacing = 8 };
                payloadStack.Children.Add(new TextBlock
                {
                    Text = activePreview.IsTruncated
                        ? T($"{activePreview.Diff.Length} / {activePreview.MaxChars} 字符（已截断，原 {activePreview.OriginalCharCount}）",
                            $"{activePreview.Diff.Length} / {activePreview.MaxChars} chars (truncated from {activePreview.OriginalCharCount})")
                        : T($"{activePreview.Diff.Length} / {activePreview.MaxChars} 字符",
                            $"{activePreview.Diff.Length} / {activePreview.MaxChars} chars"),
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 10.5,
                    Foreground = activePreview.IsTruncated
                        ? new SolidColorBrush(Color.FromArgb(255, 0xD9, 0x77, 0x06))
                        : GitXPalette.TextSecondary(dark)
                });
                payloadStack.Children.Add(new TextBlock { Text = "System Prompt", FontSize = 10, FontFamily = new FontFamily("Consolas"), Foreground = GitXPalette.TextSecondary(dark) });
                payloadStack.Children.Add(new TextBox
                {
                    Text = sysPrompt,
                    IsReadOnly = true,
                    AcceptsReturn = true,
                    TextWrapping = TextWrapping.Wrap,
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 11,
                    MaxHeight = 110
                });
                payloadStack.Children.Add(new TextBlock { Text = "User Prompt (Diff)", FontSize = 10, FontFamily = new FontFamily("Consolas"), Foreground = GitXPalette.TextSecondary(dark) });
                payloadStack.Children.Add(new TextBox
                {
                    Text = userPrompt,
                    IsReadOnly = true,
                    AcceptsReturn = true,
                    TextWrapping = TextWrapping.Wrap,
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 11,
                    MinHeight = 140
                });
                bodyHost.Child = new ScrollViewer
                {
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Content = payloadStack
                };
            }

            bodyHost.Background = GitXPalette.CardBrush(dark);
            bodyHost.BorderBrush = GitXPalette.BorderBrush(dark);
            bodyHost.BorderThickness = new Thickness(1);
            bodyHost.CornerRadius = new CornerRadius(10);
            bodyHost.Padding = new Thickness(12, 10, 12, 10);
        }

        Render();
        UpdatePrimaryEnabled();

        ContentDialogResult result;
        try
        {
            result = await dialog.ShowAsync();
        }
        finally
        {
            closed = true;
        }

        if (result != ContentDialogResult.Primary) return;

        var finalService = State.ResolveAssistant(project);
        if (finalService.Assistant == null) return;
        await SendAndApplyAssistantMessageAsync(project, finalService.Assistant, activePreview, selectedList, commitLanguage, zh);
    }

    private async Task SendAndApplyAssistantMessageAsync(
        Project project,
        Assistant assistant,
        AssistantPayloadPreview preview,
        string? list,
        string? commitLanguage,
        bool zh)
    {
        var generated = await assistant.Generate(AssistantHttp, assistant.ApiKey, preview.Diff, lifetime.Token, commitLanguage);
        if (list == null)
        {
            Message.Text = generated;
        }
        else
        {
            project.Drafts[list] = generated;
            Save();
        }
        int excludedTotal = preview.ExcludedFiles.Length + (preview.IncludedCandidates.Length - preview.ActiveIncluded.Length);
        if (excludedTotal > 0)
        {
            Notice.Text = zh
                ? $"AI 已生成提交说明（已排除 {excludedTotal} 个文件）"
                : $"AI generated commit message ({excludedTotal} excluded)";
        }
        else
        {
            Notice.Text = list == null
                ? T("AI 已生成提交说明", "AI generated commit message")
                : T("已保存分组草稿：", "List draft saved: ") + ListName(list);
        }
    }
}
