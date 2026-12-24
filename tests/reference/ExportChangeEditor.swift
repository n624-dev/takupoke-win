import Foundation

// Fictional workbooks that are corrected by hand and then replaced by a newer version of the same file.
private struct SeededNumbers {
    var state: UInt64
    mutating func next(_ limit: Int) -> Int {
        state = state &* 6364136223846793005 &+ 1442695040888963407
        return Int((state >> 33) % UInt64(limit))
    }
    mutating func pick<T>(_ values: [T]) -> T { values[next(values.count)] }
}
private enum Cell: Equatable {
    case text(String), rich(String), number(String, Int), date(String), error
    case formula(String, String?), shared(Int, String, String?), array(String)
    func xml(_ reference: String, _ below: String) -> String {
        func value(_ text: String?) -> String { text.map { "<v>\($0)</v>" } ?? "" }
        switch self {
        case .text(let text): return text.isEmpty ? "" : "<c r=\"\(reference)\" t=\"str\"><v>\(text)</v></c>"
        case .rich(let text): return "<c r=\"\(reference)\" t=\"inlineStr\"><is><r><t>\(text)</t></r><rPh><t>カクウ</t></rPh></is></c>"
        case .number(let text, let style): return "<c r=\"\(reference)\" s=\"\(style)\"><v>\(text)</v></c>"
        case .date(let text): return "<c r=\"\(reference)\" t=\"d\"><v>\(text)</v></c>"
        case .error: return "<c r=\"\(reference)\" t=\"e\"><v>#N/A</v></c>"
        case .formula(let text, let cache): return "<c r=\"\(reference)\" t=\"str\"><f>\(text)</f>\(value(cache))</c>"
        case .shared(let group, let text, let cache): return "<c r=\"\(reference)\" t=\"str\"><f t=\"shared\" si=\"\(group)\">\(text)</f>\(value(cache))</c>"
        case .array(let text): return "<c r=\"\(reference)\" t=\"str\"><f t=\"array\" ref=\"\(reference):\(below)\">\(text)</f><v>月</v></c>"
        }
    }
}
private struct Workbook {
    var title: Bool, uses1904: Bool, sheet = "時間割変更"
    var headers: [String], rows: [[Cell]]
    /// The logical row and the first column of a merge of two columns.
    var merge: (row: Int, column: Int)?
    var parts: [String: String] {
        let space = "http://schemas.openxmlformats.org/spreadsheetml/2006/main", relation = "http://schemas.openxmlformats.org/officeDocument/2006/relationships"
        func name(_ column: Int, _ row: Int) -> String { String(UnicodeScalar(UInt8(65 + column))) + String(row) }
        let lines = (title ? [[Cell.text("架空の変更一覧")]] : []) + [headers.map { Cell.text($0) }] + rows
        let data = lines.enumerated().map { index, cells in
            "<row r=\"\(index + 1)\">" + cells.enumerated().map { $1.xml(name($0, index + 1), name($0, index + 2)) }.joined() + "</row>"
        }.joined()
        let first = title ? 3 : 2
        let merged = merge.map { "<mergeCells><mergeCell ref=\"\(name($0.column, first + $0.row)):\(name($0.column + 1, first + $0.row))\"/></mergeCells>" } ?? ""
        return ["xl/workbook.xml": "<workbook xmlns=\"\(space)\" xmlns:r=\"\(relation)\"><workbookPr date1904=\"\(uses1904 ? 1 : 0)\"/><sheets><sheet name=\"\(sheet)\" sheetId=\"1\" r:id=\"a\"/></sheets></workbook>",
                "xl/_rels/workbook.xml.rels": "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"a\" Type=\"\(relation)/worksheet\" Target=\"worksheets/sheet1.xml\"/></Relationships>",
                "xl/styles.xml": "<styleSheet xmlns=\"\(space)\"><numFmts><numFmt numFmtId=\"170\" formatCode=\"yyyy/m/d\\ h:mm\"/><numFmt numFmtId=\"171\" formatCode=\"0.0&quot;day&quot;\"/></numFmts><cellXfs><xf numFmtId=\"0\"/><xf numFmtId=\"14\"/><xf numFmtId=\"22\"/><xf numFmtId=\"170\"/><xf numFmtId=\"171\"/></cellXfs></styleSheet>",
                "xl/worksheets/sheet1.xml": "<worksheet xmlns=\"\(space)\"><sheetData>\(data)</sheetData>\(merged)</worksheet>"]
    }
}
private let columns = ["学 年", "学科・クラス", "月日", "曜日", "時限", "変更前", "変更後", "教室", "変更内容", "変更理由", "更新日"]
private func newRow(_ random: inout SeededNumbers, year: Int, uses1904: Bool) -> [Cell] {
    if random.next(5) == 0 { return [.text(""), .text(""), .text(""), random.pick([.text("火"), .text("水"), .formula("TEXT(C1,1)", "火")])] }
    let offset = random.next(5), written = "4/\(6 + offset)"
    let names = Array("日月火水木金土"), day = SchoolDate(iso8601: "\(year)-04-\(String(format: "%02d", 6 + offset))")!
    let weekday = String(names[Int(day.schoolWeekday) % 7])
    let serial = (year == 2026 ? 46118 : 48310) + offset - (uses1904 ? 1462 : 0)
    let date: Cell = random.pick([.text(written), .text(written), .text("\(year)年4月\(6 + offset)日"), .number(String(serial), 1), .date(day.iso8601 + "T10:20:30Z"), .text(random.pick(["2/30", "", written]))])
    let printed: Cell = random.pick([.text(weekday), .text(weekday), .text(weekday), .text(""), .text("架"), .formula("TEXT(C1,1)", weekday), .formula("TEXT(C1,1)", nil),
                                     .shared(1, "TEXT(C2,2)", weekday), .shared(1, "", weekday), .array("FICTIONAL()")])
    let subject = random.pick(["架空科目A", "架空科目B", "架空科目C"])
    if random.next(5) != 0 {
        return [.text("2"), .text(random.pick(["CN", "ES", "CN、ES", "全"])), random.pick([.text(written), .number(String(serial), 1)]), .text(weekday), .text(random.pick(["1", "1,2", "3"])), .text(subject),
                .text(random.pick(["架空科目D", ""])), .text(""), .text(random.pick(["休講", "変更"])), .text(""), .text(random.pick(["", "\(year)/4/1 10:00"]))]
    }
    return [random.pick([.text("2"), .text("2"), .text("1"), .number("2.0", 0), .text(""), .rich("2")]),
            random.pick([.text("CN"), .text("ES"), .text("CN"), .text("CN、ES"), .text("全"), .text("")]), date, printed,
            random.pick([.text("1"), .text("1,2"), .number("3", 0), .text("3~5"), .text("")]), .text(subject),
            random.pick([.text("架空科目D"), .text(""), .rich("架空科目E"), .text("架空科目D"), .formula("1+1", "2"), .error]),
            random.pick([.text(""), .text("架空室A")]), random.pick([.text("休講"), .text("補講"), .text("変更"), .text("")]), random.pick([.text(""), .text("架空の理由")]),
            random.pick([.text(""), .text("\(year)/4/1 10:00"), .number("46113.5", 2), .number("46113.5", 3), .number("46113", 1), .number("5", 0), .number("5", 4), .formula("NOW()", "46113")])]
}
private func optional(_ value: Any?) -> Any { value ?? NSNull() }
private func rowKeyed<T>(_ values: [Int: T], _ map: (T) -> Any) -> [String: Any] { Dictionary(uniqueKeysWithValues: values.map { (String($0.key), map($0.value)) }) }
private func editJSON(_ edit: ChangeRowEdit) -> [String: Any] {
    ["values": rowKeyed(edit.values) { $0 }, "excluded": edit.excluded, "derive": edit.deriveWeekday, "keep": edit.keepPrintedWeekday == true]
}
private func label(_ row: ScheduleChange) -> String {
    [row.change_date, row.displayClassName, ScheduleChange.notificationPeriod(row.period), row.before_subject, row.after_subject, row.teacher, row.room, row.note, TimetableDisplayText.changeKind(row),
     row.notificationOccurrence.map { String($0) } ?? ""].joined(separator: "|")
}

