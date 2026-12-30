import Foundation

/// A one-shot confirmation for the file selection and pre-commit risks shown in the sheet.
struct FilteredCommitReview: Identifiable {
    let id = UUID()
    let files: [GitFileChange]
    let hiddenPaths: [String]
    let mode: ChangesViewMode
    let branch: String
    let head: String?
    let isDetachedHead: Bool
    let amend: Bool
    let push: Bool
    let risks: PreCommitRiskReport

    init(
        files: [GitFileChange],
        hiddenPaths: [String],
        mode: ChangesViewMode,
        branch: String,
        head: String?,
        isDetachedHead: Bool = false,
        amend: Bool,
        push: Bool,
        risks: PreCommitRiskReport = .empty
    ) {
        self.files = files
        self.hiddenPaths = hiddenPaths
        self.mode = mode
        self.branch = branch
        self.head = head
        self.isDetachedHead = isDetachedHead
        self.amend = amend
        self.push = push
        self.risks = risks
    }

    var hasHiddenFiles: Bool { !hiddenPaths.isEmpty }
    var hasRisks: Bool { !risks.isEmpty }
    var hasAnythingToConfirm: Bool { hasHiddenFiles || hasRisks }

    func scopeMatches(_ other: Self) -> Bool {
        files == other.files && hiddenPaths == other.hiddenPaths && mode == other.mode
            && branch == other.branch && head == other.head && isDetachedHead == other.isDetachedHead
            && amend == other.amend && push == other.push
    }
}
