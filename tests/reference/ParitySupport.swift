import Foundation

// The app's storage class without SQLite: only what the workbook editor needs of it. The rules that use it are the original ones.
final class MaterialLibrary {
    static let maximumBytes = 50 * 1024 * 1024
    static func validPDFAnalysis(_ analysis: PDFAnalysis) -> Bool { fatalError("Not part of the parity reference") }
    var state = MaterialLibraryState()
    let folder: URL
    init(folder: URL) { self.folder = folder }
    func localURL(for kind: MaterialKind) -> URL? { state.record(for: kind).map { folder.appendingPathComponent($0.storedName) } }
    func persist(_ next: MaterialLibraryState) throws { state = next }
    /// The part of the original that a workbook without corrections or earlier consents passes through.
    func saveChangeAnalysis(_ analysis: ChangeAnalysis, authorizeWeekdayCorrection: Bool = false, authorizeRowSkip: Bool = false,
                            check: () throws -> Void = {}) throws {
        guard analysis.weekdayConsent == nil, analysis.rowSkipConsent == nil else { fatalError("Not part of the parity reference") }
        var accepted = analysis
        accepted.sourceSelectionIdentity = state.record(for: .changes).map { $0.source.selectionID ?? $0.storedName }
        try accepted.retainLastKnown(from: state.changeAnalysis, check: check)
        state.changeAnalysis = accepted
    }
}

/// Stops at a value the JSON writer refuses and tells where it is. Where any value is allowed, Swift for Apple systems
/// has read a list of integers as an index path, so such lists state their type.
func portable(_ value: Any, at path: String = "") -> Any {
    switch value {
    case is IndexPath, is IndexSet, is Date, is Data, is URL, is UUID: fatalError("Not a JSON value at \(path): \(type(of: value))")
    case let object as [String: Any]: for (key, item) in object { _ = portable(item, at: path + "/" + key) }
    case let list as [Any]: for (index, item) in list.enumerated() { _ = portable(item, at: path + "/\(index)") }
    case is String, is NSNull, is Bool, is Int, is Double, is NSNumber: break
    default: fatalError("Not a JSON value at \(path): \(type(of: value))")
    }
    return value
}
