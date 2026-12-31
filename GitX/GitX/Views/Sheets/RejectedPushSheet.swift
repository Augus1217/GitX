import SwiftUI

struct RejectedPushSheet: View {
    let model: RepositoryWorkspaceModel
    let rejection: RejectedPush
    @Environment(\.appLanguage) private var lang
    @Environment(\.dismiss) private var dismiss
    @State private var retry = true

    var body: some View {
        GlassSheetContainer(accentIndex: model.effectiveAccentIndex) {
            HStack(spacing: 12) {
                GlassSheetBadgeIcon(symbol: "arrow.triangle.2.circlepath", accentIndex: model.effectiveAccentIndex)
                VStack(alignment: .leading, spacing: 4) {
                    Text(lang.t("推送被拒绝", "Push Rejected")).font(.headline)
                    Text(lang.t("远程分支包含本地尚未整合的提交。", "The remote branch has commits missing locally."))
                        .font(.callout).foregroundStyle(.secondary)
                }
                Spacer()
            }
        } content: {
            VStack(alignment: .leading, spacing: 14) {
                VStack(alignment: .leading, spacing: 8) {
                    ref(lang.t("拉取来源", "Pull from"), rejection.destination)
                    ref(lang.t("更新本地", "Update"), rejection.source.local)
                }
                .glassCard(cornerRadius: 14, padding: 12)
                Text(lang.t("合并会保留现有提交历史。变基会在远程提交之后重新应用本地提交，可能改变提交哈希。",
                            "Merge preserves existing history. Rebase replays local commits on top of the remote branch and may change commit IDs."))
                Toggle(lang.t("更新成功后自动重新推送", "Retry push after a successful update"), isOn: $retry)
                    .toggleStyle(.switch).controlSize(.small)
                    .tint(GitXTheme.accentColor(for: model.effectiveAccentIndex))
                Text(lang.t("仅重试当前分支一次。如有冲突，将停止推送。",
                            "Only this branch will be retried once. Conflicts stop the push."))
                    .font(.caption).foregroundStyle(.secondary)
            }
            .font(.callout)
            .frame(maxWidth: .infinity, alignment: .leading)
        } footer: {
            HStack {
                Button(lang.t("取消", "Cancel")) { dismiss() }
                    .keyboardShortcut(.cancelAction)
                    .buttonStyle(GlassSecondaryButtonStyle(size: .regular))
                Spacer()
                Button(lang.t("变基", "Rebase")) { update(rebase: true) }
                    .buttonStyle(GlassSecondaryButtonStyle(size: .regular))
                Button(lang.t("合并", "Merge")) { update(rebase: false) }
                    .buttonStyle(GlassPrimaryButtonStyle(accentIndex: model.effectiveAccentIndex, size: .regular))
            }
        }
        .disabled(model.isBusy)
        .frame(minWidth: 440, idealWidth: 480, maxWidth: .infinity)
    }

    private func ref(_ title: String, _ name: String) -> some View {
        HStack {
            Text(title).foregroundStyle(.secondary)
            Spacer()
            Text(name).font(.system(.callout, design: .monospaced))
                .lineLimit(1).truncationMode(.middle).help(name)
        }
    }

    private func update(rebase: Bool) {
        Task { await model.updateRejectedPush(rejection, rebase: rebase, retry: retry) }
    }
}
