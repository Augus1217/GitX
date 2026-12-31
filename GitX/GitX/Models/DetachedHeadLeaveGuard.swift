import Foundation

struct DetachedHeadLeavePrompt: Identifiable, Equatable, Sendable {
    let id: UUID
    let headOID: String
    let shortHash: String
    let subject: String
    let targetDescription: String
    let queryFailureReason: String?

    init(
        id: UUID = UUID(),
        headOID: String,
        shortHash: String,
        subject: String,
        targetDescription: String,
        queryFailureReason: String? = nil
    ) {
        self.id = id
        self.headOID = headOID
        self.shortHash = shortHash
        self.subject = subject
        self.targetDescription = targetDescription
        self.queryFailureReason = queryFailureReason
    }

    var isQueryFailure: Bool {
        queryFailureReason != nil
    }

    var suggestedBranchName: String {
        "detached-\(shortHash)"
    }

    var recoveryCommand: String {
        "git checkout -b \(suggestedBranchName) \(shortHash)"
    }
}

enum DetachedHeadLeaveEvaluation: Equatable, Sendable {
    case safeToProceed
    case orphanedCommit(DetachedHeadLeavePrompt)
    case queryFailed(DetachedHeadLeavePrompt)
}

struct PendingDetachedHeadLeave: Identifiable {
    let id: UUID
    let prompt: DetachedHeadLeavePrompt
    let proceed: @MainActor () async -> String?
    let onCompleted: (@MainActor () -> Void)?

    init(
        id: UUID? = nil,
        prompt: DetachedHeadLeavePrompt,
        proceed: @escaping @MainActor () async -> String?,
        onCompleted: (@MainActor () -> Void)? = nil
    ) {
        self.id = id ?? prompt.id
        self.prompt = prompt
        self.proceed = proceed
        self.onCompleted = onCompleted
    }
}
