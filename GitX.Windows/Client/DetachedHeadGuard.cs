namespace GitX.Client;

public enum DetachedHeadLeaveStatus
{
    SafeToProceed,
    OrphanedCommit,
    QueryFailed
}

public sealed record DetachedHeadLeaveEvaluation(
    DetachedHeadLeaveStatus Status,
    string HeadOid,
    string ShortHash,
    string Subject,
    string TargetDescription,
    string? QueryFailureReason)
{
    public bool NeedsConfirmation => Status != DetachedHeadLeaveStatus.SafeToProceed;
    public bool IsQueryFailure => Status == DetachedHeadLeaveStatus.QueryFailed;
    public string SuggestedBranchName => $"detached-{ShortHash}";
    public string RecoveryCommand => $"git checkout -b {SuggestedBranchName} {ShortHash}";

    public static DetachedHeadLeaveEvaluation Safe { get; } = new(
        DetachedHeadLeaveStatus.SafeToProceed, "", "", "", "", null);
}

public sealed partial class Repository
{
    public async Task<DetachedHeadLeaveEvaluation> EvaluateDetachedHeadLeaveAsync(
        string targetDescription,
        string? targetRevision = null,
        CancellationToken token = default)
    {
        try
        {
            var (symCode, symOut, _) = await GitResult(
                ["rev-parse", "--symbolic-full-name", "HEAD"], token).ConfigureAwait(false);
            if (symCode == 0 && symOut.Trim().StartsWith("refs/heads/", StringComparison.Ordinal))
                return DetachedHeadLeaveEvaluation.Safe;

            var (headCode, headOut, _) = await GitResult(
                ["rev-parse", "--verify", "--quiet", "HEAD^{commit}"], token).ConfigureAwait(false);
            if (headCode != 0)
                return DetachedHeadLeaveEvaluation.Safe; // Unborn or unreadable HEAD.

            var headOid = headOut.Trim();
            if (headOid.Length == 0)
                return DetachedHeadLeaveEvaluation.Safe;

            if (!string.IsNullOrWhiteSpace(targetRevision))
            {
                var trimmedTarget = targetRevision.Trim();
                if (!trimmedTarget.StartsWith('-'))
                {
                    var (targetCode, targetOut, _) = await GitResult(
                        ["rev-parse", "--verify", "--quiet", "--end-of-options", trimmedTarget + "^{commit}"],
                        token).ConfigureAwait(false);
                    if (targetCode == 0 && string.Equals(targetOut.Trim(), headOid, StringComparison.OrdinalIgnoreCase))
                        return DetachedHeadLeaveEvaluation.Safe;
                }
            }

            var (subjCode, subjOut, _) = await GitResult(
                ["show", "-s", "--format=%s", headOid, "--"], token).ConfigureAwait(false);
            var subject = subjCode == 0 ? subjOut.Trim() : "";
            var shortHash = headOid.Length > 7 ? headOid[..7] : headOid;

            var refsResult = await QueryContainingRefsAsync(headOid, token: token).ConfigureAwait(false);
            if (!refsResult.Succeeded)
            {
                return new DetachedHeadLeaveEvaluation(
                    DetachedHeadLeaveStatus.QueryFailed,
                    headOid,
                    shortHash,
                    subject,
                    targetDescription,
                    refsResult.Error ?? "Unknown error");
            }
            if (!refsResult.Refs!.IsEmpty)
                return DetachedHeadLeaveEvaluation.Safe;

            return new DetachedHeadLeaveEvaluation(
                DetachedHeadLeaveStatus.OrphanedCommit,
                headOid,
                shortHash,
                subject,
                targetDescription,
                null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return DetachedHeadLeaveEvaluation.Safe;
        }
    }

    public async Task SaveDetachedCommitAsBranchAsync(
        string branchName,
        string expectedHeadOid,
        bool checkout,
        CancellationToken token = default)
    {
        var trimmed = (branchName ?? "").Trim();
        await ValidateBranchName(trimmed, await Names("local", token).ConfigureAwait(false), token).ConfigureAwait(false);

        var (_, symOut, _) = await GitResult(
            ["rev-parse", "--symbolic-full-name", "HEAD"], token).ConfigureAwait(false);
        var (headCode, headOut, _) = await GitResult(
            ["rev-parse", "--verify", "--quiet", "HEAD^{commit}"], token).ConfigureAwait(false);
        if (symOut.Trim().StartsWith("refs/heads/", StringComparison.Ordinal)
            || headCode != 0
            || !string.Equals(headOut.Trim(), expectedHeadOid, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "当前 HEAD 已变化，请取消后重新检查。 / HEAD changed while waiting. Cancel and review again.");
        }

        if (checkout)
            await Git(["checkout", "-b", trimmed], token).ConfigureAwait(false);
        else
            await Git(["branch", "--", trimmed, expectedHeadOid], token).ConfigureAwait(false);

        var (verifyCode, verifyOut, _) = await GitResult(
            ["rev-parse", "--verify", "--quiet", $"refs/heads/{trimmed}^{{commit}}"], token).ConfigureAwait(false);
        if (verifyCode != 0 || !string.Equals(verifyOut.Trim(), expectedHeadOid, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "创建的分支未能指向原分离提交，请刷新后核对。 / Created branch does not point to the expected detached commit.");
        }
    }
}
