import SwiftUI

struct DetachedHeadLeaveSheet: View {
    @Bindable var model: RepositoryWorkspaceModel
    let pending: PendingDetachedHeadLeave
    let onDismiss: () -> Void
    @Environment(\.colorScheme) private var scheme
    @Environment(\.appLanguage) private var lang

    @State private var branchName: String = ""
    @State private var continueToTarget: Bool = true
    @State private var validationError: String? = nil
    @State private var actionError: String? = nil
    @State private var isSubmitting: Bool = false

    private var prompt: DetachedHeadLeavePrompt { pending.prompt }
    private var trimmedBranchName: String {
        branchName.trimmingCharacters(in: .whitespacesAndNewlines)
    }

    var body: some View {
        GlassSheetContainer(accentIndex: model.effectiveAccentIndex) {
            HStack(spacing: 12) {
                GlassSheetBadgeIcon(symbol: "exclamationmark.triangle.fill", accentIndex: 0)
                VStack(alignment: .leading, spacing: 3) {
                    Text(prompt.isQueryFailure
                         ? lang.t("无法确认分离 HEAD 提交是否已被引用", "Unable to Verify Detached HEAD References")
                         : lang.t("离开分离 HEAD 前是否保存当前提交？", "Save Commit Before Leaving Detached HEAD?"))
                        .font(.system(size: 16, weight: .bold, design: .rounded))
                    Text(prompt.isQueryFailure
                         ? lang.t("引用包含关系查询失败，建议先保存分支或取消并留在当前提交。",
                                  "Could not verify branch/tag containment. Save a branch or cancel to stay on this commit.")
                         : lang.t("当前提交不被任何本地分支、远程分支或标签包含，离开后可能难以找回。",
                                  "No branch or tag contains this commit. Leaving without saving may make it hard to find."))
                        .font(.system(size: 12))
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
                Spacer()
            }
        } content: {
            VStack(alignment: .leading, spacing: 12) {
                // Current commit & target summary
                VStack(alignment: .leading, spacing: 6) {
                    HStack(spacing: 8) {
                        Text(prompt.shortHash)
                            .font(.system(size: 11.5, weight: .semibold, design: .monospaced))
                            .padding(.horizontal, 7)
                            .padding(.vertical, 2)
                            .background(Color.orange.opacity(0.16), in: Capsule())
                            .foregroundStyle(.orange)
                        Text(prompt.subject.isEmpty ? lang.t("（无提交说明）", "(no commit message)") : prompt.subject)
                            .font(.system(size: 12.5, weight: .semibold))
                            .lineLimit(2)
                    }
                    HStack(spacing: 6) {
                        Image(systemName: "arrow.right")
                            .font(.system(size: 10, weight: .bold))
                            .foregroundStyle(.secondary)
                        Text(lang.t("目标操作：\(prompt.targetDescription)", "Target action: \(prompt.targetDescription)"))
                            .font(.system(size: 11.5))
                            .foregroundStyle(.secondary)
                            .lineLimit(1)
                            .truncationMode(.middle)
                    }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .glassCard(cornerRadius: 12, padding: 12)

                // Either query failure reason OR recovery command
                if let failure = prompt.queryFailureReason {
                    VStack(alignment: .leading, spacing: 5) {
                        Label(lang.t("查询失败原因", "Lookup Failure Reason"), systemImage: "xmark.octagon.fill")
                            .font(.system(size: 11.5, weight: .semibold))
                            .foregroundStyle(Color(hex: 0xEF4444))
                        Text(failure)
                            .font(.system(size: 11, design: .monospaced))
                            .foregroundStyle(.primary)
                            .textSelection(.enabled)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                    .padding(10)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .background(Color(hex: 0xEF4444).opacity(0.10), in: RoundedRectangle(cornerRadius: 10, style: .continuous))
                    .overlay {
                        RoundedRectangle(cornerRadius: 10, style: .continuous)
                            .strokeBorder(Color(hex: 0xEF4444).opacity(0.32), lineWidth: 1)
                    }
                } else {
                    VStack(alignment: .leading, spacing: 6) {
                        Text(lang.t(
                            "如直接切换，之后可通过「Reflog 恢复」或运行以下命令找回：",
                            "If you leave without saving, you can recover it later via Reflog or this command:"
                        ))
                        .font(.system(size: 11.5))
                        .foregroundStyle(.secondary)
                        HStack(spacing: 8) {
                            Text(verbatim: prompt.recoveryCommand)
                                .font(.system(size: 11, design: .monospaced))
                                .textSelection(.enabled)
                                .lineLimit(1)
                                .truncationMode(.middle)
                            Spacer(minLength: 4)
                            Button {
                                model.copyToClipboard(
                                    prompt.recoveryCommand,
                                    label: lang.t("已复制恢复命令", "Copied recovery command")
                                )
                            } label: {
                                Image(systemName: "doc.on.doc")
                                    .font(.system(size: 11))
                                    .foregroundStyle(.secondary)
                            }
                            .buttonStyle(.plain)
                            .help(lang.t("复制命令", "Copy command"))
                        }
                        .padding(.horizontal, 9)
                        .padding(.vertical, 6)
                        .background(GitXTheme.subtleFill(scheme: scheme), in: RoundedRectangle(cornerRadius: 7, style: .continuous))
                    }
                }

                // Inline save-as-branch form
                VStack(alignment: .leading, spacing: 8) {
                    GlassFieldRow(label: lang.t("在此提交创建保留分支", "Save Commit to New Branch")) {
                        TextField(prompt.suggestedBranchName, text: $branchName)
                            .textFieldStyle(.plain)
                            .font(.system(size: 12.5, design: .monospaced))
                            .glassInputField(minHeight: 33)
                    }
                    if let validationError {
                        Text(validationError)
                            .font(.system(size: 11))
                            .foregroundStyle(Color(hex: 0xEF4444))
                            .fixedSize(horizontal: false, vertical: true)
                    }

                    Toggle(isOn: $continueToTarget) {
                        Text(lang.t("创建分支后继续执行目标切换", "Continue switching after creating branch"))
                            .font(.system(size: 12))
                    }
                    .toggleStyle(.checkbox)

                    if let actionError {
                        Text(actionError)
                            .font(.system(size: 11.5))
                            .foregroundStyle(Color(hex: 0xEF4444))
                            .textSelection(.enabled)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                }
                .glassCard(cornerRadius: 12, padding: 12)
            }
        } footer: {
            HStack(spacing: 8) {
                Button(lang.t("取消", "Cancel")) {
                    onDismiss()
                }
                .buttonStyle(GlassSecondaryButtonStyle(size: .regular))
                .keyboardShortcut(.cancelAction)

                Spacer()

                Button(prompt.isQueryFailure
                       ? lang.t("仍要继续", "Continue Anyway")
                       : lang.t("直接切换", "Leave Without Saving")) {
                    leaveWithoutSaving()
                }
                .buttonStyle(GlassSecondaryButtonStyle(tint: .orange, size: .regular))
                .disabled(isSubmitting)

                Button(continueToTarget
                       ? lang.t("保存并切换", "Save & Switch")
                       : lang.t("仅保存为分支", "Save Branch")) {
                    saveAndProceed()
                }
                .buttonStyle(GlassPrimaryButtonStyle(accentIndex: model.effectiveAccentIndex, size: .regular))
                .disabled(isSubmitting || trimmedBranchName.isEmpty || validationError != nil)
                .keyboardShortcut(.defaultAction)
            }
        }
        .frame(minWidth: 460, idealWidth: 510, maxWidth: .infinity)
        .disabled(isSubmitting)
        .interactiveDismissDisabled(isSubmitting)
        .onAppear {
            if branchName.isEmpty {
                let existing = Set(model.localBranches.map(\.localName))
                let base = prompt.suggestedBranchName
                if !existing.contains(base) {
                    branchName = base
                } else {
                    var suffix = 2
                    while existing.contains("\(base)-\(suffix)") {
                        suffix += 1
                    }
                    branchName = "\(base)-\(suffix)"
                }
            }
        }
        .task(id: trimmedBranchName) {
            await validateBranchName()
        }
    }

    private func validateBranchName() async {
        let name = trimmedBranchName
        validationError = nil
        guard !name.isEmpty else { return }
        do {
            try await GitService.validateBranchName(
                at: model.repository.path,
                name: name,
                branches: model.branches
            )
        } catch {
            if !Task.isCancelled {
                validationError = BranchActionError.detail(error)
            }
        }
    }

    private func saveAndProceed() {
        guard !trimmedBranchName.isEmpty, validationError == nil, !isSubmitting else { return }
        isSubmitting = true
        actionError = nil
        let targetName = trimmedBranchName
        let keepGoing = continueToTarget
        Task {
            let err = await model.confirmDetachedHeadLeave(
                pending,
                saveBranchName: targetName,
                continueToTarget: keepGoing
            )
            isSubmitting = false
            if let err {
                actionError = err
            } else {
                onDismiss()
            }
        }
    }

    private func leaveWithoutSaving() {
        guard !isSubmitting else { return }
        isSubmitting = true
        actionError = nil
        Task {
            let err = await model.confirmDetachedHeadLeave(
                pending,
                saveBranchName: nil,
                continueToTarget: true
            )
            isSubmitting = false
            if let err {
                actionError = err
            } else {
                onDismiss()
            }
        }
    }
}
