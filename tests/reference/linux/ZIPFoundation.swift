import Foundation

// Stands in for the iOS app's ZIP package: the "archive" is a JSON object of paths and texts.
// Only the workbook rules are compared here; each side has its own tests for ZIP files.
public final class Archive: Sequence {
    public enum AccessMode { case read }
    let entries: [Entry]
    public init(url: URL, accessMode: AccessMode) throws {
        let parts = try JSONDecoder().decode([String: String].self, from: Data(contentsOf: url))
        entries = parts.keys.sorted().map { Entry(path: $0, data: Data(parts[$0]!.utf8)) }
    }
    public func makeIterator() -> IndexingIterator<[Entry]> { entries.makeIterator() }
    public func extract(_ entry: Entry, bufferSize: Int = 0, skipCRC32: Bool = false, consumer: (Data) throws -> Void) throws -> UInt32 {
        try consumer(entry.data); return entry.checksum
    }
}
public struct Entry {
    public enum EntryType { case file, directory, symlink }
    public let path: String
    let data: Data
    public var type: EntryType { .file }
    public var uncompressedSize: UInt64 { UInt64(data.count) }
    public var checksum: UInt32 { 0 }
}