private final class Session {
    let library: MaterialLibrary, year: Int
    var known: [String: String] = [:]
    init(folder: URL, year: Int) { library = MaterialLibrary(folder: folder); self.year = year }
    func learn(_ rows: [ScheduleChange]) { for row in rows { known[ScheduleNotificationSnapshot.Change.from(row).fingerprint] = label(row) } }

    /// The original acquisition keeps the corrections of the same selection, and the original worker reads the file like this.
    func acquire(_ parts: [String: String], digest: String) throws -> [String: Any] {
        try JSONEncoder().encode(parts).write(to: library.folder.appendingPathComponent(digest))
        let old = library.state.record(for: .changes)?.source
        library.state.records = [MaterialRecord(kind: .changes, source: old ?? MaterialSource(selectionID: "fictional-selection"), originalName: "fictional.xlsx", storedName: digest,
            byteCount: 1, digest: digest, sourceModifiedAt: nil, acquiredAt: Date(timeIntervalSince1970: 0))]
        return try attempt {
            if self.library.state.record(for: .changes)?.source.personalChanges?.year == self.year {
                let view = try self.library.changeEditor(year: self.year)
                self.learn((try? view.table.schoolNoticeRecords(defaultYear: self.year, check: {})) ?? [])
                try self.library.reconcileChangeEdits(view, year: self.year)
                guard !view.requiresLayoutConfirmation, view.conflicts.isEmpty else { throw ChangeParseError(code: .staleConfirmation) }
                try self.save(view, edits: view.edits, manual: false)
            } else { try self.library.reanalyzeChanges(defaultYear: self.year) }
        }
    }
    func save(_ view: ChangeWorkbookReview, edits: [Int: ChangeRowEdit], manual: Bool) throws {
        try library.saveChangeEditor(view, year: year, expectedIdentity: "fictional-selection", expectedDigest: library.state.record(for: .changes)!.digest, edits: edits, manual: manual, check: {})
    }
    func attempt(_ body: () throws -> Void) throws -> [String: Any] {
        do { try body() } catch let error as ChangeParseError { return ["error": error.code.rawValue, "result": result()] } // The row is not stored: the original takes any of several rows with a formula.
        return ["error": NSNull(), "result": result()]
    }
    func result() -> Any {
        guard let analysis = library.state.changeAnalysis else { return NSNull() }
        learn(analysis.records); learn(analysis.retainedRecords.flatMap { $0.records })
        func labels(_ prints: [String]) -> [String] { prints.map { known[$0] ?? "unknown" }.sorted() }
        return ["records": analysis.records.map { row -> [String: Any] in
                    var value = changeJSON(row)
                    value["sourceRow"] = optional(row.sourceRow); value["personal"] = [row.personallyEdited == true, row.personalReason == true, row.personalUpdate == true]
                    value["reason"] = optional(row.reason); value["updated"] = optional(row.updated?.display); value["original"] = row.originalForDisplay
                    return value
                },
                "pending": analysis.pendingTargets.map { ["row": $0.sourceRow, "original": $0.original] as [String: Any] },
                "retained": analysis.retainedRecords.map { edition in edition.records.map { [label($0), ($0.retainedPeriods ?? []).map { String($0) }.joined(separator: ",")] } },
                "undone": labels(analysis.undonePersonalNoticeFingerprints ?? []),
                "evidence": analysis.manualNoticeEvidence.map { evidence -> Any in
                    ["personal": labels(evidence.personalResults), "protected": labels(evidence.protectedPreviousResults), "exclusions": labels(evidence.verifiedExclusions),
                     "originals": Dictionary(uniqueKeysWithValues: evidence.verifiedOriginals.map { (known[$0.key] ?? "unknown", known[$0.value] ?? "unknown") })]
                } ?? NSNull()]
    }
    func groupJSON(_ group: ChangeIssueGroup) -> [String: Any] {
        var saved: Any = NSNull()
        if case .field(let value) = group.saved { saved = value }
        return ["id": group.id, "rows": group.rows, "printed": group.printed, "formula": group.formula, "blank": group.blankField, "saved": saved,
                "carryover": optional(group.carryover?.offersPriorExclusion)]
    }
    func viewJSON(_ view: ChangeWorkbookReview, edits: [Int: ChangeRowEdit]) throws -> [String: Any] {
        learn((try? view.table.schoolNoticeRecords(defaultYear: year, check: {})) ?? [])
        let check = try ChangeWorkbookVerification.evaluate(view, edits: edits, year: year, check: {})
        return ["headers": view.table.headers, "original": view.layout.original, "headerRow": view.layout.headerRow, "width": optional(view.layout.physicalWidth),
                "confirm": view.requiresLayoutConfirmation, "rows": view.table.rowIDs, "edits": rowKeyed(edits, editJSON), "conflicts": view.conflicts.sorted(),
                "previous": view.previous.map { entry -> [String: Any] in
                    ["row": entry.row, "edit": editJSON(entry.edit), "shown": entry.original.values.indices.map { entry.displayValue(column: $0, edited: false, dateFallback: "月日を確認") },
                     "entered": rowKeyed(entry.edit.values.keys.reduce(into: [Int: Int]()) { $0[$1] = $1 }) { entry.displayValue(column: $0, edited: true, dateFallback: "月日を確認") }]
                },
                "summaries": view.table.rowIDs.map { view.table.summary(row: $0, edit: edits[$0] ?? ChangeRowEdit(), year: year) },
                "issues": rowKeyed(check.issues) { $0.map { [$0.code.rawValue, $0.column.map { String($0) } ?? "", $0.competingColumn.map { String($0) } ?? ""] } },
                "groups": check.groups.map(groupJSON), "saved": check.savedGroups.map(groupJSON), "suggested": check.suggestions?.rows ?? [],
                "viable": check.viable, "count": optional(check.recordCount), "failed": check.error != nil, "pendingRows": check.pendingTargetRows]
    }

