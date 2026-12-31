using GitX.Client;

internal static class AIPrivacyAndServiceTests
{
    public static async Task Run(
        string root,
        Action<bool, string> check)
    {
        var token = CancellationToken.None;

        // 1. gitignore syntax, precedence, negation, dir-only, anchored, **, ?, char class
        var ruleSets = new[]
        {
            new AIPrivacyRuleSet(AIPrivacyRuleSourceKind.GlobalRules, "全局规则", "", """
                # comment
                *.key
                dist/
                config.txt\ 
                \#hashfile.txt
                !important.key
                """),
            new AIPrivacyRuleSet(AIPrivacyRuleSourceKind.RepoFile, ".aiignore", "", """
                /root-only.json
                a/**/b.txt
                **/secret/**
                log-?.txt
                data-[0-9].csv
                keep-me.key
                """),
            new AIPrivacyRuleSet(AIPrivacyRuleSourceKind.RepoFile, ".cursorignore", "", """
                !keep-me.key
                cursor-only.md
                """),
            new AIPrivacyRuleSet(AIPrivacyRuleSourceKind.RepoFile, "packages/api/.aiexclude", "packages/api", """
                local.cfg
                !nested/public.key
                """),
            new AIPrivacyRuleSet(AIPrivacyRuleSourceKind.RepositoryRules, "仓库规则", "", """
                !packages/api/local.cfg
                """)
        };

        var candidates = new AIPrivacyCandidate[]
        {
            new("server.key"),
            new("important.key"),
            new("dist/app.js"),
            new("dist"),
            new("config.txt "),
            new("#hashfile.txt"),
            new("root-only.json"),
            new("sub/root-only.json"),
            new("a/b.txt"),
            new("a/x/y/b.txt"),
            new("foo/secret/bar.txt"),
            new("secret/top.txt"),
            new("log-1.txt"),
            new("log-12.txt"),
            new("data-5.csv"),
            new("data-a.csv"),
            new("keep-me.key"),
            new("cursor-only.md"),
            new("packages/api/local.cfg"),
            new("packages/api/nested/public.key"),
            new("packages/web/local.cfg")
        };

        var eval = AIPrivacyRules.Evaluate(candidates, ruleSets, ignoreCase: false);
        var excluded = eval.ExcludedFiles.Select(e => e.Path).ToHashSet(StringComparer.Ordinal);
        var included = eval.IncludedPaths.ToHashSet(StringComparer.Ordinal);

        check(excluded.Contains("server.key") && included.Contains("important.key"), "AI privacy global negation works");
        check(excluded.Contains("dist/app.js") && included.Contains("dist"), "AI privacy dir-only skips file with same name");
        check(excluded.Contains("config.txt ") && excluded.Contains("#hashfile.txt"), "AI privacy escaped trailing space and hash");
        check(excluded.Contains("root-only.json") && included.Contains("sub/root-only.json"), "AI privacy anchored root pattern");
        check(excluded.Contains("a/b.txt") && excluded.Contains("a/x/y/b.txt"), "AI privacy ** matches zero or more directories");
        check(excluded.Contains("foo/secret/bar.txt") && excluded.Contains("secret/top.txt"), "AI privacy **/secret/** matches nested and root");
        check(excluded.Contains("log-1.txt") && included.Contains("log-12.txt"), "AI privacy ? matches single char");
        check(excluded.Contains("data-5.csv") && included.Contains("data-a.csv"), "AI privacy character class range");
        check(included.Contains("keep-me.key") && excluded.Contains("cursor-only.md"), "AI privacy .cursorignore overrides .aiignore");
        check(included.Contains("packages/api/local.cfg") && included.Contains("packages/api/nested/public.key") && included.Contains("packages/web/local.cfg"),
            "AI privacy subdir scope and repo rule precedence");

        // 2. Rename old path protection
        var renameEval = AIPrivacyRules.Evaluate(
            [new AIPrivacyCandidate("docs/renamed.txt", ".env.secret")],
            [new AIPrivacyRuleSet(AIPrivacyRuleSourceKind.RepoFile, ".aiignore", "", ".env.secret")]);
        check(renameEval.ExcludedFiles.Length == 1 && renameEval.ExcludedFiles[0].MatchedOriginalPath,
            "AI privacy excludes renamed file when old path matches");

        // 3. Preset deduplication
        var presetText = AIPrivacyPreset.AppendCommonSensitivePatterns(".env\ncustom.log");
        var presetLines = presetText.Split('\n');
        check(presetLines.Count(l => l == ".env") == 1 && presetLines.Contains("*.pem") && presetLines.Contains("custom.log"),
            "AI privacy preset appends without duplicates");

        // 4. G02 acceptance: 18 candidates, 5 excluded, 13 included + real Git source filtering
        var repoDir = Path.Combine(root, ".git", "ai-privacy-repo-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(repoDir);
        await RunLocalGit(repoDir, ["init", "-b", "main"]);
        await RunLocalGit(repoDir, ["config", "user.name", "GitX Test"]);
        await RunLocalGit(repoDir, ["config", "user.email", "test@example.com"]);
        await RunLocalGit(repoDir, ["config", "commit.gpgsign", "false"]);
        await RunLocalGit(repoDir, ["config", "core.autocrlf", "false"]);
        await File.WriteAllTextAsync(Path.Combine(repoDir, ".aiignore"), ".env\n*.pem\n", token);
        await File.WriteAllTextAsync(Path.Combine(repoDir, ".cursorignore"), "build/\n", token);
        Directory.CreateDirectory(Path.Combine(repoDir, "tests"));
        await File.WriteAllTextAsync(Path.Combine(repoDir, "tests", ".aiexclude"), "local.secret.json\n", token);

        var eighteen = new[]
        {
            ".env", "certs/prod.pem", "build/bundle.js", "tests/local.secret.json", "config/token.key",
            "src/a1.cs", "src/a2.cs", "src/a3.cs", "src/a4.cs", "src/a5.cs",
            "src/a6.cs", "src/a7.cs", "src/a8.cs", "src/a9.cs", "tests/Unit.cs",
            "README.md", "Directory.Build.props", "docs/guide.md"
        };
        foreach (var rel in eighteen)
        {
            var full = Path.Combine(repoDir, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            var content = rel == ".env" ? "API_SECRET=TOP_SECRET_DO_NOT_SEND\n" : $"// {rel}\n";
            await File.WriteAllTextAsync(full, content, token);
        }
        await RunLocalGit(repoDir, ["add", "--", .. eighteen]);
        var opened = await Repository.Open(repoDir, token);

        var stateFile = Path.Combine(root, ".git", "ai-privacy-state-" + Guid.NewGuid().ToString("N")[..8] + ".json");
        var state = new WorkspaceState
        {
            AIExcludePatterns = "*.key",
            ConfirmAISendPreview = false
        };
        var project = state.Remember(repoDir);
        project.AIProfileName = "Local Ollama";
        project.AIExcludePatterns = "docs/private/*";
        state.Assistant = new Assistant
        {
            Endpoint = "https://global.example/v1",
            Model = "global-model",
            ApiKey = "global-key",
            Prompt = "sys"
        };
        state.AIProfiles.Add(new AIProfile("Local Ollama", "http://localhost:11434/v1", "qwen2.5-coder", ""));

        var preview = await opened.PrepareAssistantPayloadAsync(state, project, null, null, token, 12000, zh: true);
        check(preview.AllCandidates.Length == 18 && preview.ExcludedFiles.Length == 5 && preview.ActiveIncluded.Length == 13,
            "G02 acceptance: 18 candidates, 5 excluded, 13 included");
        check(preview.Diff.Contains("src/a1.cs") && !preview.Diff.Contains("TOP_SECRET_DO_NOT_SEND") && !preview.Diff.Contains(".env"),
            "AI diff filtered at source excludes secret body and path");

        // 5. Protected changelist & empty diff guardrail
        var protectedChange = (await opened.Status(token)).Changes.First(c => c.Path == "README.md");
        project.Assign(protectedChange, Project.Protected);
        var defaultPreview = await opened.PrepareAssistantPayloadAsync(state, project, null, null, token, 12000, zh: true);
        check(defaultPreview.ExcludedFiles.Any(e => e.Path == "README.md" && e.Match.SourceKind == AIPrivacyRuleSourceKind.ProtectedChangelist),
            "Protected changelist excluded reason recorded");

        var allExcluded = new HashSet<string>(defaultPreview.IncludedCandidates.Select(c => c.Path), StringComparer.Ordinal);
        var emptyPreview = await opened.PrepareAssistantPayloadAsync(state, project, null, allExcluded, token, 12000, zh: true);
        check(emptyPreview.ActiveIncluded.Length == 0 && emptyPreview.Diff.Length == 0,
            "Empty included list guardrail returns empty diff");

        // 6. Send via FakeAssistant and verify HTTP body contains no excluded secret
        var handler = new FakeAssistant();
        using var http = new HttpClient(handler);
        var resolved = state.ResolveAssistant(project);
        check(resolved.Status == ResolvedAssistantStatus.RepositoryProfile
            && resolved.Assistant?.Endpoint == "http://localhost:11434/v1"
            && resolved.Assistant.Model == "qwen2.5-coder",
            "Per-repo AI profile resolves cleanly");
        await resolved.Assistant!.Generate(http, resolved.Assistant.ApiKey, preview.Diff, token, "en");
        check(handler.LastChatBody != null
            && handler.LastChatBody.Contains("qwen2.5-coder")
            && !handler.LastChatBody.Contains("TOP_SECRET_DO_NOT_SEND"),
            "HTTP payload routes to repo profile and omits excluded secrets");

        // 7. Persistence round-trip (WorkspaceState.Save explicitly preserves new fields)
        state.Save(stateFile);
        var reloaded = WorkspaceState.Load(stateFile);
        var reloadedProject = reloaded.Projects.Single();
        check(reloaded.AIExcludePatterns == "*.key"
            && reloaded.ConfirmAISendPreview == false
            && reloadedProject.AIProfileName == "Local Ollama"
            && reloadedProject.AIExcludePatterns == "docs/private/*",
            "WorkspaceState persists AI privacy and per-repo profile settings");

        // 8. Truncated diff must stay within 12,000 chars so Assistant.Generate does not throw
        var hugeFile = Path.Combine(repoDir, "src", "huge.cs");
        await File.WriteAllTextAsync(hugeFile, new string('x', 15000) + "\n", token);
        await RunLocalGit(repoDir, ["add", "src/huge.cs"]);
        var hugePreview = await opened.PrepareAssistantPayloadAsync(state, project, null, null, token, 12000, zh: true);
        check(hugePreview.IsTruncated && hugePreview.Diff.Length <= 12000,
            "Truncated diff stays within maxChars limit");
        await resolved.Assistant!.Generate(http, resolved.Assistant.ApiKey, hugePreview.Diff, token, "en");
        check(true, "Assistant.Generate accepts truncated diff without exceeding limit");

        // 9. Missing repository profile must block instead of silently falling back to global
        check(reloaded.ProjectsUsingAIProfile("Local Ollama").Length == 1,
            "ProjectsUsingAIProfile tracks bound repositories");
        reloaded.DeleteAIProfile("Local Ollama");
        var missing = reloaded.ResolveAssistant(reloadedProject);
        check(missing.IsMissingProfile && missing.Assistant == null && missing.MissingProfileName == "Local Ollama",
            "Deleted bound profile blocks fallback to global assistant");
    }

    private static async Task RunLocalGit(string dir, string[] args)
    {
        var start = new System.Diagnostics.ProcessStartInfo("git")
        {
            WorkingDirectory = dir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var a in args) start.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(start)!;
        var stdoutTask = p.StandardOutput.ReadToEndAsync();
        var stderrTask = p.StandardError.ReadToEndAsync();
        await Task.WhenAll(stdoutTask, stderrTask, p.WaitForExitAsync());
        if (p.ExitCode != 0)
        {
            var err = stderrTask.Result.Trim();
            throw new IOException(string.IsNullOrEmpty(err)
                ? $"git {string.Join(' ', args)} failed ({p.ExitCode})"
                : $"git {string.Join(' ', args)} failed ({p.ExitCode}): {err}");
        }
    }
}
