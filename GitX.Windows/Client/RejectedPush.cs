namespace GitX.Client;

public sealed record RejectedPushInfo(BranchPush Source, string Remote, string Branch, bool SetUpstream, string Endpoint)
{
    public string Destination => $"{Remote}/{Branch}";
}

public sealed class RejectedPushException(RejectedPushInfo info)
    : Exception($"推送被拒绝，请先同步 {info.Destination}。 / Push rejected. Update from {info.Destination} first.")
{
    public RejectedPushInfo Info { get; } = info;
}

public static class RejectedPush
{
    // Git push --porcelain emits one tab-separated status line per ref.
    public static string? ParseRejectedBranch(string output, string fromRef)
    {
        if (string.IsNullOrEmpty(output) || string.IsNullOrEmpty(fromRef)) return null;
        var lines = output.Split('\n');
        string? rejectedLine = null;
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd('\r');
            if (!line.StartsWith("!\t", StringComparison.Ordinal)) continue;
            if (rejectedLine != null) return null;
            rejectedLine = line;
        }
        if (rejectedLine == null) return null;
        var fields = rejectedLine.Split('\t');
        var prefix = fromRef + ":refs/heads/";
        if (fields.Length != 3 || !fields[1].StartsWith(prefix, StringComparison.Ordinal))
            return null;
        if (fields[2] != "[rejected] (fetch first)" && fields[2] != "[rejected] (non-fast-forward)")
            return null;
        var name = fields[1][prefix.Length..];
        return name.Length == 0 ? null : name;
    }
}

public sealed partial class Repository
{
    internal async Task<string?> PushEndpointAsync(string remote, CancellationToken token)
    {
        if (string.IsNullOrEmpty(remote) || remote == ".") return null;
        var push = await Git(["remote", "get-url", "--push", "--all", "--", remote], token).ConfigureAwait(false);
        var fetch = await Git(["remote", "get-url", "--", remote], token).ConfigureAwait(false);
        var urls = push.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var fetchUrl = fetch.TrimEnd('\r', '\n');
        return urls.Length == 1 && urls[0] == fetchUrl ? urls[0] : null;
    }

    private async Task<string> PushWithRecoveryAsync(
        string[] args,
        BranchPush source,
        string remote,
        string fromRef,
        bool lease,
        bool setUpstream,
        CancellationToken token)
    {
        var command = new List<string>(args.Length + 1);
        command.Add(args[0]);
        command.Add("--porcelain");
        for (int i = 1; i < args.Length; i++) command.Add(args[i]);

        var (exitCode, stdout, stderr) = await GitResult(command.ToArray(), token).ConfigureAwait(false);
        if (exitCode == 0) return stdout;

        if (!lease && RejectedPush.ParseRejectedBranch(stdout, fromRef) is { } branch)
        {
            string? endpoint = null;
            try { endpoint = await PushEndpointAsync(remote, token).ConfigureAwait(false); }
            catch { }
            var outputLines = stdout.Split('\n').Select(l => l.TrimEnd('\r'));
            if (endpoint != null && outputLines.Contains("To " + endpoint, StringComparer.Ordinal))
            {
                throw new RejectedPushException(new RejectedPushInfo(source, remote, branch, setUpstream, endpoint));
            }
        }

        var errors = stdout.Split('\n')
            .Select(l => l.TrimEnd('\r'))
            .Where(l => l.StartsWith("!\t", StringComparison.Ordinal))
            .ToList();
        var trimmedStderr = stderr.Trim();
        if (trimmedStderr.Length > 0) errors.Add(GitCredentials.Message(trimmedStderr));
        var detail = string.Join('\n', errors);
        throw new IOException(string.IsNullOrWhiteSpace(detail) ? $"git push ({exitCode})" : detail);
    }

    public async Task UpdateRejectedPush(RejectedPushInfo rejection, bool rebase, bool retry, CancellationToken token = default)
    {
        var source = rejection.Source;
        var remote = rejection.Remote;
        var destination = "refs/heads/" + rejection.Branch;
        const string staleMessage = "分支、提交或远程配置已变化，请重新推送。 / Branch, commit or remote settings changed. Start the push again.";

        if (await PreparePush(token).ConfigureAwait(false) != source
            || await PushEndpointAsync(remote, token).ConfigureAwait(false) != rejection.Endpoint)
        {
            throw new InvalidOperationException(staleMessage);
        }
        if (await Operation(token).ConfigureAwait(false) != null)
            throw new InvalidOperationException("请先完成当前 Git 操作。 / Complete the current Git operation first.");

        string[] method = rebase ? ["--rebase"] : ["--no-rebase", "--ff", "--no-edit"];
        await Git(["pull", .. method, "--", remote, destination], token).ConfigureAwait(false);
        if (!retry) return;

        // Only retry the rejected branch, never re-run a broad push or a force push.
        var updated = await PreparePush(token).ConfigureAwait(false);
        // An autostash may have conflicted even if pull returned success.
        var status = await Status(token).ConfigureAwait(false);
        if (status.Changes.Any(c => c.Conflict))
            throw new InvalidOperationException("工作区有冲突，已停止推送。 / Push stopped because the working tree has conflicts.");

        if (status.Head != updated.Tip
            || status.Branch != updated.Local
            || updated.Local != source.Local
            || updated.Upstream != source.Upstream
            || updated.Remote != source.Remote
            || updated.RemoteRef != source.RemoteRef
            || updated.PushRemote != source.PushRemote
            || await PushEndpointAsync(remote, token).ConfigureAwait(false) != rejection.Endpoint
            || await Operation(token).ConfigureAwait(false) != null)
        {
            throw new InvalidOperationException(staleMessage);
        }

        List<string> args = ["push", "--no-follow-tags"];
        if (rejection.SetUpstream) args.Add("--set-upstream");
        var from = rejection.SetUpstream ? "refs/heads/" + source.Local : updated.Tip;
        args.AddRange(["--", remote, $"{from}:{destination}"]);
        try
        {
            await Git(args.ToArray(), token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"本地已更新，重新推送失败：{ex.Message} / Updated locally, but the push failed: {ex.Message}",
                ex);
        }
    }
}