    /// Settles most questions the way a user could, then saves.
    func correct(_ random: inout SeededNumbers) throws -> [String: Any] {
        var view: ChangeWorkbookReview
        do { view = try library.changeEditor(year: year) } catch let error as ChangeParseError { return ["openError": error.code.rawValue] }
        let opened = try viewJSON(view, edits: view.edits)
        view.requiresLayoutConfirmation = false
        var edits = view.edits, prior: [String: Any] = [:]
        for row in edits.keys.sorted() where random.next(4) == 0 { edits[row] = nil }
        for row in view.conflicts.sorted() {
            let entries = view.previous.filter { $0.original == view.table.original(at: row) }.map { view.table.priorEdit($0, on: row, defaultYear: year) }
            prior[String(row)] = entries.map { optional($0.map(editJSON)) }
            if random.next(2) == 0, let edit = entries.first ?? nil { edits[row] = edit }
        }
        view.conflicts = []
        let headers = view.table.headers, reason = headers.firstIndex(of: "変更理由"), subject = headers.firstIndex(of: "変更後"), updated = headers.firstIndex(of: "更新日")
        for (row, problems) in ((try? view.table.review(edits: edits, defaultYear: year, check: {})) ?? [:]).sorted(by: { $0.key < $1.key }) where random.next(14) != 0 {
            var edit = edits[row] ?? ChangeRowEdit()
            for problem in problems {
                guard let column = problem.column else { continue }
                switch problem.code {
                case .weekdayOnly: edit.excluded = true
                case .weekdayMismatch, .formulaCache: edit.chooseDateDerivedWeekday(random.next(5) != 0)
                case .unknownAll: if random.next(3) == 0 { edit.values[column] = "CN" }
                case .date: edit.values[column] = random.pick(["4/7", "2026-04-08"]); edit.deriveWeekday = true
                case .year: edit.values[column] = "2"
                case .classes: edit.values[column] = random.pick(["CN", "全"])
                default: edit.values[column] = random.next(2) == 0 ? "架空訂正科目" : view.table.rows[row - 1].indices.contains(column) ? view.table.rows[row - 1][column] : ""
                }
            }
            if random.next(9) == 0 { edit.excluded = true }
            edits[row] = edit
        }
        for row in view.table.rowIDs where random.next(8) == 0 {
            switch random.next(4) {
            case 0: edits[row, default: ChangeRowEdit()].excluded = true
            case 1: if let subject { edits[row, default: ChangeRowEdit()].values[subject] = "架空訂正科目F" }
            case 2: if let reason { edits[row, default: ChangeRowEdit()].values[reason] = "架空訂正理由" }
            default: if let updated { edits[row, default: ChangeRowEdit()].values[updated] = "2026/4/2 9:30" }
            }
        }
        edits = edits.filter { !$0.value.isEmpty }
        let entered = try viewJSON(view, edits: edits)
        return ["opened": opened, "prior": prior, "entered": entered.filter { !["headers", "original", "headerRow", "width", "confirm", "rows", "conflicts", "previous"].contains($0.key) }, "saved": try attempt { try self.save(view, edits: edits, manual: true) }]
    }
}

/// Each case is one compact JSON text; the many small values would otherwise make the stored reference several times larger.
func exportChangeEditorCases() throws -> [String] {
    let folder = FileManager.default.temporaryDirectory.appendingPathComponent("fictional-editor-" + UUID().uuidString)
    try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
    defer { try? FileManager.default.removeItem(at: folder) }
    var random = SeededNumbers(state: 109)
    return try (0..<48).map { index in
        let year = index % 3 == 1 ? 2032 : 2026, uses1904 = index % 7 == 3
        var book = Workbook(title: index % 5 == 2, uses1904: uses1904, headers: index % 11 == 4 ? columns.filter { $0 != "変更理由" } + ["", "変更理由"] : columns,
                            rows: (0..<(2 + random.next(6))).map { _ in newRow(&random, year: year, uses1904: uses1904) })
        if index % 13 == 5 { book.headers[0] = "学年度" }
        if index % 4 == 0 { book.rows.append(book.rows[random.next(book.rows.count)]) }
        if index % 6 == 1 { book.merge = (random.next(book.rows.count), 5 + random.next(3)) }
        let session = Session(folder: folder, year: year), first = book
        var known = [[String: String]]()
        var steps = [[String: Any]]()
        for step in 0..<3 {
            if step == 2, index % 2 == 0, first.parts != known.last { book = first }
            else if step > 0 {
                var remaining = 1 + random.next(2)
                // The app does not read an unchanged file again, so every version must differ from the last.
                while remaining > 0 || book.parts == known.last {
                    remaining -= 1
                    let place = random.next(book.rows.count)
                    switch random.next(8) {
                    case 7: if book.rows[place].count > 4 { book.rows[place][1] = .text("全") }
                    case 0: book.rows.insert(newRow(&random, year: year, uses1904: uses1904), at: 0)
                    case 1: if book.rows.count > 1 { book.rows.remove(at: place) }
                    case 2: if book.rows[place].count > 6 { book.rows[place][6] = .text("架空更新科目\(step)") }
                    case 3:
                        let short = book.rows.filter { $0.count == 4 }
                        book.rows.insert(short.isEmpty ? book.rows[place] : random.pick(short), at: random.next(book.rows.count + 1))
                    case 4: book.rows.swapAt(place, random.next(book.rows.count))
                    case 5: if book.headers.count < 13 { book.headers.append(random.pick(["備考", "架空の列"])) }
                    default: if random.next(3) == 0 { book.title.toggle() } else { book.rows[place] = newRow(&random, year: year, uses1904: uses1904) }
                    }
                }
                if let merge = book.merge, merge.row >= book.rows.count { book.merge = nil }
            }
            let parts = book.parts
            var output: [String: Any] = ["sheet": parts["xl/worksheets/sheet1.xml"]!, "acquired": try session.acquire(parts, digest: "fictional-\(index)-\(known.firstIndex(of: parts) ?? step)")]
            known.append(parts)
            output["correction"] = try session.correct(&random)
            steps.append(output)
        }
        let shared = first.parts.filter { $0.key != "xl/worksheets/sheet1.xml" }
        return String(decoding: try JSONSerialization.data(withJSONObject: ["schoolYear": year, "parts": shared, "steps": steps], options: [.sortedKeys, .withoutEscapingSlashes]), as: UTF8.self)
    }
}
